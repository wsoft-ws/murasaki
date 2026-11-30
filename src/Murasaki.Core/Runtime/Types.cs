namespace Murasaki.Runtime;

/// <summary>
/// AliceScript の型
/// </summary>
public sealed class AliceType : IEquatable<AliceType>
{
    private AliceType(string name, ValueKind? kind, ClassDefinition? cls, bool nullable, string? nativeName = null)
    {
        Name = name;
        Kind = kind;
        Class = cls;
        Nullable = nullable;
        NativeName = nativeName;
        IsAny = kind is null && cls is null && nativeName is null;
        m_primitiveKind = cls is null && nativeName is null ? kind : null;
    }

    /// <summary>組み込み型 (number, string など) の場合、その種類。値の種類の比較だけで型の検査ができます。</summary>
    private readonly ValueKind? m_primitiveKind;

    /// <summary>型の名前</summary>
    public string Name { get; }

    /// <summary>組み込み型の種類 (variable 型・クラス型の場合は null)</summary>
    public ValueKind? Kind { get; }

    /// <summary>ユーザー定義クラスの場合はそのクラス</summary>
    public ClassDefinition? Class { get; }

    /// <summary>null を許容するかどうか</summary>
    public bool Nullable { get; }

    /// <summary>あらゆる値をとる variable 型かどうか</summary>
    public bool IsAny { get; }

    /// <summary>組み込みオブジェクト (Exception など) の型名</summary>
    public string? NativeName { get; }

    public static readonly AliceType Any = new("variable", null, null, true);
    public static readonly AliceType Number = new("number", ValueKind.Number, null, false);
    public static readonly AliceType String = new("string", ValueKind.String, null, false);
    public static readonly AliceType Boolean = new("bool", ValueKind.Boolean, null, false);
    public static readonly AliceType Array = new("array", ValueKind.Array, null, false);
    public static readonly AliceType Bytes = new("bytes", ValueKind.Bytes, null, false);
    public static readonly AliceType Delegate = new("delegate", ValueKind.Delegate, null, false);
    public static readonly AliceType Object = new("object", ValueKind.Object, null, false);
    public static readonly AliceType Enum = new("enum", ValueKind.Enum, null, false);
    public static readonly AliceType Void = new("void", ValueKind.Void, null, true);
    public static readonly AliceType TypeType = new("type", ValueKind.Type, null, false);

    public static AliceType ForClass(ClassDefinition cls) => new(cls.Name, ValueKind.Object, cls, false);

    public static AliceType ForNative(string name, ICallable? constructor = null)
        => new(name, ValueKind.Object, null, false, name) { Constructor = constructor };

    /// <summary>組み込みオブジェクトの場合、new 演算子で呼び出されるコンストラクタ</summary>
    public ICallable? Constructor { get; private init; }

    public static AliceType FromKind(ValueKind kind) => kind switch
    {
        ValueKind.Number => Number,
        ValueKind.String => String,
        ValueKind.Boolean => Boolean,
        ValueKind.Array => Array,
        ValueKind.Bytes => Bytes,
        ValueKind.Delegate => Delegate,
        ValueKind.Object => Object,
        ValueKind.Enum => Enum,
        ValueKind.Type => TypeType,
        ValueKind.Void => Void,
        _ => Any,
    };

    /// <summary>値の実際の型を取得します</summary>
    public static AliceType Of(AliceValue value) => value switch
    {
        ClassInstance ci => ForClass(ci.Class),
        NativeObject no => ForNative(no.TypeName),
        _ => value.IsNull ? Any : FromKind(value.Kind),
    };

    public AliceType WithNullable(bool nullable)
        => nullable == Nullable ? this : new AliceType(Name, Kind, Class, nullable, NativeName) { Constructor = Constructor };

    /// <summary>値がこの型に適合するかどうかを判定します</summary>
    public bool Matches(AliceValue value)
    {
        var kind = value.Kind;
        if (m_primitiveKind == kind && kind is not (ValueKind.Null or ValueKind.Void))
        {
            // 頻出する、組み込み型の値の高速パス
            return true;
        }
        if (kind is ValueKind.Null or ValueKind.Void)
        {
            return Nullable || IsAny || Kind == ValueKind.Void;
        }
        if (IsAny)
        {
            return true;
        }
        if (Class is not null)
        {
            return value is ClassInstance ci && ci.Class.IsSubclassOf(Class);
        }
        if (NativeName is not null)
        {
            return value is NativeObject no && string.Equals(no.TypeName, NativeName, StringComparison.OrdinalIgnoreCase);
        }
        return Kind == kind;
    }

    public bool Equals(AliceType? other)
        => other is not null && Kind == other.Kind && ReferenceEquals(Class, other.Class)
           && string.Equals(NativeName, other.NativeName, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is AliceType t && Equals(t);

    public override int GetHashCode() => HashCode.Combine(Kind, Class, NativeName?.ToLowerInvariant());

    public override string ToString() => Nullable && !IsAny && Kind != ValueKind.Void ? Name + "?" : Name;
}

/// <summary>
/// 変数の格納場所。型の制約・null 許容・読み取り専用の状態を保持します。
/// </summary>
public sealed class Variable
{
    public Variable(AliceValue value) => m_value = value;

    public Variable(AliceValue value, AliceType? declaredType, bool @readonly = false)
    {
        m_value = value;
        DeclaredType = declaredType;
        Readonly = @readonly;
    }

    private AliceValue m_value;

    public AliceValue Value => m_value;

    /// <summary>宣言された型 (null の場合は任意の型)</summary>
    public AliceType? DeclaredType { get; set; }

    public bool Readonly { get; set; }

    /// <summary>この変数が関数定義によって作られたものかどうか</summary>
    public bool IsFunction { get; init; }

    /// <summary>関数定義の場合、virtual 修飾子がついているかどうか</summary>
    public bool IsVirtual { get; init; }

    /// <summary>型・読み取り専用の検査を行って代入します</summary>
    public void Assign(AliceValue value)
    {
        if (Readonly)
        {
            throw new AliceException("定数またはreadonly属性を持つ変数には代入できません", ErrorCode.CANT_ASSIGN_TO_READ_ONLY);
        }
        AssignUnchecked(Check(value));
    }

    internal void AssignUnchecked(AliceValue value)
    {
        if (value.Kind == ValueKind.Void)
        {
            value = AliceValue.Null;
        }
        m_value = value;
    }

    public AliceValue Check(AliceValue value)
    {
        var type = DeclaredType;
        if (type is null || type.IsAny)
        {
            return value;
        }
        if (value.IsNull)
        {
            if (!type.Nullable)
            {
                throw new AliceException("この変数はnullをとりえません", ErrorCode.VARIABLE_IS_NULL);
            }
            return value;
        }
        if (!type.Matches(value))
        {
            throw new AliceException($"`{type}`型の変数には`{AliceType.Of(value)}`型の値を代入できません", ErrorCode.TYPE_MISMATCH);
        }
        return value;
    }
}
