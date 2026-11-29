using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Murasaki.Runtime;

namespace Murasaki.Library;

/// <summary>
/// 標準ライブラリの登録
/// </summary>
public static class StandardLibrary
{
    public static void Register(Interpreter interp)
    {
        CoreLibrary.Register(interp);
        CommonMembers.Register(interp);
        StringMembers.Register(interp);
        ArrayMembers.Register(interp);
        OtherMembers.Register(interp);
        MathLibrary.Register(interp);
        ConsoleLibrary.Register(interp);
        RandomLibrary.Register(interp);
        RegexLibrary.Register(interp);
        DiagnosticsLibrary.Register(interp);
        if (interp.Options.EnableSystemApis)
        {
            IOLibrary.Register(interp);
            EnvironmentLibrary.Register(interp);
        }
    }

    /// <summary>Losetta の string.Format 互換の書式化 ({0}, {1:x} など)</summary>
    public static string Format(string format, IReadOnlyList<AliceValue> args)
    {
        return Regex.Replace(format, @"\{([0-9]+)(?::([^{}]*))?\}", m =>
        {
            int index = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (index >= args.Count) return m.Value;
            var arg = args[index];
            string spec = m.Groups[2].Success ? m.Groups[2].Value : string.Empty;
            if (spec.Length > 0 && arg is NumberValue n)
            {
                try
                {
                    // 整数用の書式 (d, x など) は整数に変換して適用します
                    char kind = char.ToLowerInvariant(spec[0]);
                    if (kind is 'd' or 'x' or 'b')
                    {
                        long l = (long)n.Value;
                        return kind == 'b' ? Convert.ToString(l, 2) : l.ToString(spec, CultureInfo.InvariantCulture);
                    }
                    return n.Value.ToString(spec, CultureInfo.InvariantCulture);
                }
                catch (FormatException)
                {
                    return arg.AsString();
                }
            }
            return arg.AsString();
        });
    }

    internal static BuiltinFunction Fn(string name, int min, int max, NativeFunction body, bool isCommand = false)
        => new(name, min, max, body, isCommand);

    internal static BuiltinFunction Prop(string name, NativeFunction body)
        => new(name, 0, 0, body) { IsProperty = true };

    internal static ArrayValue ToArray(IEnumerable<string> items)
        => new(items.Select(s => (AliceValue)new StringValue(s)));

    internal static ArrayValue ToArray(IEnumerable<AliceValue> items) => new(items);
}

/// <summary>
/// Alice 名前空間の組み込み関数 (print, write, read など)
/// </summary>
internal static class CoreLibrary
{
    public static void Register(Interpreter interp)
    {
        var ns = interp.GlobalNamespace;

        // 定数
        ns.Define("Infinity", new NumberValue(double.PositiveInfinity));
        ns.Define("NaN", new NumberValue(double.NaN));

        ns.DefineFunction(StandardLibrary.Fn("print", 0, -1, ctx =>
        {
            ctx.Interpreter.Write(FormatArgs(ctx) + Environment.NewLine);
            return AliceValue.Void;
        }, isCommand: true));

        ns.DefineFunction(StandardLibrary.Fn("write", 0, -1, ctx =>
        {
            ctx.Interpreter.Write(FormatArgs(ctx));
            return AliceValue.Void;
        }, isCommand: true));

        ns.DefineFunction(StandardLibrary.Fn("read", 0, 0, ctx =>
        {
            var line = ctx.Interpreter.ReadLine();
            return line is null ? AliceValue.Null : new StringValue(line);
        }));

        ns.DefineFunction(StandardLibrary.Fn("exit", 0, 1, ctx => throw new AliceExitException(ctx.Int(0, 0)), isCommand: true));

        ns.DefineFunction(StandardLibrary.Fn("delay", 0, 1, ctx =>
        {
            Thread.Sleep(ctx.Has(0) ? ctx.Int(0) : Timeout.Infinite);
            return AliceValue.Void;
        }));

        ns.DefineFunction(StandardLibrary.Fn("spinwait", 1, 1, ctx =>
        {
            Thread.SpinWait(ctx.Int(0));
            return AliceValue.Void;
        }));

        ns.DefineFunction(StandardLibrary.Fn("include", 1, 1, ctx
            => ctx.Interpreter.IncludeFile(ctx.String(0), ctx.Arguments.CallerScope, onlyOnce: false), isCommand: true));

        ns.DefineFunction(StandardLibrary.Fn("import", 1, 2, ctx
            => ctx.Interpreter.IncludeFile(ctx.String(0), ctx.Arguments.CallerScope, onlyOnce: true), isCommand: true));

        ns.DefineFunction(StandardLibrary.Fn("string_format", 1, -1, ctx
            => new StringValue(StandardLibrary.Format(ctx.String(0), ctx.Rest(1)))));

        ns.DefineFunction(StandardLibrary.Fn("typeof", 1, 1, ctx => new TypeValue(AliceType.Of(ctx[0]))));

        ns.DefineFunction(StandardLibrary.Fn("nameof", 1, 1, ctx => new StringValue(ctx[0] is DelegateValue d ? d.Name : ctx[0].AsString())));

        // 例外オブジェクト: new Exception("メッセージ", エラーコード)
        var exceptionType = AliceType.ForNative("Exception", StandardLibrary.Fn("Exception", 0, 2, ctx =>
            new ExceptionObject(ctx.String(0, string.Empty), ctx.Int(1, (int)ErrorCode.USER_DEFINED))));
        ns.Define("Exception", new TypeValue(exceptionType));

        // Losetta 互換の言語・実装情報
        ns.Define("alice_version", new StringValue(Interpreter.LanguageVersion.ToString()));
    }

    private static string FormatArgs(NativeCallContext ctx)
    {
        if (ctx.Count == 0) return string.Empty;
        if (ctx.Count == 1) return Display(ctx.Interpreter, ctx[0]);
        // print("{0} + {1}", a, b) の形式
        return StandardLibrary.Format(Display(ctx.Interpreter, ctx[0]), ctx.Rest(1));
    }

    internal static string Display(Interpreter interp, AliceValue value)
        => value is ClassInstance ci ? ci.ToDisplayString(interp) : value.AsString();
}

/// <summary>
/// すべての値に共通するメソッド (ToString, Type, Equals など)
/// </summary>
internal static class CommonMembers
{
    public static void Register(Interpreter interp)
    {
        interp.RegisterCommonMember(StandardLibrary.Fn("ToString", 0, 1, ctx =>
        {
            if (ctx.Has(0) && ctx.This is NumberValue n)
            {
                return new StringValue(n.Value.ToString(ctx.String(0), CultureInfo.InvariantCulture));
            }
            return new StringValue(CoreLibrary.Display(ctx.Interpreter, ctx.This));
        }));
        interp.RegisterCommonMember(StandardLibrary.Prop("Type", ctx => new TypeValue(AliceType.Of(ctx.This))));
        interp.RegisterCommonMember(StandardLibrary.Fn("IsNull", 0, 0, ctx => AliceValue.FromBool(ctx.This.IsNull)));
        interp.RegisterCommonMember(StandardLibrary.Prop("HasValue", ctx => AliceValue.FromBool(!ctx.This.IsNull)));
        interp.RegisterCommonMember(StandardLibrary.Fn("Equals", 1, 1, ctx => AliceValue.FromBool(ctx.This.ValueEquals(ctx[0]))));
        interp.RegisterCommonMember(StandardLibrary.Fn("CompareTo", 1, 1, ctx => NumberValue.Of(Operators.Compare(ctx.This, ctx[0]))));
        interp.RegisterCommonMember(StandardLibrary.Fn("Clone", 0, 0, ctx => Operators.Clone(ctx.This, false)));
        interp.RegisterCommonMember(StandardLibrary.Fn("DeepClone", 0, 0, ctx => Operators.Clone(ctx.This, true)));
        interp.RegisterCommonMember(StandardLibrary.Fn("Convert", 1, 2, ctx => Operators.Convert(ctx.This, ctx.Type(0), ctx.Bool(1, false))));
        interp.RegisterCommonMember(StandardLibrary.Fn("GetHashCode", 0, 0, ctx => NumberValue.Of(ctx.This.ValueHashCode())));

        // 数値のメソッド
        interp.RegisterMember(ValueKind.Number, StandardLibrary.Prop("IsInteger", ctx => AliceValue.FromBool(((NumberValue)ctx.This).Value % 1 == 0)));
        interp.RegisterMember(ValueKind.Number, StandardLibrary.Prop("IsNaN", ctx => AliceValue.FromBool(double.IsNaN(((NumberValue)ctx.This).Value))));

        // 型のメソッド
        interp.RegisterMember(ValueKind.Type, StandardLibrary.Prop("Name", ctx => new StringValue(((TypeValue)ctx.This).Type.Name)));
        interp.RegisterMember(ValueKind.Type, StandardLibrary.Fn("ToString", 0, 0, ctx => new StringValue(((TypeValue)ctx.This).Type.ToString())));
        interp.RegisterMember(ValueKind.Type, StandardLibrary.Prop("IsObject", ctx => AliceValue.FromBool(((TypeValue)ctx.This).Type.Kind == ValueKind.Object)));
        interp.RegisterMember(ValueKind.Type, StandardLibrary.Fn("Match", 1, 1, ctx => AliceValue.FromBool(((TypeValue)ctx.This).Type.Matches(ctx[0]))));
        interp.RegisterMember(ValueKind.Type, StandardLibrary.Fn("Activate", 0, -1, ctx =>
        {
            var type = ((TypeValue)ctx.This).Type;
            if (type.Class is not null) return RuntimeOps.Instantiate(ctx.Interpreter, type.Class, new CallArguments(ctx.Arguments.Values));
            if (type.Constructor is not null) return type.Constructor.Invoke(ctx.Interpreter, new CallArguments(ctx.Arguments.Values));
            return type.Kind switch
            {
                ValueKind.Number => NumberValue.Of(0),
                ValueKind.String => StringValue.Empty,
                ValueKind.Boolean => AliceValue.False,
                ValueKind.Array => new ArrayValue(),
                ValueKind.Bytes => new BytesValue(Array.Empty<byte>()),
                _ => AliceValue.Null,
            };
        }));

        // 列挙型のメソッド
        interp.RegisterMember(ValueKind.Enum, StandardLibrary.Fn("GetName", 1, 1, ctx =>
        {
            var e = (EnumValue)ctx.This;
            double v = ctx.Number(0);
            foreach (var m in e.Members)
            {
                if (m.Value == v) return new StringValue(m.Key);
            }
            return AliceValue.Null;
        }));
        interp.RegisterMember(ValueKind.Enum, StandardLibrary.Fn("GetNames", 0, 0, ctx => StandardLibrary.ToArray(((EnumValue)ctx.This).Members.Select(m => m.Key))));
        interp.RegisterMember(ValueKind.Enum, StandardLibrary.Fn("GetValues", 0, 0, ctx => StandardLibrary.ToArray(((EnumValue)ctx.This).Members.Select(m => (AliceValue)NumberValue.Of(m.Value)))));
        interp.RegisterMember(ValueKind.Enum, StandardLibrary.Fn("IsDefined", 1, 1, ctx =>
        {
            var e = (EnumValue)ctx.This;
            return AliceValue.FromBool(ctx[0] is StringValue s ? e.TryGetMember(s.Value, out _) : e.Members.Any(m => m.Value == ctx.Number(0)));
        }));
    }
}

/// <summary>
/// 文字列のメソッド
/// </summary>
internal static class StringMembers
{
    private static string Str(NativeCallContext ctx) => ((StringValue)ctx.This).Value;

    private static StringComparison Comparison(NativeCallContext ctx, int ignoreCaseIndex, int cultureIndex)
    {
        bool ignoreCase = ctx.Bool(ignoreCaseIndex, false);
        bool culture = ctx.Bool(cultureIndex, false);
        return culture
            ? (ignoreCase ? StringComparison.CurrentCultureIgnoreCase : StringComparison.CurrentCulture)
            : (ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    public static void Register(Interpreter interp)
    {
        void M(BuiltinFunction f) => interp.RegisterMember(ValueKind.String, f);
        var Fn = StandardLibrary.Fn;

        M(StandardLibrary.Prop("Length", ctx => NumberValue.Of(Str(ctx).Length)));
        M(StandardLibrary.Prop("Size", ctx => NumberValue.Of(Str(ctx).Length)));
        M(StandardLibrary.Prop("Count", ctx => NumberValue.Of(Str(ctx).Length)));

        M(Fn("IndexOf", 1, 3, ctx => NumberValue.Of(ctx.Count switch
        {
            1 => Str(ctx).IndexOf(ctx.String(0), StringComparison.Ordinal),
            2 => Str(ctx).IndexOf(ctx.String(0), ctx.Int(1), StringComparison.Ordinal),
            _ => Str(ctx).IndexOf(ctx.String(0), ctx.Int(1), ctx.Int(2), StringComparison.Ordinal),
        })));
        M(Fn("LastIndexOf", 1, 3, ctx => NumberValue.Of(ctx.Count switch
        {
            1 => Str(ctx).LastIndexOf(ctx.String(0), StringComparison.Ordinal),
            2 => Str(ctx).LastIndexOf(ctx.String(0), ctx.Int(1), StringComparison.Ordinal),
            _ => Str(ctx).LastIndexOf(ctx.String(0), ctx.Int(1), ctx.Int(2), StringComparison.Ordinal),
        })));
        M(Fn("Insert", 2, 2, ctx => new StringValue(Str(ctx).Insert(ctx.Int(0), ctx[1].AsString()))));
        M(Fn("Remove", 1, 2, ctx =>
        {
            string s = Str(ctx);
            if (ctx[0] is StringValue item) return new StringValue(s.Replace(item.Value, string.Empty));
            return new StringValue(ctx.Count == 1 ? s.Remove(ctx.Int(0)) : s.Remove(ctx.Int(0), ctx.Int(1)));
        }));
        M(Fn("RemoveAt", 1, 1, ctx => new StringValue(Str(ctx).Remove(ctx.Int(0), 1))));
        M(Fn("Trim", 0, 1, ctx => new StringValue(ctx.Has(0) ? Str(ctx).Trim(ctx.String(0).ToCharArray()) : Str(ctx).Trim())));
        M(Fn("TrimStart", 0, 1, ctx => new StringValue(ctx.Has(0) ? Str(ctx).TrimStart(ctx.String(0).ToCharArray()) : Str(ctx).TrimStart())));
        M(Fn("TrimEnd", 0, 1, ctx => new StringValue(ctx.Has(0) ? Str(ctx).TrimEnd(ctx.String(0).ToCharArray()) : Str(ctx).TrimEnd())));
        M(Fn("IsNormalized", 0, 0, ctx => AliceValue.FromBool(Str(ctx).IsNormalized())));
        M(Fn("Normalize", 0, 0, ctx => new StringValue(Str(ctx).Normalize())));
        M(Fn("StartsWith", 1, 3, ctx => AliceValue.FromBool(Str(ctx).StartsWith(ctx.String(0), Comparison(ctx, 1, 2)))));
        M(Fn("EndsWith", 1, 3, ctx => AliceValue.FromBool(Str(ctx).EndsWith(ctx.String(0), Comparison(ctx, 1, 2)))));
        M(Fn("Contains", 1, 3, ctx => AliceValue.FromBool(Str(ctx).Contains(ctx.String(0), Comparison(ctx, 1, 2)))));
        M(Fn("Equals", 1, 3, ctx => AliceValue.FromBool(ctx[0] is StringValue other && string.Equals(Str(ctx), other.Value, Comparison(ctx, 1, 2)))));
        M(Fn("ToUpper", 0, 0, ctx => new StringValue(Str(ctx).ToUpper(CultureInfo.CurrentCulture))));
        M(Fn("ToUpperInvariant", 0, 0, ctx => new StringValue(Str(ctx).ToUpperInvariant())));
        M(Fn("ToLower", 0, 0, ctx => new StringValue(Str(ctx).ToLower(CultureInfo.CurrentCulture))));
        M(Fn("ToLowerInvariant", 0, 0, ctx => new StringValue(Str(ctx).ToLowerInvariant())));
        M(Fn("PadLeft", 1, 2, ctx => new StringValue(Str(ctx).PadLeft(ctx.Int(0), PadChar(ctx, 1)))));
        M(Fn("PadRight", 1, 2, ctx => new StringValue(Str(ctx).PadRight(ctx.Int(0), PadChar(ctx, 1)))));
        M(Fn("PadCenter", 1, 2, ctx =>
        {
            string s = Str(ctx);
            int width = ctx.Int(0);
            char pad = PadChar(ctx, 1);
            if (s.Length >= width) return new StringValue(s);
            int total = width - s.Length;
            int left = total / 2;
            return new StringValue(new string(pad, left) + s + new string(pad, total - left));
        }));
        M(Fn("Format", 0, -1, ctx => new StringValue(StandardLibrary.Format(Str(ctx), ctx.Arguments.Values))));
        M(Fn("Join", 0, -1, ctx =>
        {
            var items = ctx.Count == 1 && ctx[0] is ArrayValue a ? a.Items : ctx.Arguments.Values;
            return new StringValue(string.Join(Str(ctx), items.Select(i => i.AsString())));
        }));
        M(Fn("IsNullOrEmpty", 0, 0, ctx => AliceValue.FromBool(string.IsNullOrEmpty(Str(ctx)))));
        M(Fn("IsEmptyOrWhiteSpace", 0, 0, ctx => AliceValue.FromBool(string.IsNullOrWhiteSpace(Str(ctx)))));
        M(Fn("IsNullOrWhiteSpace", 0, 0, ctx => AliceValue.FromBool(string.IsNullOrWhiteSpace(Str(ctx)))));
        M(Fn("Replace", 2, 4, ctx => new StringValue(Str(ctx).Replace(ctx.String(0), ctx.String(1), Comparison(ctx, 2, 3)))));
        M(Fn("ReplaceLineEndings", 0, 1, ctx => new StringValue(ctx.Has(0) ? Str(ctx).ReplaceLineEndings(ctx.String(0)) : Str(ctx).ReplaceLineEndings())));
        M(Fn("Split", 0, 1, ctx =>
        {
            string s = Str(ctx);
            if (!ctx.Has(0)) return StandardLibrary.ToArray(s.Select(c => c.ToString()));
            return StandardLibrary.ToArray(s.Split(ctx.String(0)));
        }));
        M(Fn("SplitLines", 0, 0, ctx => StandardLibrary.ToArray(Str(ctx).Split('\n').Select(l => l.TrimEnd('\r')))));
        M(Fn("Substring", 1, 2, ctx => new StringValue(ctx.Count == 1 ? Str(ctx).Substring(ctx.Int(0)) : Str(ctx).Substring(ctx.Int(0), ctx.Int(1)))));
        M(Fn("Repeat", 1, 1, ctx =>
        {
            int n = ctx.Int(0);
            if (n < 0) throw new AliceException("繰り返し回数には0以上の値を指定する必要があります", ErrorCode.NUMBER_OUT_OF_RANGE);
            return new StringValue(string.Concat(Enumerable.Repeat(Str(ctx), n)));
        }));
        M(Fn("Indent", 1, 2, ctx =>
        {
            string indent = string.Concat(Enumerable.Repeat(ctx.String(1, " "), ctx.Int(0)));
            return new StringValue(string.Join('\n', Str(ctx).Split('\n').Select(l => indent + l)));
        }));
        M(Fn("GetBytes", 0, 1, ctx =>
        {
            var encoding = !ctx.Has(0) ? Encoding.UTF8
                : ctx[0] is NumberValue ? Encoding.GetEncoding(ctx.Int(0))
                : Encoding.GetEncoding(ctx.String(0));
            return new BytesValue(encoding.GetBytes(Str(ctx)));
        }));
        M(Fn("Reverse", 0, 0, ctx =>
        {
            var chars = Str(ctx).ToCharArray();
            Array.Reverse(chars);
            return new StringValue(new string(chars));
        }));
        M(Fn("ToCharArray", 0, 0, ctx => StandardLibrary.ToArray(Str(ctx).Select(c => c.ToString()))));
        M(Fn("CodePointAt", 1, 1, ctx => NumberValue.Of(char.ConvertToUtf32(Str(ctx), ctx.Int(0)))));
    }

    private static char PadChar(NativeCallContext ctx, int index)
    {
        if (!ctx.Has(index)) return ' ';
        string s = ctx.String(index);
        return s.Length > 0 ? s[0] : ' ';
    }
}

/// <summary>
/// 配列のメソッド (Add, Where, Select など)
/// </summary>
internal static class ArrayMembers
{
    private static ArrayValue Arr(NativeCallContext ctx) => (ArrayValue)ctx.This;

    private static bool Test(NativeCallContext ctx, DelegateValue predicate, AliceValue item)
        => ctx.Call(predicate, item).AsBool();

    private static Func<AliceValue, bool> Matcher(NativeCallContext ctx, int index)
    {
        var arg = ctx[index];
        if (arg is DelegateValue d) return item => Test(ctx, d, item);
        return item => item.ValueEquals(arg);
    }

    private static void CheckElement(ArrayValue a, AliceValue item)
    {
        if (a.ElementType is not null && !a.ElementType.Matches(item))
        {
            throw new AliceException($"`{a.ElementType}`型の配列に`{AliceType.Of(item)}`型の値を格納することはできません", ErrorCode.TYPE_MISMATCH);
        }
    }

    public static void Register(Interpreter interp)
    {
        void M(BuiltinFunction f) => interp.RegisterMember(ValueKind.Array, f);
        var Fn = StandardLibrary.Fn;

        M(StandardLibrary.Prop("Length", ctx => NumberValue.Of(Arr(ctx).Count)));
        M(StandardLibrary.Prop("Size", ctx => NumberValue.Of(Arr(ctx).Count)));
        M(StandardLibrary.Prop("Count", ctx => NumberValue.Of(Arr(ctx).Count)));
        M(StandardLibrary.Prop("Keys", ctx => StandardLibrary.ToArray(Arr(ctx).KeyNames)));
        M(Fn("GetKeys", 0, 0, ctx => StandardLibrary.ToArray(Arr(ctx).KeyNames)));
        M(Fn("ContainsKey", 1, 1, ctx => AliceValue.FromBool(Arr(ctx).TryGetByKey(ctx.String(0), out _))));
        M(Fn("RemoveKey", 1, 1, ctx => AliceValue.FromBool(Arr(ctx).RemoveKey(ctx.String(0)))));

        M(Fn("Add", 0, -1, ctx =>
        {
            var a = Arr(ctx);
            foreach (var item in ctx.Arguments.Values)
            {
                CheckElement(a, item);
                a.Items.Add(item);
            }
            return AliceValue.Void;
        }));
        M(Fn("AddRange", 1, 1, ctx =>
        {
            var a = Arr(ctx);
            foreach (var item in ctx.Array(0).Items.ToList())
            {
                CheckElement(a, item);
                a.Items.Add(item);
            }
            return AliceValue.Void;
        }));
        M(Fn("Insert", 2, 2, ctx =>
        {
            var a = Arr(ctx);
            CheckElement(a, ctx[1]);
            a.Items.Insert(ctx.Int(0), ctx[1]);
            a.InvalidateKeys();
            return AliceValue.Void;
        }));
        M(Fn("Remove", 0, -1, ctx =>
        {
            var a = Arr(ctx);
            foreach (var item in ctx.Arguments.Values)
            {
                int index = a.Items.FindIndex(x => x.ValueEquals(item));
                if (index < 0)
                {
                    throw new AliceException("配列に対象の変数が見つかりませんでした", ErrorCode.COULDNT_FIND_ITEM);
                }
                a.RemoveAt(index);
            }
            return AliceValue.Void;
        }));
        M(Fn("RemoveAt", 1, 1, ctx =>
        {
            var a = Arr(ctx);
            int index = ctx.Int(0);
            if (index < 0 || index >= a.Count) throw new AliceException($"インデックス`{index}`は範囲外です (要素数: {a.Count})", ErrorCode.INDEX_OUT_OF_RANGE);
            a.RemoveAt(index);
            return AliceValue.Void;
        }));
        M(Fn("RemoveRange", 2, 2, ctx =>
        {
            var a = Arr(ctx);
            a.Items.RemoveRange(ctx.Int(0), ctx.Int(1));
            a.InvalidateKeys();
            return AliceValue.Void;
        }));
        M(Fn("RemoveAll", 1, 1, ctx =>
        {
            var a = Arr(ctx);
            var match = Matcher(ctx, 0);
            int removed = a.Items.RemoveAll(x => match(x));
            a.InvalidateKeys();
            return NumberValue.Of(removed);
        }));
        M(Fn("Clear", 0, 0, ctx =>
        {
            Arr(ctx).ClearItems();
            return AliceValue.Void;
        }));
        M(Fn("Contains", 1, 1, ctx => AliceValue.FromBool(Arr(ctx).Items.Any(x => x.ValueEquals(ctx[0])))));
        M(Fn("Exists", 1, 1, ctx => AliceValue.FromBool(Arr(ctx).Items.ToList().Any(Matcher(ctx, 0)))));
        M(Fn("Find", 1, 1, ctx => Arr(ctx).Items.ToList().FirstOrDefault(Matcher(ctx, 0)) ?? AliceValue.Null));
        M(Fn("FindLast", 1, 1, ctx => Arr(ctx).Items.ToList().LastOrDefault(Matcher(ctx, 0)) ?? AliceValue.Null));
        M(Fn("FindAll", 1, 1, ctx => StandardLibrary.ToArray(Arr(ctx).Items.ToList().Where(Matcher(ctx, 0)).ToList())));
        M(Fn("FindIndex", 1, 1, ctx => { var m = Matcher(ctx, 0); return NumberValue.Of(Arr(ctx).Items.ToList().FindIndex(x => m(x))); }));
        M(Fn("FindLastIndex", 1, 1, ctx => { var m = Matcher(ctx, 0); return NumberValue.Of(Arr(ctx).Items.ToList().FindLastIndex(x => m(x))); }));
        M(Fn("IndexOf", 1, 3, ctx =>
        {
            var items = Arr(ctx).Items;
            int start = ctx.Int(1, 0);
            int count = ctx.Int(2, items.Count - start);
            for (int i = start; i < start + count && i < items.Count; i++)
            {
                if (items[i].ValueEquals(ctx[0])) return NumberValue.Of(i);
            }
            return NumberValue.Of(-1);
        }));
        M(Fn("LastIndexOf", 1, 1, ctx =>
        {
            var items = Arr(ctx).Items;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                if (items[i].ValueEquals(ctx[0])) return NumberValue.Of(i);
            }
            return NumberValue.Of(-1);
        }));
        M(Fn("BinarySearch", 1, 1, ctx => NumberValue.Of(Arr(ctx).Items.BinarySearch(ctx[0], AliceValueComparer.Instance))));
        M(Fn("All", 1, 1, ctx => { var d = ctx.Delegate(0); return AliceValue.FromBool(Arr(ctx).Items.ToList().All(x => Test(ctx, d, x))); }));
        M(Fn("Any", 0, 1, ctx =>
        {
            if (!ctx.Has(0)) return AliceValue.FromBool(Arr(ctx).Count > 0);
            var d = ctx.Delegate(0);
            return AliceValue.FromBool(Arr(ctx).Items.ToList().Any(x => Test(ctx, d, x)));
        }));
        M(Fn("SequenceEqual", 1, 1, ctx => AliceValue.FromBool(Arr(ctx).ValueEquals(ctx.Array(0)))));
        M(Fn("OfType", 1, 1, ctx => { var t = ctx.Type(0); return StandardLibrary.ToArray(Arr(ctx).Items.Where(x => !x.IsNull && t.Matches(x)).ToList()); }));
        M(Fn("Convert", 1, 1, ctx => { var t = ctx.Type(0); return StandardLibrary.ToArray(Arr(ctx).Items.Select(x => Operators.Convert(x, t)).ToList()); }));
        M(Fn("Where", 1, 1, ctx => { var d = ctx.Delegate(0); return StandardLibrary.ToArray(Arr(ctx).Items.ToList().Where(x => Test(ctx, d, x)).ToList()); }));
        M(Fn("Select", 1, 1, ctx => { var d = ctx.Delegate(0); return StandardLibrary.ToArray(Arr(ctx).Items.ToList().Select(x => ctx.Call(d, x)).ToList()); }));
        M(Fn("SelectMany", 1, 1, ctx =>
        {
            var d = ctx.Delegate(0);
            var result = new List<AliceValue>();
            foreach (var x in Arr(ctx).Items.ToList())
            {
                var r = ctx.Call(d, x);
                if (r is ArrayValue ra) result.AddRange(ra.Items); else result.Add(r);
            }
            return StandardLibrary.ToArray(result);
        }));
        M(Fn("Distinct", 0, 0, ctx => StandardLibrary.ToArray(Arr(ctx).Items.Distinct(AliceValueComparer.Instance).ToList())));
        M(Fn("Skip", 1, 1, ctx => StandardLibrary.ToArray(Arr(ctx).Items.Skip(ctx.Int(0)).ToList())));
        M(Fn("SkipLast", 1, 1, ctx => StandardLibrary.ToArray(Arr(ctx).Items.SkipLast(ctx.Int(0)).ToList())));
        M(Fn("SkipWhile", 1, 1, ctx => { var d = ctx.Delegate(0); return StandardLibrary.ToArray(Arr(ctx).Items.ToList().SkipWhile(x => Test(ctx, d, x)).ToList()); }));
        M(Fn("Take", 1, 1, ctx => StandardLibrary.ToArray(Arr(ctx).Items.Take(ctx.Int(0)).ToList())));
        M(Fn("TakeLast", 1, 1, ctx => StandardLibrary.ToArray(Arr(ctx).Items.TakeLast(ctx.Int(0)).ToList())));
        M(Fn("TakeWhile", 1, 1, ctx => { var d = ctx.Delegate(0); return StandardLibrary.ToArray(Arr(ctx).Items.ToList().TakeWhile(x => Test(ctx, d, x)).ToList()); }));
        M(Fn("OrderBy", 0, 1, ctx =>
        {
            var items = Arr(ctx).Items.ToList();
            if (!ctx.Has(0)) return StandardLibrary.ToArray(items.OrderBy(x => x, AliceValueComparer.Instance).ToList());
            var d = ctx.Delegate(0);
            return StandardLibrary.ToArray(items.OrderBy(x => ctx.Call(d, x), AliceValueComparer.Instance).ToList());
        }));
        M(Fn("OrderByDescending", 0, 1, ctx =>
        {
            var items = Arr(ctx).Items.ToList();
            if (!ctx.Has(0)) return StandardLibrary.ToArray(items.OrderByDescending(x => x, AliceValueComparer.Instance).ToList());
            var d = ctx.Delegate(0);
            return StandardLibrary.ToArray(items.OrderByDescending(x => ctx.Call(d, x), AliceValueComparer.Instance).ToList());
        }));
        M(Fn("Union", 1, 1, ctx => StandardLibrary.ToArray(Arr(ctx).Items.Union(ctx.Array(0).Items, AliceValueComparer.Instance).ToList())));
        M(Fn("Except", 1, 1, ctx => StandardLibrary.ToArray(Arr(ctx).Items.Except(ctx.Array(0).Items, AliceValueComparer.Instance).ToList())));
        M(Fn("Intersect", 1, 1, ctx => StandardLibrary.ToArray(Arr(ctx).Items.Intersect(ctx.Array(0).Items, AliceValueComparer.Instance).ToList())));
        M(Fn("Concat", 1, 1, ctx => StandardLibrary.ToArray(Arr(ctx).Items.Concat(ctx.Array(0).Items).ToList())));
        M(Fn("Sort", 0, 1, ctx =>
        {
            var a = Arr(ctx);
            if (ctx.Has(0))
            {
                var d = ctx.Delegate(0);
                var sorted = a.Items.OrderBy(x => x, Comparer<AliceValue>.Create((x, y) => (int)ctx.Call(d, x, y).AsDoubleOrZero())).ToList();
                a.Items.Clear();
                a.Items.AddRange(sorted);
            }
            else
            {
                var sorted = a.Items.OrderBy(x => x, AliceValueComparer.Instance).ToList();
                a.Items.Clear();
                a.Items.AddRange(sorted);
            }
            a.InvalidateKeys();
            return AliceValue.Void;
        }));
        M(Fn("Reverse", 0, 2, ctx =>
        {
            var a = Arr(ctx);
            if (ctx.Count == 2) a.Items.Reverse(ctx.Int(0), ctx.Int(1));
            else a.Items.Reverse();
            a.InvalidateKeys();
            return AliceValue.Void;
        }));
        M(Fn("Flatten", 0, 0, ctx =>
        {
            var a = Arr(ctx);
            var result = new List<AliceValue>();
            void Visit(IEnumerable<AliceValue> items)
            {
                foreach (var i in items)
                {
                    if (i is ArrayValue inner) Visit(inner.Items); else result.Add(i);
                }
            }
            Visit(a.Items.ToList());
            a.Items.Clear();
            a.Items.AddRange(result);
            a.InvalidateKeys();
            return AliceValue.Void;
        }));
        M(Fn("Foreach", 1, 1, ctx =>
        {
            var d = ctx.Delegate(0);
            foreach (var item in Arr(ctx).Items.ToList()) ctx.Call(d, item);
            return AliceValue.Void;
        }));
        M(Fn("ForEach", 1, 1, ctx =>
        {
            var d = ctx.Delegate(0);
            foreach (var item in Arr(ctx).Items.ToList()) ctx.Call(d, item);
            return AliceValue.Void;
        }));
        M(Fn("Sum", 0, 1, ctx => NumberValue.Of(Numbers(ctx).Sum())));
        M(Fn("Max", 0, 1, ctx => { var n = Numbers(ctx); return n.Count == 0 ? AliceValue.Null : NumberValue.Of(n.Max()); }));
        M(Fn("Min", 0, 1, ctx => { var n = Numbers(ctx); return n.Count == 0 ? AliceValue.Null : NumberValue.Of(n.Min()); }));
        M(Fn("Mean", 0, 1, ctx => { var n = Numbers(ctx); return n.Count == 0 ? NumberValue.Of(double.NaN) : NumberValue.Of(n.Average()); }));
        M(Fn("Average", 0, 1, ctx => { var n = Numbers(ctx); return n.Count == 0 ? NumberValue.Of(double.NaN) : NumberValue.Of(n.Average()); }));
        M(Fn("Aggregate", 1, 2, ctx =>
        {
            var items = Arr(ctx).Items.ToList();
            if (ctx.Count == 2)
            {
                var seed = ctx[0];
                var f = ctx.Delegate(1);
                return items.Aggregate(seed, (acc, x) => ctx.Call(f, acc, x));
            }
            var d = ctx.Delegate(0);
            if (items.Count == 0) throw new AliceException("空の配列に対してAggregateを使用することはできません", ErrorCode.COULDNT_FIND_ITEM);
            return items.Aggregate((acc, x) => ctx.Call(d, acc, x));
        }));
        M(Fn("First", 0, 1, ctx =>
        {
            var items = Arr(ctx).Items.ToList();
            var found = ctx.Has(0) ? items.Where(Matcher(ctx, 0)).ToList() : items;
            return found.Count > 0 ? found[0] : throw new AliceException("配列に要素が存在しません", ErrorCode.COULDNT_FIND_ITEM);
        }));
        M(Fn("FirstOrDefault", 0, 1, ctx =>
        {
            var items = Arr(ctx).Items.ToList();
            return (ctx.Has(0) ? items.FirstOrDefault(Matcher(ctx, 0)) : items.FirstOrDefault()) ?? AliceValue.Null;
        }));
        M(Fn("Last", 0, 1, ctx =>
        {
            var items = Arr(ctx).Items.ToList();
            var found = ctx.Has(0) ? items.Where(Matcher(ctx, 0)).ToList() : items;
            return found.Count > 0 ? found[^1] : throw new AliceException("配列に要素が存在しません", ErrorCode.COULDNT_FIND_ITEM);
        }));
        M(Fn("LastOrDefault", 0, 1, ctx =>
        {
            var items = Arr(ctx).Items.ToList();
            return (ctx.Has(0) ? items.LastOrDefault(Matcher(ctx, 0)) : items.LastOrDefault()) ?? AliceValue.Null;
        }));
        M(Fn("Single", 0, 0, ctx => Arr(ctx).Count == 1 ? Arr(ctx).Items[0] : throw new AliceException("配列の要素が1つではありません", ErrorCode.COULDNT_FIND_ITEM)));
        M(Fn("SingleOrDefault", 0, 0, ctx => Arr(ctx).Count == 1 ? Arr(ctx).Items[0] : AliceValue.Null));
        M(Fn("Join", 0, 1, ctx => new StringValue(string.Join(ctx.String(0, ", "), Arr(ctx).Items.Select(i => CoreLibrary.Display(ctx.Interpreter, i))))));
        M(Fn("Slice", 1, 2, ctx =>
        {
            var items = Arr(ctx).Items;
            int start = ctx.Int(0);
            int length = ctx.Int(1, items.Count - start);
            return StandardLibrary.ToArray(items.Skip(start).Take(length).ToList());
        }));
        M(Fn("Push", 1, -1, ctx =>
        {
            foreach (var item in ctx.Arguments.Values) Arr(ctx).Items.Add(item);
            return NumberValue.Of(Arr(ctx).Count);
        }));
        M(Fn("Pop", 0, 0, ctx =>
        {
            var a = Arr(ctx);
            if (a.Count == 0) throw new AliceException("配列に要素が存在しません", ErrorCode.COULDNT_FIND_ITEM);
            var last = a.Items[^1];
            a.RemoveAt(a.Count - 1);
            return last;
        }));
        M(Fn("GetEnumerator", 0, 0, ctx => ctx.This));
    }

    private static List<double> Numbers(NativeCallContext ctx)
    {
        var items = Arr(ctx).Items.ToList();
        if (ctx.Has(0))
        {
            var d = ctx.Delegate(0);
            return items.Select(x => ctx.Call(d, x).AsDoubleOrZero()).ToList();
        }
        return items.Select(x => x is NumberValue n ? n.Value : throw new AliceException("配列に数値以外の要素が含まれています", ErrorCode.WRONG_TYPE_VARIABLE)).ToList();
    }
}

/// <summary>
/// バイト列・デリゲートのメソッド
/// </summary>
internal static class OtherMembers
{
    public static void Register(Interpreter interp)
    {
        var Fn = StandardLibrary.Fn;
        void B(BuiltinFunction f) => interp.RegisterMember(ValueKind.Bytes, f);
        void D(BuiltinFunction f) => interp.RegisterMember(ValueKind.Delegate, f);
        static byte[] Bytes(NativeCallContext ctx) => ((BytesValue)ctx.This).Value;
        static DelegateValue Del(NativeCallContext ctx) => (DelegateValue)ctx.This;

        B(StandardLibrary.Prop("Length", ctx => NumberValue.Of(Bytes(ctx).Length)));
        B(StandardLibrary.Prop("Size", ctx => NumberValue.Of(Bytes(ctx).Length)));
        B(StandardLibrary.Prop("Count", ctx => NumberValue.Of(Bytes(ctx).Length)));
        B(Fn("ToString", 0, 1, ctx =>
        {
            var encoding = !ctx.Has(0) ? Encoding.UTF8
                : ctx[0] is NumberValue ? Encoding.GetEncoding(ctx.Int(0))
                : Encoding.GetEncoding(ctx.String(0));
            return new StringValue(encoding.GetString(Bytes(ctx)));
        }));
        B(Fn("ToBase64", 0, 3, ctx =>
        {
            var data = Bytes(ctx);
            if (ctx.Count >= 2)
            {
                var opt = ctx.Bool(2, false) ? Base64FormattingOptions.InsertLineBreaks : Base64FormattingOptions.None;
                return new StringValue(Convert.ToBase64String(data, ctx.Int(0), ctx.Int(1), opt));
            }
            var options = ctx.Count == 1 && ctx.Bool(0) ? Base64FormattingOptions.InsertLineBreaks : Base64FormattingOptions.None;
            return new StringValue(Convert.ToBase64String(data, options));
        }));
        B(Fn("ToHex", 0, 0, ctx => new StringValue(Convert.ToHexString(Bytes(ctx)))));
        B(Fn("ToArray", 0, 0, ctx => StandardLibrary.ToArray(Bytes(ctx).Select(b => (AliceValue)NumberValue.Of(b)).ToList())));

        D(StandardLibrary.Prop("Length", ctx => NumberValue.Of(Del(ctx).Functions.Count)));
        D(StandardLibrary.Prop("Size", ctx => NumberValue.Of(Del(ctx).Functions.Count)));
        D(StandardLibrary.Prop("Name", ctx => new StringValue(Del(ctx).Name)));
        D(Fn("Invoke", 0, -1, ctx => Del(ctx).Invoke(ctx.Interpreter, new CallArguments(ctx.Arguments.Values) { CallSite = ctx.Arguments.CallSite, CallerScope = ctx.Arguments.CallerScope })));
        D(Fn("BeginInvoke", 0, -1, ctx =>
        {
            // スレッドを使用せず、同期的に呼び出します
            Del(ctx).Invoke(ctx.Interpreter, new CallArguments(ctx.Arguments.Values));
            return AliceValue.Void;
        }));
        D(Fn("Contains", 1, 1, ctx =>
        {
            var other = ctx.Delegate(0);
            return AliceValue.FromBool(other.Functions.All(f => Del(ctx).Functions.Any(g => DelegateValue.SameCallable(f, g))));
        }));
    }
}

internal static class ValueExtensions
{
    public static double AsDoubleOrZero(this AliceValue value) => value switch
    {
        NumberValue n => n.Value,
        BooleanValue b => b.Value ? 1 : 0,
        _ => 0,
    };
}
