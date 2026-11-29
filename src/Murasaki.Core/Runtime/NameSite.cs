namespace Murasaki.Runtime;

/// <summary>
/// コンパイル済みコードの中で、名前を動的に解決する場所ごとに作られるキャッシュ
/// </summary>
/// <remarks>
/// 名前の解決結果は、解決の起点となったスコープと <see cref="Scope.Epoch"/> が変わらない限り再利用されます。
/// </remarks>
public sealed class NameSite
{
    public NameSite(string name) => Name = name;

    public string Name { get; }

    private sealed record Entry(Scope Scope, int Epoch, Variable Variable);

    private sealed record DeclaredEntry(Scope Scope, int Epoch);

    private Entry? m_entry;
    private DeclaredEntry? m_undeclared;

    /// <summary>スコープチェーンと Alice 名前空間から名前を検索します。見つからない場合は null を返します。</summary>
    public Variable? Resolve(Interpreter interpreter, Scope scope)
    {
        int epoch = Scope.Epoch;
        var entry = m_entry;
        if (entry is not null && ReferenceEquals(entry.Scope, scope) && entry.Epoch == epoch)
        {
            return entry.Variable;
        }
        if (!scope.TryLookup(Name, out var v) && !interpreter.TryLookupGlobal(Name, out v))
        {
            return null;
        }
        if (!scope.NoCache)
        {
            m_entry = new Entry(scope, epoch, v);
        }
        return v;
    }

    /// <summary>ユーザーが宣言した変数として、スコープチェーンに定義されているかどうか</summary>
    public bool IsDeclaredInChain(Scope scope)
    {
        int epoch = Scope.Epoch;
        var entry = m_undeclared;
        if (entry is not null && ReferenceEquals(entry.Scope, scope) && entry.Epoch == epoch)
        {
            return false;
        }
        if (scope.IsDeclaredInChain(Name))
        {
            return true;
        }
        if (!scope.NoCache)
        {
            m_undeclared = new DeclaredEntry(scope, epoch);
        }
        return false;
    }

    public override string ToString() => Name;
}

/// <summary>
/// 名前付き引数・ref 引数・展開を含む関数呼び出しの引数を組み立てます
/// </summary>
public sealed class ArgumentBuilder
{
    private readonly List<AliceValue> m_values = new();
    private List<KeyValuePair<string, AliceValue>>? m_named;
    private Dictionary<int, Variable>? m_refs;

    public ArgumentBuilder Add(AliceValue value)
    {
        if (m_named is not null)
        {
            throw new AliceException("名前付き引数の後に位置引数を指定することはできません", ErrorCode.INVALID_ARGUMENT_FUNCTION);
        }
        m_values.Add(value);
        return this;
    }

    public ArgumentBuilder Spread(AliceValue value)
    {
        if (value is ArrayValue a) m_values.AddRange(a.Items);
        else m_values.Add(value);
        return this;
    }

    public ArgumentBuilder Named(string name, AliceValue value)
    {
        m_named ??= new List<KeyValuePair<string, AliceValue>>();
        m_named.Add(new KeyValuePair<string, AliceValue>(name, value));
        return this;
    }

    public ArgumentBuilder Ref(Variable slot)
    {
        m_refs ??= new Dictionary<int, Variable>();
        m_refs[m_values.Count] = slot;
        m_values.Add(slot.Value);
        return this;
    }

    public CallArguments Build(Scope caller, string file, int position, AliceValue? thisValue = null)
        => new(m_values, thisValue)
        {
            Named = (IReadOnlyList<KeyValuePair<string, AliceValue>>?)m_named ?? Array.Empty<KeyValuePair<string, AliceValue>>(),
            Refs = m_refs,
            CallSite = RuntimeOps.DecodeSpan(file, position),
            CallerScope = caller,
        };
}
