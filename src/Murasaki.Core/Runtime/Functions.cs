using Murasaki.Ast;

namespace Murasaki.Runtime;

/// <summary>
/// コンパイル済みの関数本体
/// </summary>
public delegate AliceValue CompiledBody(Frame frame);

/// <summary>
/// 関数の引数の情報
/// </summary>
public sealed class ParameterSpec
{
    public required string Name { get; init; }
    public TypeSpec? Type { get; init; }
    public bool IsRef { get; init; }
    public bool IsParams { get; init; }
    public bool IsThis { get; init; }
    public bool HasDefault { get; init; }
}

/// <summary>
/// コンパイルされた関数の定義 (関数の実体は、これとクロージャを組み合わせて作られます)
/// </summary>
public sealed class FunctionTemplate
{
    public FunctionTemplate(string name, Modifiers modifiers, TypeSpec? returnType, IReadOnlyList<ParameterSpec> parameters, CompiledBody body, SourceSpan span)
    {
        Name = name;
        Modifiers = modifiers;
        ReturnType = returnType;
        Parameters = parameters;
        Body = body;
        Span = span;
        for (int i = 0; i < parameters.Count; i++)
        {
            if (parameters[i].IsThis)
            {
                ThisIndex = i;
                break;
            }
        }
        RequiredParameterCount = parameters.Count(p => !p.HasDefault && !p.IsParams);
        IsSimple = parameters.All(p => p.Type is null && !p.IsRef && !p.IsParams && !p.IsThis && !p.HasDefault);
    }

    public string Name { get; }
    public Modifiers Modifiers { get; }
    public TypeSpec? ReturnType { get; }
    public IReadOnlyList<ParameterSpec> Parameters { get; }
    public CompiledBody Body { get; }
    public SourceSpan Span { get; }

    /// <summary>this 修飾子のついた引数の位置 (拡張メソッドでない場合は -1)</summary>
    public int ThisIndex { get; } = -1;

    public int RequiredParameterCount { get; }

    /// <summary>型指定・ref・params・既定値のない引数だけを持つかどうか (引数の束縛の高速化に使用)</summary>
    internal bool IsSimple { get; }

    /// <summary>呼び出し履歴に積まない関数 (フィールドの初期化など) かどうか</summary>
    public bool Hidden { get; init; }
}

/// <summary>
/// スクリプトで定義された関数・メソッド・ラムダ式
/// </summary>
public sealed class UserFunction : ICallable
{
    public UserFunction(FunctionTemplate template, Scope closure, Variable?[][]? environments, ClassDefinition? ownerClass = null)
    {
        Template = template;
        Closure = closure;
        Environments = environments;
        OwnerClass = ownerClass;
    }

    public FunctionTemplate Template { get; }

    /// <summary>関数が定義されたスコープ (クロージャ)</summary>
    public Scope Closure { get; }

    /// <summary>関数が捕捉した、外側の関数の変数の格納場所</summary>
    public Variable?[][]? Environments { get; }

    /// <summary>メソッドの場合、そのメソッドを定義したクラス</summary>
    public ClassDefinition? OwnerClass { get; }

    public string Name => string.IsNullOrEmpty(Template.Name) ? "<lambda>" : Template.Name;

    public bool IsCommand => Template.Modifiers.HasFlag(Modifiers.Command);

    public bool IsVirtual => Template.Modifiers.HasFlag(Modifiers.Virtual);

    public bool IsOverride => Template.Modifiers.HasFlag(Modifiers.Override);

    /// <summary>this 修飾子のついた引数の位置 (拡張メソッドでない場合は -1)</summary>
    public int ThisIndex => Template.ThisIndex;

    public bool IsExtensionMethod => ThisIndex >= 0;

    /// <summary>extonly 修飾子がつけられ、メソッドとしてのみ呼び出せるかどうか</summary>
    public bool ExtensionOnly => Template.Modifiers.HasFlag(Modifiers.ExtOnly);

    public int RequiredParameterCount => Template.RequiredParameterCount;

    private AliceType?[]? m_parameterTypes;
    private AliceType? m_returnType;

    /// <summary>引数の型 (初回の呼び出し時に解決します)</summary>
    internal AliceType?[] GetParameterTypes(Interpreter interpreter)
    {
        if (m_parameterTypes is null)
        {
            var ps = Template.Parameters;
            var types = new AliceType?[ps.Count];
            for (int i = 0; i < ps.Count; i++)
            {
                types[i] = ps[i].Type is { } t ? RuntimeOps.ResolveType(interpreter, t, Closure) : null;
            }
            m_parameterTypes = types;
        }
        return m_parameterTypes;
    }

    internal AliceType? GetReturnType(Interpreter interpreter)
    {
        if (Template.ReturnType is null) return null;
        return m_returnType ??= RuntimeOps.ResolveType(interpreter, Template.ReturnType, Closure);
    }

    public AliceValue Invoke(Interpreter interpreter, CallArguments args)
        => RuntimeOps.CallUserFunction(interpreter, this, args);

    public override string ToString() => Name;
}

/// <summary>
/// コンパイル済みの関数を実行する際の状態
/// </summary>
public sealed class Frame
{
    public Frame(Interpreter interpreter, Scope scope)
    {
        Interpreter = interpreter;
        Scope = scope;
    }

    public Interpreter Interpreter { get; }

    /// <summary>名前を動的に解決する際の起点となるスコープ</summary>
    public Scope Scope { get; }

    /// <summary>実行中の関数 (スクリプトのトップレベルの場合は null)</summary>
    public UserFunction? Function { get; init; }

    /// <summary>関数に渡された引数</summary>
    public CallArguments? Arguments { get; init; }

    /// <summary>捕捉した変数の格納場所</summary>
    public Variable?[][]? Environments { get; init; }

    /// <summary>束縛された引数 (既定値を使用する引数は null)</summary>
    public Variable?[]? Parameters { get; internal set; }

    internal AliceType?[]? ParameterTypes { get; set; }
}

/// <summary>
/// C# で実装された組み込み関数の本体
/// </summary>
public delegate AliceValue NativeFunction(NativeCallContext context);

/// <summary>
/// C# で実装された組み込み関数
/// </summary>
public sealed class BuiltinFunction : ICallable
{
    public BuiltinFunction(string name, int minArgs, int maxArgs, NativeFunction body, bool isCommand = false)
    {
        Name = name;
        MinArgs = minArgs;
        MaxArgs = maxArgs;
        Body = body;
        IsCommand = isCommand;
    }

    public string Name { get; }

    public int MinArgs { get; }

    /// <summary>受け取る引数の最大個数 (-1 の場合は可変長)</summary>
    public int MaxArgs { get; }

    public NativeFunction Body { get; }

    /// <summary>丸括弧なしで呼び出せるかどうか</summary>
    public bool IsCommand { get; }

    /// <summary>メンバーとして参照したとき、引数なしで呼び出されるかどうか (プロパティのように振る舞うかどうか)</summary>
    public bool IsProperty { get; init; }

    public AliceValue Invoke(Interpreter interpreter, CallArguments args)
    {
        if (args.Count < MinArgs)
        {
            throw new AliceException($"関数`{Name}`には少なくとも{MinArgs}個の引数が必要ですが、{args.Count}個の引数が渡されました", ErrorCode.INSUFFICIENT_ARGUMETS);
        }
        if (MaxArgs >= 0 && args.Count > MaxArgs)
        {
            throw new AliceException($"関数`{Name}`は、{MaxArgs}個よりも多く引数を持つことができません", ErrorCode.TOO_MANY_ARGUREMENTS);
        }
        return Body(new NativeCallContext(interpreter, args, Name));
    }

    public override string ToString() => Name;
}

/// <summary>
/// 組み込み関数に渡される呼び出し情報。引数の型変換を補助します。
/// </summary>
public sealed class NativeCallContext
{
    public NativeCallContext(Interpreter interpreter, CallArguments args, string functionName)
    {
        Interpreter = interpreter;
        Arguments = args;
        FunctionName = functionName;
    }

    public Interpreter Interpreter { get; }
    public CallArguments Arguments { get; }
    public string FunctionName { get; }

    public int Count => Arguments.Count;

    public AliceValue this[int index] => Arguments[index];

    /// <summary>メソッドとして呼び出された場合のレシーバー</summary>
    public AliceValue This => Arguments.This ?? throw new AliceException($"`{FunctionName}`はメソッドとして呼び出す必要があります", ErrorCode.INVALID_ARGUMENT_FUNCTION);

    public bool Has(int index) => index < Arguments.Count;

    private AliceException TypeError(int index, string expected)
        => new($"関数`{FunctionName}`の{index + 1}番目の引数には{expected}型の値が必要ですが、{AliceType.Of(Arguments.GetOrNull(index))}型の値が渡されました", ErrorCode.WRONG_TYPE_VARIABLE);

    public double Number(int index)
        => Arguments.GetOrNull(index) switch
        {
            NumberValue n => n.Value,
            BooleanValue b => b.Value ? 1 : 0,
            _ => throw TypeError(index, "number"),
        };

    public double Number(int index, double defaultValue) => Has(index) ? Number(index) : defaultValue;

    public int Int(int index)
    {
        double d = Number(index);
        if (double.IsNaN(d) || d < int.MinValue || d > int.MaxValue)
        {
            throw new AliceException($"関数`{FunctionName}`の{index + 1}番目の引数の値が範囲外です", ErrorCode.NUMBER_OUT_OF_RANGE);
        }
        return (int)d;
    }

    public int Int(int index, int defaultValue) => Has(index) ? Int(index) : defaultValue;

    public string String(int index)
        => Arguments.GetOrNull(index) switch
        {
            StringValue s => s.Value,
            NullValue or VoidValue => throw TypeError(index, "string"),
            var v => v.AsString(),
        };

    public string String(int index, string defaultValue) => Has(index) ? String(index) : defaultValue;

    public string? StringOrNull(int index) => Has(index) && !this[index].IsNull ? String(index) : null;

    public bool Bool(int index)
        => Arguments.GetOrNull(index) switch
        {
            BooleanValue b => b.Value,
            NumberValue n => n.Value != 0,
            _ => throw TypeError(index, "bool"),
        };

    public bool Bool(int index, bool defaultValue) => Has(index) ? Bool(index) : defaultValue;

    public ArrayValue Array(int index)
        => Arguments.GetOrNull(index) as ArrayValue ?? throw TypeError(index, "array");

    public byte[] Bytes(int index)
        => Arguments.GetOrNull(index) switch
        {
            BytesValue b => b.Value,
            StringValue s => System.Text.Encoding.UTF8.GetBytes(s.Value),
            _ => throw TypeError(index, "bytes"),
        };

    public DelegateValue Delegate(int index)
        => Arguments.GetOrNull(index) as DelegateValue ?? throw TypeError(index, "delegate");

    public AliceType Type(int index)
        => Arguments.GetOrNull(index) is TypeValue t ? t.Type : throw TypeError(index, "type");

    /// <summary>デリゲートを呼び出します</summary>
    public AliceValue Call(DelegateValue function, params AliceValue[] args)
        => function.Invoke(Interpreter, new CallArguments(args) { CallSite = Arguments.CallSite, CallerScope = Arguments.CallerScope });

    /// <summary>可変長引数として残りの引数をすべて取得します</summary>
    public AliceValue[] Rest(int startIndex)
        => startIndex >= Count ? System.Array.Empty<AliceValue>() : Arguments.Values.Skip(startIndex).ToArray();
}
