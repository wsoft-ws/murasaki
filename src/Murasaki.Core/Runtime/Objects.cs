using Murasaki.Ast;

namespace Murasaki.Runtime;

/// <summary>
/// ユーザー定義クラス
/// </summary>
public sealed class ClassDefinition
{
    public ClassDefinition(string name, string fullName, IReadOnlyList<ClassDefinition> bases, Scope scope)
    {
        Name = name;
        FullName = fullName;
        Bases = bases;
        Scope = scope;
        foreach (var b in bases)
        {
            foreach (var (k, v) in b.Methods)
            {
                Methods[k] = v;
            }
        }
        Type = AliceType.ForClass(this);
    }

    public string Name { get; }
    public string FullName { get; }
    public IReadOnlyList<ClassDefinition> Bases { get; }

    /// <summary>クラスが定義されたスコープ</summary>
    public Scope Scope { get; }

    public AliceType Type { get; }

    /// <summary>フィールドを初期化する関数 (継承元のものは含みません)</summary>
    public UserFunction? FieldInitializer { get; set; }

    /// <summary>readonly・const のフィールドの名前 (継承元のものは含みません)</summary>
    public List<string> ReadonlyFields { get; } = new();

    /// <summary>メソッド (継承元のものを含みます)</summary>
    public Dictionary<string, UserFunction> Methods { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>コンストラクタ</summary>
    public List<UserFunction> Constructors { get; } = new();

    public bool IsSubclassOf(ClassDefinition other)
    {
        if (ReferenceEquals(this, other)) return true;
        foreach (var b in Bases)
        {
            if (b.IsSubclassOf(other)) return true;
        }
        return false;
    }

    private IReadOnlyList<ClassDefinition>? m_hierarchy;

    /// <summary>基底クラスから順に、このクラスまでの継承階層を返します</summary>
    public IReadOnlyList<ClassDefinition> Hierarchy()
    {
        if (m_hierarchy is not null) return m_hierarchy;
        var visited = new HashSet<ClassDefinition>();
        var result = new List<ClassDefinition>();
        void Visit(ClassDefinition c)
        {
            if (!visited.Add(c)) return;
            foreach (var b in c.Bases) Visit(b);
            result.Add(c);
        }
        Visit(this);
        return m_hierarchy = result;
    }

    public override string ToString() => FullName;
}

/// <summary>
/// ユーザー定義クラスのインスタンス
/// </summary>
public sealed class ClassInstance : ObjectValue
{
    public ClassInstance(ClassDefinition cls) => Class = cls;

    public ClassDefinition Class { get; }

    public Dictionary<string, Variable> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);

    public override string TypeName => Class.Name;

    public bool TryGetField(string name, out Variable variable)
    {
        if (Fields.TryGetValue(name, out variable!))
        {
            return true;
        }
        if (Class.Methods.TryGetValue(name, out var method))
        {
            variable = new Variable(new DelegateValue(new BoundMethod(method, this))) { Readonly = true, IsFunction = true };
            return true;
        }
        variable = null!;
        return false;
    }

    public override bool TryGetMember(Interpreter interpreter, string name, out AliceValue value)
    {
        if (TryGetField(name, out var variable))
        {
            value = variable.Value;
            return true;
        }
        value = AliceValue.Null;
        return false;
    }

    public override bool TrySetMember(Interpreter interpreter, string name, AliceValue value)
    {
        if (Fields.TryGetValue(name, out var variable))
        {
            variable.Assign(value);
            return true;
        }
        return false;
    }

    public override bool TryInvokeMethod(Interpreter interpreter, string name, CallArguments args, out AliceValue result)
    {
        if (Class.Methods.TryGetValue(name, out var method))
        {
            result = method.Invoke(interpreter, args.WithThis(this));
            return true;
        }
        if (Fields.TryGetValue(name, out var field) && field.Value is DelegateValue d)
        {
            result = d.Invoke(interpreter, args);
            return true;
        }
        result = AliceValue.Null;
        return false;
    }

    public override IEnumerable<string> MemberNames => Fields.Keys.Concat(Class.Methods.Keys);

    /// <summary>ToString メソッドが定義されていればそれを使用して文字列化します</summary>
    public string ToDisplayString(Interpreter interpreter)
    {
        if (Class.Methods.TryGetValue("ToString", out var toString))
        {
            return toString.Invoke(interpreter, CallArguments.Empty.WithThis(this)).AsString();
        }
        return Class.Name;
    }

    public override string AsString()
    {
        var interpreter = Interpreter.Current;
        return interpreter is not null ? ToDisplayString(interpreter) : Class.Name;
    }
}

/// <summary>
/// C# で実装された組み込みオブジェクト
/// </summary>
public class NativeObject : ObjectValue
{
    public NativeObject(string typeName) => m_typeName = typeName;

    private readonly string m_typeName;

    public override string TypeName => m_typeName;

    /// <summary>プロパティ (名前 → 値)</summary>
    public Dictionary<string, Variable> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>メソッド (名前 → 関数)</summary>
    public Dictionary<string, BuiltinFunction> Methods { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void SetProperty(string name, AliceValue value, bool @readonly = true)
        => Properties[name] = new Variable(value) { Readonly = @readonly };

    public void AddMethod(BuiltinFunction function) => Methods[function.Name] = function;

    public override bool TryGetMember(Interpreter interpreter, string name, out AliceValue value)
    {
        if (Properties.TryGetValue(name, out var v))
        {
            value = v.Value;
            return true;
        }
        if (Methods.TryGetValue(name, out var m))
        {
            value = m.IsProperty
                ? m.Invoke(interpreter, CallArguments.Empty.WithThis(this))
                : new DelegateValue(new BoundMethod(m, this));
            return true;
        }
        value = AliceValue.Null;
        return false;
    }

    public override bool TrySetMember(Interpreter interpreter, string name, AliceValue value)
    {
        if (Properties.TryGetValue(name, out var v))
        {
            v.Assign(value);
            return true;
        }
        return false;
    }

    public override bool TryInvokeMethod(Interpreter interpreter, string name, CallArguments args, out AliceValue result)
    {
        if (Methods.TryGetValue(name, out var m))
        {
            result = m.Invoke(interpreter, args.WithThis(this));
            return true;
        }
        return base.TryInvokeMethod(interpreter, name, args, out result);
    }

    public override IEnumerable<string> MemberNames => Properties.Keys.Concat(Methods.Keys);
}

/// <summary>
/// 例外オブジェクト (catch で受け取る値)
/// </summary>
public sealed class ExceptionObject : NativeObject
{
    public ExceptionObject(string message, int errorCode, string? stackTrace = null)
        : base("Exception")
    {
        Message = message;
        ErrorCode = errorCode;
        SetProperty("Message", new StringValue(message));
        SetProperty("ErrorCode", NumberValue.Of(errorCode));
        SetProperty("Error", new StringValue(ErrorName));
        SetProperty("HelpLink", new StringValue("https://a.wsoft.ws/alice/exceptions/0x" + errorCode.ToString("x3")));
        SetProperty("StackTrace", new StringValue(stackTrace ?? string.Empty));
    }

    public string Message { get; }
    public int ErrorCode { get; }

    public string ErrorName => Enum.IsDefined(typeof(Murasaki.Runtime.ErrorCode), ErrorCode) ? ((Murasaki.Runtime.ErrorCode)ErrorCode).ToString() : ErrorCode.ToString();

    public override string AsString()
        => $"{ErrorName}(0x{ErrorCode:x3})" + (string.IsNullOrWhiteSpace(Message) ? string.Empty : ": " + Message);
}
