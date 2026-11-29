namespace Murasaki.Runtime;

/// <summary>
/// 名前空間への参照 (Alice.IO.file_exists のような修飾名の解決に使用)
/// </summary>
public sealed class NamespaceValue : ObjectValue
{
    public NamespaceValue(string fullName, AliceNamespace? ns)
    {
        FullName = fullName;
        Namespace = ns;
    }

    public string FullName { get; }
    public AliceNamespace? Namespace { get; }
    public override string TypeName => "namespace " + FullName;

    public override bool TryGetMember(Interpreter interpreter, string name, out AliceValue value)
    {
        if (Namespace is not null && Namespace.Members.TryGetValue(name, out var v))
        {
            value = v.Value;
            return true;
        }
        string child = FullName + "." + name;
        if (interpreter.HasNamespacePrefix(child))
        {
            interpreter.Namespaces.TryGetValue(child, out var ns);
            value = new NamespaceValue(child, ns);
            return true;
        }
        value = AliceValue.Null;
        return false;
    }

    public override bool TrySetMember(Interpreter interpreter, string name, AliceValue value)
    {
        if (Namespace is not null && Namespace.Members.TryGetValue(name, out var v))
        {
            v.Assign(value);
            return true;
        }
        return false;
    }

    public override string AsString() => FullName;
}
