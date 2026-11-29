using System.Globalization;
using System.Text;

namespace Murasaki.Runtime;

/// <summary>
/// AliceScript の値の種類
/// </summary>
public enum ValueKind
{
    Null,
    Void,
    Number,
    String,
    Boolean,
    Array,
    Bytes,
    Delegate,
    Object,
    Enum,
    Type,
}

/// <summary>
/// AliceScript の値の基底クラス
/// </summary>
public abstract class AliceValue
{
    public abstract ValueKind Kind { get; }

    public bool IsNull => Kind is ValueKind.Null or ValueKind.Void;

    /// <summary>値を文字列として表現します (print などで使用)</summary>
    public abstract string AsString();

    public override string ToString() => AsString();

    public virtual bool ValueEquals(AliceValue other) => ReferenceEquals(this, other);

    public virtual int ValueHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);

    /// <summary>値を真理値として評価します</summary>
    public virtual bool AsBool() => true;

    public static readonly NullValue Null = NullValue.Instance;
    public static readonly VoidValue Void = VoidValue.Instance;
    public static readonly BooleanValue True = new(true);
    public static readonly BooleanValue False = new(false);

    public static BooleanValue FromBool(bool b) => b ? True : False;

    public static AliceValue From(object? obj) => obj switch
    {
        null => Null,
        AliceValue v => v,
        bool b => FromBool(b),
        string s => new StringValue(s),
        char c => new StringValue(c.ToString()),
        double d => new NumberValue(d),
        float f => new NumberValue(f),
        int i => new NumberValue(i),
        long l => new NumberValue(l),
        uint ui => new NumberValue(ui),
        ulong ul => new NumberValue(ul),
        short sh => new NumberValue(sh),
        ushort us => new NumberValue(us),
        byte by => new NumberValue(by),
        sbyte sb => new NumberValue(sb),
        decimal m => new NumberValue((double)m),
        byte[] bytes => new BytesValue(bytes),
        IEnumerable<AliceValue> seq => new ArrayValue(seq),
        IEnumerable<string> seq => new ArrayValue(seq.Select(s => (AliceValue)new StringValue(s))),
        IEnumerable<double> seq => new ArrayValue(seq.Select(d => (AliceValue)new NumberValue(d))),
        System.Collections.IEnumerable seq => new ArrayValue(seq.Cast<object?>().Select(From)),
        _ => new StringValue(obj.ToString() ?? string.Empty),
    };

    public static string KindName(ValueKind kind) => kind switch
    {
        ValueKind.Null => "null",
        ValueKind.Void => "void",
        ValueKind.Number => "number",
        ValueKind.String => "string",
        ValueKind.Boolean => "bool",
        ValueKind.Array => "array",
        ValueKind.Bytes => "bytes",
        ValueKind.Delegate => "delegate",
        ValueKind.Object => "object",
        ValueKind.Enum => "enum",
        ValueKind.Type => "type",
        _ => kind.ToString().ToLowerInvariant(),
    };
}

public sealed class NullValue : AliceValue
{
    public static readonly NullValue Instance = new();
    private NullValue() { }
    public override ValueKind Kind => ValueKind.Null;
    public override string AsString() => string.Empty;
    public override bool AsBool() => false;
    public override bool ValueEquals(AliceValue other) => other.IsNull;
    public override int ValueHashCode() => 0;
}

/// <summary>
/// 値を返さない関数の戻り値
/// </summary>
public sealed class VoidValue : AliceValue
{
    public static readonly VoidValue Instance = new();
    private VoidValue() { }
    public override ValueKind Kind => ValueKind.Void;
    public override string AsString() => string.Empty;
    public override bool AsBool() => false;
    public override bool ValueEquals(AliceValue other) => other.IsNull;
    public override int ValueHashCode() => 0;
}

public sealed class NumberValue : AliceValue
{
    public NumberValue(double value) => Value = value;
    public double Value { get; }
    public override ValueKind Kind => ValueKind.Number;
    public override string AsString() => FormatNumber(Value);
    public override bool AsBool() => Value != 0 && !double.IsNaN(Value);
    public override bool ValueEquals(AliceValue other) => other is NumberValue n && n.Value.Equals(Value);
    public override int ValueHashCode() => Value.GetHashCode();

    public static string FormatNumber(double value)
    {
        if (double.IsPositiveInfinity(value)) return "Infinity";
        if (double.IsNegativeInfinity(value)) return "-Infinity";
        if (double.IsNaN(value)) return "NaN";
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static readonly NumberValue[] s_small = Enumerable.Range(-16, 273).Select(i => new NumberValue(i)).ToArray();

    public static NumberValue Of(double value)
    {
        if (value >= -16 && value <= 256 && value == Math.Floor(value) && !(value == 0 && double.IsNegative(value)))
        {
            return s_small[(int)value + 16];
        }
        return new NumberValue(value);
    }
}

public sealed class StringValue : AliceValue
{
    public static readonly StringValue Empty = new(string.Empty);
    public StringValue(string value) => Value = value;
    public string Value { get; }
    public override ValueKind Kind => ValueKind.String;
    public override string AsString() => Value;
    public override bool AsBool() => Value.Length > 0;
    public override bool ValueEquals(AliceValue other) => other is StringValue s && string.Equals(s.Value, Value, StringComparison.Ordinal);
    public override int ValueHashCode() => StringComparer.Ordinal.GetHashCode(Value);
}

public sealed class BooleanValue : AliceValue
{
    internal BooleanValue(bool value) => Value = value;
    public bool Value { get; }
    public override ValueKind Kind => ValueKind.Boolean;
    public override string AsString() => Value ? "true" : "false";
    public override bool AsBool() => Value;
    public override bool ValueEquals(AliceValue other) => other is BooleanValue b && b.Value == Value;
    public override int ValueHashCode() => Value ? 1 : 2;
}

/// <summary>
/// 配列。Losetta と同様に、文字列のキーを持つ要素 (連想配列) を含めることができます。
/// </summary>
public sealed class ArrayValue : AliceValue
{
    public ArrayValue() => Items = new List<AliceValue>();
    public ArrayValue(IEnumerable<AliceValue> items) => Items = new List<AliceValue>(items);
    public ArrayValue(List<AliceValue> items, bool share) => Items = share ? items : new List<AliceValue>(items);

    public List<AliceValue> Items { get; }

    /// <summary>キー → 要素の位置</summary>
    public Dictionary<string, int>? Keys { get; private set; }

    /// <summary>要素の型の制約 (array&lt;number&gt; のような型付き配列の場合)</summary>
    public AliceType? ElementType { get; set; }

    public override ValueKind Kind => ValueKind.Array;

    public int Count => Items.Count;

    public bool HasKeys => Keys is { Count: > 0 };

    public bool TryGetByKey(string key, out AliceValue value)
    {
        if (Keys is not null && Keys.TryGetValue(key, out int index) && index < Items.Count)
        {
            value = Items[index];
            return true;
        }
        value = AliceValue.Null;
        return false;
    }

    public void SetByKey(string key, AliceValue value)
    {
        Keys ??= new Dictionary<string, int>(StringComparer.Ordinal);
        if (Keys.TryGetValue(key, out int index) && index < Items.Count)
        {
            Items[index] = value;
        }
        else
        {
            Keys[key] = Items.Count;
            Items.Add(value);
        }
    }

    public bool RemoveKey(string key)
    {
        if (Keys is null || !Keys.TryGetValue(key, out int index))
        {
            return false;
        }
        RemoveAt(index);
        return true;
    }

    public void RemoveAt(int index)
    {
        Items.RemoveAt(index);
        if (Keys is null) return;
        string? removedKey = null;
        foreach (var (k, i) in Keys)
        {
            if (i == index) removedKey = k;
        }
        if (removedKey is not null) Keys.Remove(removedKey);
        foreach (var k in Keys.Keys.ToList())
        {
            if (Keys[k] > index) Keys[k]--;
        }
    }

    public void ClearItems()
    {
        Items.Clear();
        Keys = null;
    }

    /// <summary>要素の並びが変わった (ソートなど) 場合にキーを破棄します</summary>
    public void InvalidateKeys() => Keys = null;

    public IEnumerable<string> KeyNames => Keys is null ? Enumerable.Empty<string>() : Keys.OrderBy(k => k.Value).Select(k => k.Key);

    public ArrayValue ShallowCopy()
    {
        var copy = new ArrayValue(Items) { ElementType = ElementType };
        if (Keys is not null) copy.Keys = new Dictionary<string, int>(Keys, StringComparer.Ordinal);
        return copy;
    }

    public override string AsString()
    {
        var sb = new StringBuilder();
        sb.Append('[');
        for (int i = 0; i < Items.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(Items[i].AsString());
        }
        sb.Append(']');
        return sb.ToString();
    }

    public override bool ValueEquals(AliceValue other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is not ArrayValue a || a.Items.Count != Items.Count) return false;
        for (int i = 0; i < Items.Count; i++)
        {
            if (!Items[i].ValueEquals(a.Items[i])) return false;
        }
        return true;
    }

    public override int ValueHashCode()
    {
        var hash = new HashCode();
        foreach (var item in Items) hash.Add(item.ValueHashCode());
        return hash.ToHashCode();
    }
}

public sealed class BytesValue : AliceValue
{
    public BytesValue(byte[] value) => Value = value;
    public byte[] Value { get; }
    public override ValueKind Kind => ValueKind.Bytes;
    public override string AsString() => Encoding.UTF8.GetString(Value);
    public override bool ValueEquals(AliceValue other) => other is BytesValue b && b.Value.AsSpan().SequenceEqual(Value);
    public override int ValueHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Value);
        return hash.ToHashCode();
    }
}

/// <summary>
/// 列挙型。各メンバーは数値を持ちます。
/// </summary>
public sealed class EnumValue : AliceValue
{
    public EnumValue(string name, IReadOnlyList<KeyValuePair<string, double>> members)
    {
        Name = name;
        Members = members;
        foreach (var (k, v) in members) m_map[k] = v;
    }

    private readonly Dictionary<string, double> m_map = new(StringComparer.OrdinalIgnoreCase);

    public string Name { get; }
    public IReadOnlyList<KeyValuePair<string, double>> Members { get; }
    public override ValueKind Kind => ValueKind.Enum;

    public bool TryGetMember(string name, out double value) => m_map.TryGetValue(name, out value);

    public override string AsString() => "{ " + string.Join(' ', Members.Select(m => m.Key)) + " }";
}

/// <summary>
/// 型を表す値 (number, string, ユーザー定義クラスなど)
/// </summary>
public sealed class TypeValue : AliceValue
{
    public TypeValue(AliceType type) => Type = type;
    public AliceType Type { get; }
    public override ValueKind Kind => ValueKind.Type;
    public override string AsString() => Type.Name;
    public override bool ValueEquals(AliceValue other) => other is TypeValue t && t.Type.Equals(Type);
    public override int ValueHashCode() => Type.GetHashCode();
}

/// <summary>
/// 呼び出し可能なもの (ユーザー定義関数・組み込み関数・バインドされたメソッド)
/// </summary>
public interface ICallable
{
    string Name { get; }
    AliceValue Invoke(Interpreter interpreter, CallArguments args);
}

/// <summary>
/// デリゲート。複数の関数をまとめて保持できます (マルチキャスト)。
/// </summary>
public sealed class DelegateValue : AliceValue
{
    public DelegateValue(ICallable function) => Functions = new[] { function };
    public DelegateValue(IReadOnlyList<ICallable> functions) => Functions = functions;

    public IReadOnlyList<ICallable> Functions { get; }
    public override ValueKind Kind => ValueKind.Delegate;
    public string Name => Functions.Count == 0 ? string.Empty : Functions[0].Name;

    public AliceValue Invoke(Interpreter interpreter, CallArguments args)
    {
        var functions = Functions;
        if (functions.Count == 1)
        {
            return functions[0].Invoke(interpreter, args);
        }
        AliceValue result = AliceValue.Void;
        for (int i = 0; i < functions.Count; i++)
        {
            result = functions[i].Invoke(interpreter, args);
        }
        return result;
    }

    public override string AsString() => string.IsNullOrEmpty(Name) ? "delegate" : $"delegate {Name}";

    public override bool ValueEquals(AliceValue other)
        => other is DelegateValue d && d.Functions.Count == Functions.Count && d.Functions.Zip(Functions).All(p => SameCallable(p.First, p.Second));

    internal static bool SameCallable(ICallable a, ICallable b)
        => ReferenceEquals(a, b) || (a is BoundMethod ba && b is BoundMethod bb && ReferenceEquals(ba.Method, bb.Method) && ReferenceEquals(ba.Receiver, bb.Receiver));

    public override int ValueHashCode() => Functions.Count == 0 ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Functions[0]);
}

/// <summary>
/// オブジェクト (クラスのインスタンスや組み込みオブジェクト) の基底クラス
/// </summary>
public abstract class ObjectValue : AliceValue
{
    public override ValueKind Kind => ValueKind.Object;

    /// <summary>このオブジェクトの型名</summary>
    public abstract string TypeName { get; }

    /// <summary>プロパティ・フィールドを取得します</summary>
    public abstract bool TryGetMember(Interpreter interpreter, string name, out AliceValue value);

    /// <summary>プロパティ・フィールドに代入します</summary>
    public virtual bool TrySetMember(Interpreter interpreter, string name, AliceValue value) => false;

    /// <summary>メソッドを呼び出します。メソッドが存在しない場合は false を返します。</summary>
    public virtual bool TryInvokeMethod(Interpreter interpreter, string name, CallArguments args, out AliceValue result)
    {
        if (TryGetMember(interpreter, name, out var member) && member is DelegateValue d)
        {
            result = d.Invoke(interpreter, args);
            return true;
        }
        result = AliceValue.Null;
        return false;
    }

    public virtual IEnumerable<string> MemberNames => Enumerable.Empty<string>();

    public override string AsString() => TypeName;
}
