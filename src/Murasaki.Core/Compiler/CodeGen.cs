using System.Reflection;
using System.Reflection.Emit;
using Murasaki.Ast;
using Murasaki.Runtime;

namespace Murasaki.Compiler;

/// <summary>
/// コンパイルの第2段階。抽象構文木から IL を生成します。
/// </summary>
/// <remarks>
/// AliceScript の関数はそれぞれ <c>static AliceValue M(Frame)</c> の形の静的メソッドになります。
/// 静的に解決できる変数は IL のローカル変数 (ラムダ式に捕捉される場合は格納場所の配列) に置き、
/// それ以外の名前は <see cref="NameSite"/> を使って実行時に解決します。
/// 値の演算や関数呼び出しは <see cref="RuntimeOps"/> のメソッドに委譲します。
/// </remarks>
internal sealed partial class CodeGen
{
    public CodeGen(TypeBuilder type, Binder binder, string file, ScriptSettings settings, IReadOnlyList<string> messages, ISet<Expression>? provenContracts = null)
    {
        m_provenContracts = provenContracts;
        m_type = type;
        m_binder = binder;
        m_file = file;
        m_settings = settings;
        m_messages = messages;
    }

    private readonly TypeBuilder m_type;
    /// <summary>実行時のチェックを省略する (静的に証明された) 契約</summary>
    private readonly ISet<Expression>? m_provenContracts;
    private readonly Binder m_binder;
    private readonly string m_file;
    private readonly ScriptSettings m_settings;
    private readonly IReadOnlyList<string> m_messages;

    private readonly List<Action<ILGenerator>> m_staticInit = new();
    private readonly Dictionary<CFunction, MethodBuilder> m_methods = new();
    private readonly Dictionary<CFunction, FieldBuilder> m_templates = new();
    private readonly Queue<CFunction> m_pending = new();
    private readonly Dictionary<string, FieldBuilder> m_stringConstants = new(StringComparer.Ordinal);
    private readonly Dictionary<long, FieldBuilder> m_numberConstants = new();
    private int m_counter;

    private MethodContext m_ctx = null!;
    private ILGenerator IL => m_ctx.IL;

    /// <summary>スクリプトのトップレベルを実行するメソッドの名前</summary>
    public const string EntryMethodName = "Run";

    /// <summary>すべてのコードを生成し、トップレベルを実行するメソッドを返します</summary>
    public MethodBuilder Generate(IReadOnlyList<Statement> statements)
    {
        var main = m_type.DefineMethod(EntryMethodName, MethodAttributes.Public | MethodAttributes.Static, typeof(AliceValue), new[] { typeof(Frame) });
        m_methods[m_binder.Main] = main;
        EmitFunction(m_binder.Main, statements);
        while (m_pending.Count > 0)
        {
            var fn = m_pending.Dequeue();
            EmitFunction(fn, null);
        }
        EmitStaticConstructor();
        return main;
    }

    // =================================================================
    // 静的フィールド (定数・名前解決のキャッシュ・関数の定義)
    // =================================================================

    private FieldBuilder StaticField(Type type, string prefix, Action<ILGenerator> init)
    {
        var field = m_type.DefineField($"{prefix}{m_counter++}", type, FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly);
        m_staticInit.Add(il =>
        {
            init(il);
            il.Emit(OpCodes.Stsfld, field);
        });
        return field;
    }

    private void EmitStaticConstructor()
    {
        var cctor = m_type.DefineTypeInitializer();
        var il = cctor.GetILGenerator();
        foreach (var init in m_staticInit) init(il);
        il.Emit(OpCodes.Ret);
    }

    private void EmitSite(string name)
        => IL.Emit(OpCodes.Ldsfld, StaticField(typeof(NameSite), "site_", il =>
        {
            il.Emit(OpCodes.Ldstr, name);
            il.Emit(OpCodes.Newobj, typeof(NameSite).GetConstructor(new[] { typeof(string) })!);
        }));

    private void EmitStringArray(IReadOnlyList<string> values)
        => IL.Emit(OpCodes.Ldsfld, StaticField(typeof(string[]), "strs_", il => EmitStringArrayInline(il, values)));

    private static void EmitStringArrayInline(ILGenerator il, IReadOnlyList<string> values)
    {
        il.Emit(OpCodes.Ldc_I4, values.Count);
        il.Emit(OpCodes.Newarr, typeof(string));
        for (int i = 0; i < values.Count; i++)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldstr, values[i]);
            il.Emit(OpCodes.Stelem_Ref);
        }
    }

    private void EmitTypeSpec(TypeSpec spec)
    {
        string encoded = RuntimeOps.EncodeType(spec);
        IL.Emit(OpCodes.Ldsfld, StaticField(typeof(TypeSpec), "spec_", il =>
        {
            il.Emit(OpCodes.Ldstr, encoded);
            il.Emit(OpCodes.Call, Ops(nameof(RuntimeOps.DecodeType)));
        }));
    }

    private void EmitConstant(AliceValue value)
    {
        switch (value)
        {
            case NullValue:
                IL.Emit(OpCodes.Ldsfld, typeof(AliceValue).GetField(nameof(AliceValue.Null))!);
                break;
            case VoidValue:
                IL.Emit(OpCodes.Ldsfld, typeof(AliceValue).GetField(nameof(AliceValue.Void))!);
                break;
            case BooleanValue b:
                IL.Emit(OpCodes.Ldsfld, typeof(AliceValue).GetField(b.Value ? nameof(AliceValue.True) : nameof(AliceValue.False))!);
                break;
            case NumberValue n:
                {
                    long bits = BitConverter.DoubleToInt64Bits(n.Value);
                    if (!m_numberConstants.TryGetValue(bits, out var field))
                    {
                        double d = n.Value;
                        field = StaticField(typeof(AliceValue), "num_", il =>
                        {
                            il.Emit(OpCodes.Ldc_R8, d);
                            il.Emit(OpCodes.Call, Ops(nameof(RuntimeOps.Number)));
                        });
                        m_numberConstants[bits] = field;
                    }
                    IL.Emit(OpCodes.Ldsfld, field);
                    break;
                }
            case StringValue s:
                {
                    if (!m_stringConstants.TryGetValue(s.Value, out var field))
                    {
                        string text = s.Value;
                        field = StaticField(typeof(AliceValue), "str_", il =>
                        {
                            il.Emit(OpCodes.Ldstr, text);
                            il.Emit(OpCodes.Newobj, typeof(StringValue).GetConstructor(new[] { typeof(string) })!);
                        });
                        m_stringConstants[s.Value] = field;
                    }
                    IL.Emit(OpCodes.Ldsfld, field);
                    break;
                }
            case BytesValue bytes:
                {
                    // バイト列のリテラルは (インタプリタと同様に) 毎回同じインスタンスを返します
                    string base64 = Convert.ToBase64String(bytes.Value);
                    IL.Emit(OpCodes.Ldsfld, StaticField(typeof(AliceValue), "bytes_", il =>
                    {
                        il.Emit(OpCodes.Ldstr, base64);
                        il.Emit(OpCodes.Call, Ops(nameof(RuntimeOps.Bytes)));
                    }));
                    break;
                }
            default:
                throw new NotSupportedException($"リテラル `{value.Kind}` はコンパイルできません");
        }
    }

    /// <summary>関数の定義 (FunctionTemplate) を格納する静的フィールド</summary>
    private FieldBuilder TemplateField(CFunction fn)
    {
        if (m_templates.TryGetValue(fn, out var field)) return field;
        var method = m_type.DefineMethod($"{Sanitize(fn.Name)}_{m_counter++}", MethodAttributes.Private | MethodAttributes.Static, typeof(AliceValue), new[] { typeof(Frame) });
        m_methods[fn] = method;
        m_pending.Enqueue(fn);

        string name;
        int modifiers = 0;
        string? returnType = null;
        string[] parameters;
        SourceSpan span;
        bool hidden = false;
        if (fn.Info is { } info)
        {
            name = info.Name;
            modifiers = (int)info.Modifiers;
            returnType = info.ReturnType is null ? null : RuntimeOps.EncodeType(info.ReturnType);
            parameters = info.Parameters.Select(p =>
                $"{(p.IsRef ? 1 : 0) | (p.IsParams ? 2 : 0) | (p.IsThis ? 4 : 0) | (p.Default is not null ? 8 : 0)}|{p.Name}|{(p.Type is null ? string.Empty : RuntimeOps.EncodeType(p.Type))}").ToArray();
            span = info.Span;
        }
        else
        {
            name = fn.Name;
            parameters = Array.Empty<string>();
            span = fn.FieldInitClass!.Span;
            hidden = true;
        }
        int position = RuntimeOps.EncodePosition(span.Line, span.Column);
        field = StaticField(typeof(FunctionTemplate), "fn_", il =>
        {
            il.Emit(OpCodes.Ldstr, name);
            il.Emit(OpCodes.Ldc_I4, modifiers);
            if (returnType is null) il.Emit(OpCodes.Ldnull); else il.Emit(OpCodes.Ldstr, returnType);
            EmitStringArrayInline(il, parameters);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ldftn, method);
            il.Emit(OpCodes.Newobj, typeof(CompiledBody).GetConstructor(new[] { typeof(object), typeof(IntPtr) })!);
            il.Emit(OpCodes.Ldstr, m_file);
            il.Emit(OpCodes.Ldc_I4, position);
            il.Emit(hidden ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, Ops(nameof(RuntimeOps.Template)));
        });
        m_templates[fn] = field;
        return field;
    }

    private static string Sanitize(string name)
    {
        var chars = name.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        return chars.Length == 0 ? "fn" : new string(chars);
    }

    // =================================================================
    // リフレクションのヘルパー
    // =================================================================

    private static readonly Dictionary<string, MethodInfo> s_ops = typeof(RuntimeOps)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .GroupBy(m => m.Name)
        .ToDictionary(g => g.Key, g => g.First());

    private static MethodInfo Ops(string name) => s_ops[name];

    private static readonly MethodInfo s_getValue = typeof(Variable).GetProperty(nameof(Variable.Value))!.GetMethod!;
    private static readonly MethodInfo s_assign = typeof(Variable).GetMethod(nameof(Variable.Assign))!;
    private static readonly MethodInfo s_asBool = typeof(AliceValue).GetMethod(nameof(AliceValue.AsBool))!;
    private static readonly MethodInfo s_asString = typeof(AliceValue).GetMethod(nameof(AliceValue.AsString))!;
    private static readonly MethodInfo s_isNull = typeof(AliceValue).GetProperty(nameof(AliceValue.IsNull))!.GetMethod!;
    private static readonly MethodInfo s_valueEquals = typeof(AliceValue).GetMethod(nameof(AliceValue.ValueEquals))!;
    private static readonly MethodInfo s_frameInterpreter = typeof(Frame).GetProperty(nameof(Frame.Interpreter))!.GetMethod!;
    private static readonly MethodInfo s_frameScope = typeof(Frame).GetProperty(nameof(Frame.Scope))!.GetMethod!;
    private static readonly MethodInfo s_frameEnvironments = typeof(Frame).GetProperty(nameof(Frame.Environments))!.GetMethod!;
    private static readonly MethodInfo s_frameParameters = typeof(Frame).GetProperty(nameof(Frame.Parameters))!.GetMethod!;
    private static readonly ConstructorInfo s_newVariable = typeof(Variable).GetConstructor(new[] { typeof(AliceValue) })!;
    private static readonly ConstructorInfo s_newArray = typeof(ArrayValue).GetConstructor(Type.EmptyTypes)!;
    private static readonly MethodInfo s_moveNext = typeof(System.Collections.IEnumerator).GetMethod(nameof(System.Collections.IEnumerator.MoveNext))!;
    private static readonly MethodInfo s_current = typeof(IEnumerator<AliceValue>).GetProperty(nameof(IEnumerator<AliceValue>.Current))!.GetMethod!;
    private static readonly MethodInfo s_builderAdd = typeof(ArgumentBuilder).GetMethod(nameof(ArgumentBuilder.Add))!;
    private static readonly MethodInfo s_builderSpread = typeof(ArgumentBuilder).GetMethod(nameof(ArgumentBuilder.Spread))!;
    private static readonly MethodInfo s_builderNamed = typeof(ArgumentBuilder).GetMethod(nameof(ArgumentBuilder.Named))!;
    private static readonly MethodInfo s_builderRef = typeof(ArgumentBuilder).GetMethod(nameof(ArgumentBuilder.Ref))!;
    private static readonly MethodInfo s_builderBuild = typeof(ArgumentBuilder).GetMethod(nameof(ArgumentBuilder.Build))!;
    private static readonly FieldInfo s_anyType = typeof(AliceType).GetField(nameof(AliceType.Any))!;
    private static readonly FieldInfo s_void = typeof(AliceValue).GetField(nameof(AliceValue.Void))!;
    private static readonly FieldInfo s_null = typeof(AliceValue).GetField(nameof(AliceValue.Null))!;

    private void Call(string name) => IL.Emit(OpCodes.Call, Ops(name));

    private void LdInterp() => IL.Emit(OpCodes.Ldloc, m_ctx.Interp);
    private void LdDyn() => IL.Emit(OpCodes.Ldloc, m_ctx.Dyn);
    private void LdFile() => IL.Emit(OpCodes.Ldstr, m_file);
    private void LdVoid() => IL.Emit(OpCodes.Ldsfld, s_void);
    private void LdNull() => IL.Emit(OpCodes.Ldsfld, s_null);
    private void LdBool(bool b) => IL.Emit(b ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
    private void LdInt(int i) => IL.Emit(OpCodes.Ldc_I4, i);

    private static int Position(Node node) => RuntimeOps.EncodePosition(node.Span.Line, node.Span.Column);

    private void LdPosition(Node node) => LdInt(Position(node));

    /// <summary>現在実行中の文の位置を記録します (エラーの位置の報告に使用)</summary>
    private void MarkPosition(Node node)
    {
        if (node.Span.Line <= 0) return;
        LdInt(Position(node));
        IL.Emit(OpCodes.Stloc, m_ctx.Pos);
    }

    /// <summary>スタックに積まれた例外を投げます。式の途中で使えるよう、型の整合のために値を1つ積んだ扱いになります。</summary>
    private void EmitFailValue() => Call(nameof(RuntimeOps.Fail));
}
