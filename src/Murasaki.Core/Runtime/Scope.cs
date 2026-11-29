using Murasaki.Ast;

namespace Murasaki.Runtime;

/// <summary>
/// 前処理指令 (#unneed_var など) によって指定されるスクリプトの設定
/// </summary>
public sealed class ScriptSettings
{
    /// <summary>var などの宣言なしで変数を定義できるようにします (#unneed_var)</summary>
    public bool UnneedVarKeyword { get; set; }
    /// <summary>var で宣言した変数の型を初期値から推論します (#type_inference)</summary>
    public bool TypeInference { get; set; } = true;
    /// <summary>switch 文で次の case に処理を続けます (#fall_through)</summary>
    public bool FallThrough { get; set; }
    /// <summary>case ブロックが break や return で終わっているか確認します (#check_break_when_case)</summary>
    public bool CheckBreakWhenEndCaseBlock { get; set; } = true;
    /// <summary>using 文を許可します (#enable_using)</summary>
    public bool EnableUsing { get; set; } = true;
    /// <summary>import 関数を許可します (#enable_import)</summary>
    public bool EnableImport { get; set; } = true;
    /// <summary>include 関数を許可します (#enable_include)</summary>
    public bool EnableInclude { get; set; } = true;
    /// <summary>型を指定しない変数で null を許容します (#nullable)</summary>
    public bool Nullable { get; set; }

    public ScriptSettings Clone() => (ScriptSettings)MemberwiseClone();

    /// <summary>設定をビットフラグに変換します (コンパイル済みコードへの埋め込み用)</summary>
    public int ToFlags()
        => (UnneedVarKeyword ? 1 : 0) | (TypeInference ? 2 : 0) | (FallThrough ? 4 : 0) | (CheckBreakWhenEndCaseBlock ? 8 : 0)
         | (EnableUsing ? 16 : 0) | (EnableImport ? 32 : 0) | (EnableInclude ? 64 : 0) | (Nullable ? 128 : 0);

    /// <summary>ビットフラグから設定を復元します</summary>
    public static ScriptSettings FromFlags(int flags) => new()
    {
        UnneedVarKeyword = (flags & 1) != 0,
        TypeInference = (flags & 2) != 0,
        FallThrough = (flags & 4) != 0,
        CheckBreakWhenEndCaseBlock = (flags & 8) != 0,
        EnableUsing = (flags & 16) != 0,
        EnableImport = (flags & 32) != 0,
        EnableInclude = (flags & 64) != 0,
        Nullable = (flags & 128) != 0,
    };
}

/// <summary>
/// 名前空間 (Alice.IO など)
/// </summary>
public sealed class AliceNamespace
{
    public AliceNamespace(string name) => Name = name;

    public string Name { get; }

    private readonly Dictionary<string, Variable> m_members = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>メンバーの一覧 (変更するには <see cref="Set"/> を使用します)</summary>
    public IReadOnlyDictionary<string, Variable> Members => m_members;

    public void Set(string name, Variable variable)
    {
        m_members[name] = variable;
        Scope.BumpEpoch();
    }

    public void Define(string name, AliceValue value, bool @readonly = true)
        => Set(name, new Variable(value) { Readonly = @readonly });

    public void DefineFunction(ICallable function)
        => Set(function.Name, new Variable(new DelegateValue(function)) { Readonly = true, IsFunction = true });

    public override string ToString() => Name;
}

/// <summary>
/// 変数のスコープ
/// </summary>
public sealed class Scope
{
    public Scope(Scope? parent, ScriptSettings? settings = null)
    {
        Parent = parent;
        Settings = settings ?? parent?.Settings ?? new ScriptSettings();
        File = parent?.File ?? string.Empty;
        Namespace = parent?.Namespace;
        Instance = parent?.Instance;
        Class = parent?.Class;
        NoCache = parent?.NoCache ?? false;
    }

    private static int s_epoch;

    /// <summary>
    /// 名前の定義状況が変化するたびに増加する値。コンパイル済みコードの名前解決キャッシュの検証に使用します。
    /// </summary>
    public static int Epoch => Volatile.Read(ref s_epoch);

    internal static void BumpEpoch() => Interlocked.Increment(ref s_epoch);

    /// <summary>このスコープ (と子孫) での名前解決の結果をキャッシュしてはならないかどうか</summary>
    public bool NoCache { get; init; }

    public Scope? Parent { get; }

    public ScriptSettings Settings { get; set; }

    /// <summary>このスコープのファイル名</summary>
    public string File { get; set; }

    /// <summary>このスコープで宣言されたものが所属する名前空間</summary>
    public AliceNamespace? Namespace { get; set; }

    /// <summary>メソッドを実行中の場合、そのインスタンス</summary>
    public ClassInstance? Instance { get; set; }

    /// <summary>メソッドを定義したクラス</summary>
    public ClassDefinition? Class { get; set; }

    /// <summary>このスコープより外側のスコープよりも、インスタンスのメンバーを優先して検索するかどうか</summary>
    public bool IsInstanceBoundary { get; set; }

    private AliceNamespace? m_namespaceTarget;

    /// <summary>このスコープで宣言されたものを格納する名前空間 (namespace ブロックの中の場合)</summary>
    public AliceNamespace? NamespaceTarget
    {
        get => m_namespaceTarget;
        set
        {
            m_namespaceTarget = value;
            BumpEpoch();
        }
    }

    private Dictionary<string, Variable>? m_variables;
    private List<AliceNamespace>? m_usings;

    public IReadOnlyDictionary<string, Variable> Variables
        => m_variables ?? (IReadOnlyDictionary<string, Variable>)EmptyVariables;

    private static readonly Dictionary<string, Variable> EmptyVariables = new();

    public IEnumerable<AliceNamespace> Usings => m_usings ?? Enumerable.Empty<AliceNamespace>();

    public void AddUsing(AliceNamespace ns)
    {
        m_usings ??= new List<AliceNamespace>();
        if (!m_usings.Contains(ns)) m_usings.Add(ns);
        BumpEpoch();
    }

    public bool TryGetLocal(string name, out Variable variable)
    {
        if (m_variables is not null && m_variables.TryGetValue(name, out variable!))
        {
            return true;
        }
        variable = null!;
        return false;
    }

    public void Declare(string name, Variable variable)
    {
        m_variables ??= new Dictionary<string, Variable>(StringComparer.OrdinalIgnoreCase);
        m_variables[name] = variable;
        BumpEpoch();
    }

    public bool Remove(string name)
    {
        BumpEpoch();
        return m_variables?.Remove(name) ?? false;
    }

    /// <summary>
    /// スコープチェーンをたどって変数を検索します (using した名前空間・インスタンスのメンバーを含む)
    /// </summary>
    public bool TryLookup(string name, out Variable variable)
    {
        for (var s = this; s is not null; s = s.Parent)
        {
            if (s.m_variables is not null && s.m_variables.TryGetValue(name, out variable!))
            {
                return true;
            }
            if (s.IsInstanceBoundary && s.Instance is not null && s.Instance.TryGetField(name, out variable!))
            {
                return true;
            }
            if (s.m_usings is not null)
            {
                foreach (var ns in s.m_usings)
                {
                    if (ns.Members.TryGetValue(name, out variable!))
                    {
                        return true;
                    }
                }
            }
            if (s.NamespaceTarget is not null && s.NamespaceTarget.Members.TryGetValue(name, out variable!))
            {
                return true;
            }
        }
        variable = null!;
        return false;
    }

    /// <summary>
    /// ユーザーが宣言した変数のみを対象に検索します (宣言の重複チェック用)
    /// </summary>
    public bool IsDeclaredInChain(string name)
    {
        for (var s = this; s is not null; s = s.Parent)
        {
            if (s.m_variables is not null && s.m_variables.ContainsKey(name))
            {
                return true;
            }
            if (s.NamespaceTarget is not null && s.NamespaceTarget.Members.ContainsKey(name))
            {
                return true;
            }
        }
        return false;
    }

    public Scope Root
    {
        get
        {
            var s = this;
            while (s.Parent is not null) s = s.Parent;
            return s;
        }
    }
}

/// <summary>
/// 関数呼び出しの引数
/// </summary>
public sealed class CallArguments
{
    public static readonly CallArguments Empty = new(Array.Empty<AliceValue>());

    public CallArguments(IReadOnlyList<AliceValue> values, AliceValue? thisValue = null)
    {
        Values = values;
        This = thisValue;
    }

    /// <summary>位置引数</summary>
    public IReadOnlyList<AliceValue> Values { get; }

    /// <summary>名前付き引数 (名前 → 値)</summary>
    public IReadOnlyList<KeyValuePair<string, AliceValue>> Named { get; init; } = Array.Empty<KeyValuePair<string, AliceValue>>();

    /// <summary>ref 付きで渡された引数の格納場所 (位置 → 変数)</summary>
    public IReadOnlyDictionary<int, Variable>? Refs { get; init; }

    /// <summary>拡張メソッド・メソッドの呼び出し元の値</summary>
    public AliceValue? This { get; init; }

    /// <summary>呼び出し元の位置</summary>
    public SourceSpan CallSite { get; init; }

    /// <summary>呼び出し元のスコープ</summary>
    public Scope? CallerScope { get; init; }

    public int Count => Values.Count;

    public AliceValue this[int index] => Values[index];

    public AliceValue GetOrNull(int index) => index < Values.Count ? Values[index] : AliceValue.Null;

    public CallArguments WithThis(AliceValue? thisValue) => new(Values, thisValue)
    {
        Named = Named,
        Refs = Refs,
        CallSite = CallSite,
        CallerScope = CallerScope,
    };
}

/// <summary>
/// 特定のレシーバーにバインドされたメソッド
/// </summary>
public sealed class BoundMethod : ICallable
{
    public BoundMethod(ICallable method, AliceValue receiver)
    {
        Method = method;
        Receiver = receiver;
    }

    public ICallable Method { get; }
    public AliceValue Receiver { get; }
    public string Name => Method.Name;

    public AliceValue Invoke(Interpreter interpreter, CallArguments args)
        => Method.Invoke(interpreter, args.WithThis(Receiver));
}
