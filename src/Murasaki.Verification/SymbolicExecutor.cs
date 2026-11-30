using Microsoft.Z3;
using Murasaki.Ast;
using Murasaki.Runtime;

namespace Murasaki.Verification;

/// <summary>変数の格納場所の記号的な状態</summary>
internal sealed class Slot
{
    public Slot(string name) => Name = name;

    public string Name { get; }
    public Expr Value { get; set; } = null!;
    public BoolExpr Exact { get; set; } = null!;
    /// <summary>変数に値が代入済みかどうか (宣言より前に参照すると例外になります)</summary>
    public BoolExpr IsSet { get; set; } = null!;
    public TypeRule? Type { get; set; }
    /// <summary>他の関数などから書き換えられる可能性があり、値を追跡できない変数</summary>
    public bool Volatile { get; set; }
    public bool Readonly { get; set; }

    public Slot Clone() => (Slot)MemberwiseClone();
}

/// <summary>プログラムのある地点での記号的な状態</summary>
internal sealed class State
{
    /// <summary>この地点に到達する条件 (パス条件)</summary>
    public BoolExpr Pc { get; set; } = null!;
    public List<Dictionary<string, Slot>> Scopes { get; set; } = new();

    public State Clone() => new()
    {
        Pc = Pc,
        Scopes = Scopes.Select(d => d.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.OrdinalIgnoreCase)).ToList(),
    };

    public void Set(State other)
    {
        Pc = other.Pc;
        Scopes = other.Scopes;
    }

    public Slot? Lookup(string name)
    {
        for (int i = Scopes.Count - 1; i >= 0; i--)
        {
            if (Scopes[i].TryGetValue(name, out var slot)) return slot;
        }
        return null;
    }

    public static Dictionary<string, Slot> NewScope() => new(StringComparer.OrdinalIgnoreCase);
}

internal sealed record ReturnPoint(SymValue Value, State State);

internal sealed class LoopFrame
{
    public bool IsSwitch { get; init; }
    public List<State> Breaks { get; } = new();
    public List<State> Continues { get; } = new();
}

/// <summary>解析中の関数 (またはトップレベル) の情報</summary>
internal sealed class FnContext
{
    public FunctionInfo? Info { get; init; }
    public required string Name { get; init; }
    public ClassDeclaration? Class { get; init; }
    /// <summary>入れ子の関数などから書き換えられるため、値を追跡しない変数の名前</summary>
    public required HashSet<string> Volatile { get; init; }
    /// <summary>すべての変数を追跡しない (include などで任意のコードが実行されうる場合)</summary>
    public bool AllVolatile { get; init; }
    /// <summary><see cref="State.Scopes"/> のうち関数の本体のスコープの位置</summary>
    public int FunctionScope { get; init; }
    /// <summary>ブロックに入るときに、ブロック内で宣言される変数を予約するかどうか (トップレベル以外)</summary>
    public bool PredeclareBlocks { get; init; }
    public List<ReturnPoint> Returns { get; } = new();
    public List<LoopFrame> Breakables { get; } = new();
    public List<HashSet<string>> FinallyHavoc { get; } = new();
    /// <summary>事後条件を評価するときの戻り値</summary>
    public SymValue? ReturnValue { get; set; }
    /// <summary>反例に表示する入力 (引数の初期値)</summary>
    public List<(string Name, Expr Value)> Inputs { get; } = new();
    /// <summary>解析できない構文が含まれていたかどうか (証明を信用しません)</summary>
    public bool Unsound { get; set; }
}

internal enum ObligationKind { Requires, Ensures, ArgumentType, Assignment }

/// <summary>検証条件: パス条件 Pc のもとで Must が常に成り立つか、Refute を満たす反例があるか</summary>
internal sealed class Obligation
{
    public required ObligationKind Kind { get; init; }
    /// <summary>同じ検証項目をまとめるためのキー (複数の経路で同じ条件を検査する場合など)</summary>
    public required object Group { get; init; }
    public required SourceSpan Span { get; init; }
    public required string Message { get; init; }
    /// <summary>反例がある場合の問題の説明</summary>
    public required string Problem { get; init; }
    public required string Function { get; init; }
    public required BoolExpr Pc { get; init; }
    public required BoolExpr Must { get; init; }
    public required BoolExpr Refute { get; init; }
    public required IReadOnlyList<(string Name, Expr Value)> Display { get; init; }
    /// <summary>反例の探索で値を変えてみる入力</summary>
    public required IReadOnlyList<Expr> Inputs { get; init; }
    /// <summary>証明できた場合に実行時のチェックを省略できる契約</summary>
    public Expression? Contract { get; init; }
    public bool Unsound { get; set; }
    /// <summary>検証条件を含む関数 (トップレベルの場合は null)</summary>
    public FunctionInfo? Owner { get; set; }
}

/// <summary>スクリプト中で関数を呼び出している箇所</summary>
/// <param name="Caller">呼び出し元の関数 (トップレベルの場合は null)</param>
/// <param name="Pc">呼び出しに到達する条件 (呼び出し元の引数で表されます)</param>
/// <param name="Arguments">引数の名前ごとの値と、値が正確に分かる条件</param>
internal sealed record CallSite(FunctionInfo? Caller, BoolExpr Pc, IReadOnlyDictionary<string, (Expr Value, BoolExpr Exact)> Arguments, SourceSpan Span);

/// <summary>
/// 抽象構文木を記号実行し、検証条件 (<see cref="Obligation"/>) を集めます。
/// 解析は健全 (sound) であることを優先し、追跡できない値は「任意の値」として扱います。
/// ループはループ内で書き換えられる変数を任意の値にしてから1回だけ解析します。
/// </summary>
internal sealed class SymbolicExecutor
{
    public SymbolicExecutor(ValueEncoding encoding, ScriptSettings settings, IReadOnlyList<Statement> program, bool allowRedeclaration = false)
    {
        E = encoding;
        m_settings = settings;
        m_allowRedeclaration = allowRedeclaration;

        var all = AstQueries.Descendants(program).ToList();
        m_allFunctions = all.OfType<FunctionInfo>().ToList();

        // トップレベルで定義され、名前が一意で書き換えられない関数は、呼び出し先を静的に決められます。
        // 同じ名前が引数・変数・メソッドなどとしてどこかで使われている場合は、入れ子の関数から
        // 外側の変数を参照している可能性があるため、静的には決めません
        var boundElsewhere = AstQueries.BoundNames(program);
        foreach (var group in program.OfType<FunctionDeclaration>().GroupBy(f => f.Function.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() == 1 && !boundElsewhere.Contains(group.Key))
            {
                m_topFunctions[group.Key] = group.First().Function;
            }
        }

        foreach (var group in program.OfType<ClassDeclaration>().GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() == 1) m_topClasses[group.Key] = group.First();
        }

        // 関数の中で書き換えられる変数は、トップレベルでは値を追跡しません
        m_globalVolatile = AstQueries.AssignedNames(m_allFunctions);
        // include・import は任意のコードを実行して変数を書き換える可能性があります
        m_codeLoading = all.OfType<IdentifierExpression>().Any(id => s_codeLoadingNames.Contains(id.Name))
            || all.OfType<CommandStatement>().Any(c => s_codeLoadingNames.Contains(c.Name));
    }

    private static readonly HashSet<string> s_codeLoadingNames = new(StringComparer.OrdinalIgnoreCase) { "include", "import", "eval" };

    public ValueEncoding E { get; }
    private Context Ctx => E.Ctx;
    private readonly ScriptSettings m_settings;
    private readonly List<FunctionInfo> m_allFunctions;
    private readonly Dictionary<string, FunctionInfo> m_topFunctions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> m_globalVolatile;
    private readonly bool m_codeLoading;
    private readonly bool m_allowRedeclaration;
    private int m_suppress;
    /// <summary>契約を適用中の関数 (契約の中で自身を呼び出す場合の無限再帰を防ぎます)</summary>
    private readonly HashSet<FunctionInfo> m_applying = new(ReferenceEqualityComparer.Instance);

    public List<Obligation> Obligations { get; } = new();

    /// <summary>関数ごとの、スクリプト中の呼び出し箇所</summary>
    public Dictionary<FunctionInfo, List<CallSite>> CallSites { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>関数ごとの、解析で使用した引数の値 (反例の入力)</summary>
    public Dictionary<FunctionInfo, List<(string Name, Expr Value)>> FunctionInputs { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>解析中の関数 (検証条件の持ち主)</summary>
    private FunctionInfo? m_owner;

    /// <summary>トップレベルで定義され、名前が一意なクラス</summary>
    private readonly Dictionary<string, ClassDeclaration> m_topClasses = new(StringComparer.OrdinalIgnoreCase);

    // =================================================================
    // 解析の入口
    // =================================================================

    /// <summary>トップレベルの文を解析します</summary>
    public void AnalyzeMain(IReadOnlyList<Statement> statements)
    {
        var f = new FnContext
        {
            Name = "(トップレベル)",
            Volatile = m_globalVolatile,
            AllVolatile = m_codeLoading,
            FunctionScope = 0,
            PredeclareBlocks = false,
        };
        var s = new State { Pc = E.True, Scopes = { State.NewScope() } };
        m_owner = null;
        foreach (var st in statements) Exec(st, s, f);
    }

    /// <summary>関数を解析し、本文中の検証条件と事後条件の検証条件を集めます</summary>
    public void AnalyzeFunction(FunctionInfo info, ClassDeclaration? cls)
    {
        string name = string.IsNullOrEmpty(info.Name) ? "(ラムダ式)" : cls is null ? info.Name : $"{cls.Name}.{info.Name}";
        var f = new FnContext
        {
            Info = info,
            Name = name,
            Class = cls,
            Volatile = AstQueries.AssignedInNestedFunctions(info),
            FunctionScope = cls is null ? 0 : 1,
            PredeclareBlocks = true,
        };
        int firstObligation = Obligations.Count;
        m_owner = info;
        FunctionInputs[info] = f.Inputs;
        var s = new State { Pc = E.True };
        if (cls is not null) s.Scopes.Add(FieldScope(cls));
        var scope = State.NewScope();
        s.Scopes.Add(scope);

        foreach (var p in info.Parameters)
        {
            var value = p.IsParams ? E.Obj(ValueKind.Array) : E.Fresh(p.Name);
            var rule = p.IsParams ? null : E.RuleOf(p.Type);
            if (rule is not null) Assume(s, rule.May(value));
            scope[p.Name] = new Slot(p.Name)
            {
                Value = value,
                Exact = E.True,
                IsSet = E.True,
                Type = rule,
                Volatile = p.IsRef || f.Volatile.Contains(p.Name),
            };
            if (!p.IsParams) f.Inputs.Add((p.Name, value));
        }
        if (info.Body is not null) Predeclare(info.Body.Statements, scope, f);

        // 事前条件は実行時に必ずチェックされるので、成り立つものとして本文を解析します
        foreach (var r in info.Requires)
        {
            var v = Eval(r, s, f);
            Assume(s, E.Truthy(v.V));
        }

        if (info.ExpressionBody is not null)
        {
            var v = Eval(info.ExpressionBody, s, f);
            f.Returns.Add(new ReturnPoint(v, Snapshot(s, f)));
        }
        else if (info.Body is not null)
        {
            foreach (var st in info.Body.Statements) Exec(st, s, f);
            if (!s.Pc.IsFalse)
            {
                f.Returns.Add(new ReturnPoint(new SymValue(E.NullValue, E.True, E.True), Snapshot(s, f)));
            }
        }

        // 事後条件: すべての return 地点で成り立つかを検証します
        foreach (var ret in f.Returns)
        {
            var es = ret.State;
            es.Scopes = es.Scopes.Take(f.FunctionScope + 1).ToList();
            // 戻り値はこの地点で計算済みなので、ensures 中で参照しても例外になりません
            f.ReturnValue = ret.Value with { Ok = E.True };
            foreach (var ens in info.Ensures)
            {
                var pc0 = es.Pc;
                var v = Eval(ens, es, f);
                var t = E.Truthy(v.V);
                var exactTruth = E.TruthyExact(v.V);
                AddObligation(new Obligation
                {
                    Kind = ObligationKind.Ensures,
                    Group = ens,
                    Span = ens.Span,
                    Message = $"関数 `{name}` の事後条件 (ensures)",
                    Problem = "成り立たない場合があります",
                    Function = name,
                    Pc = pc0,
                    Must = E.And(v.Ok, exactTruth, t),
                    Refute = E.And(v.Exact, v.Ok, exactTruth, E.Not(t)),
                    Display = f.Inputs.Append(("return", ret.Value.V)).ToList(),
                    Inputs = f.Inputs.Select(i => i.Value).ToList(),
                    Contract = ens,
                });
                Assume(es, t);
            }
        }
        f.ReturnValue = null;

        if (f.Unsound)
        {
            for (int i = firstObligation; i < Obligations.Count; i++) Obligations[i].Unsound = true;
        }
        m_owner = null;
    }

    /// <summary>解析するすべての関数 (クラスのメソッドを含みます) とそのクラス</summary>
    public IEnumerable<(FunctionInfo Info, ClassDeclaration? Class)> AllFunctions(IReadOnlyList<Statement> program)
    {
        var methods = new Dictionary<FunctionInfo, ClassDeclaration>(ReferenceEqualityComparer.Instance);
        foreach (var cls in AstQueries.Descendants(program).OfType<ClassDeclaration>())
        {
            foreach (var m in cls.Methods) methods[m] = cls;
        }
        foreach (var fn in m_allFunctions)
        {
            yield return (fn, methods.GetValueOrDefault(fn));
        }
    }

    /// <summary>クラスのフィールドのスコープ。フィールドは他のメソッドからも書き換えられるため、値は追跡しません。</summary>
    private Dictionary<string, Slot> FieldScope(ClassDeclaration cls)
    {
        var scope = State.NewScope();
        foreach (var decl in cls.Fields)
        {
            foreach (var d in decl.Declarators)
            {
                var rule = decl.Kind == DeclarationKind.Typed || decl.Type is not null
                    ? E.RuleOf(decl.Type)
                    : m_settings.TypeInference ? E.InferredRuleOf(d.Initializer) : null;
                scope[d.Name] = new Slot(d.Name)
                {
                    Value = E.Fresh(d.Name),
                    Exact = E.False,
                    IsSet = E.True,
                    Type = rule,
                    Volatile = true,
                };
            }
        }
        foreach (var m in cls.Methods)
        {
            if (!string.IsNullOrEmpty(m.Name) && !scope.ContainsKey(m.Name))
            {
                scope[m.Name] = new Slot(m.Name) { Value = E.Obj(ValueKind.Delegate), Exact = E.False, IsSet = E.True, Volatile = true };
            }
        }
        return scope;
    }

    // =================================================================
    // 状態の操作
    // =================================================================

    private void Assume(State s, BoolExpr b) => s.Pc = E.And(s.Pc, b);

    private void AddObligation(Obligation ob)
    {
        if (m_suppress > 0 || ob.Pc.IsFalse) return;
        ob.Owner = m_owner;
        Obligations.Add(ob);
    }

    /// <summary>ブロック内で宣言される変数を、未代入の状態で予約します</summary>
    private void Predeclare(IEnumerable<Statement> statements, Dictionary<string, Slot> scope, FnContext f)
    {
        foreach (var st in statements)
        {
            switch (st)
            {
                case VariableDeclaration decl:
                    foreach (var d in decl.Declarators)
                    {
                        if (!scope.ContainsKey(d.Name))
                        {
                            scope[d.Name] = new Slot(d.Name) { Value = E.Fresh(d.Name), Exact = E.False, IsSet = E.False, Volatile = IsVolatile(d.Name, f) };
                        }
                    }
                    break;
                case FunctionDeclaration fd when !string.IsNullOrEmpty(fd.Function.Name):
                    scope[fd.Function.Name] = new Slot(fd.Function.Name) { Value = E.Obj(ValueKind.Delegate), Exact = E.False, IsSet = E.True, Volatile = true };
                    break;
            }
        }
    }

    private static bool IsVolatile(string name, FnContext f) => f.AllVolatile || f.Volatile.Contains(name);

    /// <summary>指定された変数を「任意の値」にします (ループの先頭など)</summary>
    private void Havoc(State s, IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            if (s.Lookup(name) is not { } slot) continue;
            slot.Value = E.Fresh(name);
            slot.Exact = E.False;
            if (slot.Type is { } rule) Assume(s, rule.May(slot.Value));
        }
    }

    /// <summary>return・break などで抜ける地点の状態 (finally で書き換えられる変数は任意の値にします)</summary>
    private State Snapshot(State s, FnContext f)
    {
        var snap = s.Clone();
        foreach (var names in f.FinallyHavoc) Havoc(snap, names);
        return snap;
    }

    /// <summary>複数の経路の状態を合流させます</summary>
    private State Merge(IReadOnlyList<State> states)
    {
        var live = states.Where(x => !x.Pc.IsFalse).ToList();
        if (live.Count == 0)
        {
            var dead = states[0];
            dead.Pc = E.False;
            return dead;
        }
        if (live.Count == 1) return live[0];

        // どの経路から来たかを表す選択子 (経路の条件が重なっていても健全になるようにします)
        var sel = (IntExpr)Ctx.MkFreshConst("path", Ctx.IntSort);
        var conds = Enumerable.Range(0, live.Count).Select(i => Ctx.MkEq(sel, Ctx.MkInt(i))).ToArray();
        var result = new State { Pc = E.Or(live.Select((x, i) => E.And(conds[i], x.Pc)).ToArray()) };
        int depth = live.Min(x => x.Scopes.Count);
        for (int j = 0; j < depth; j++)
        {
            var scope = State.NewScope();
            foreach (var (name, first) in live[0].Scopes[j])
            {
                var slots = live.Select(x => x.Scopes[j].GetValueOrDefault(name)).ToList();
                if (slots.Any(x => x is null)) continue;
                var merged = first.Clone();
                merged.Value = IteChain(conds, slots.Select(x => x!.Value).ToList());
                merged.Exact = (BoolExpr)IteChain(conds, slots.Select(x => (Expr)x!.Exact).ToList());
                merged.IsSet = (BoolExpr)IteChain(conds, slots.Select(x => (Expr)x!.IsSet).ToList());
                merged.Volatile = slots.Any(x => x!.Volatile);
                merged.Readonly = slots.Any(x => x!.Readonly);
                scope[name] = merged;
            }
            result.Scopes.Add(scope);
        }
        return result;
    }

    private Expr IteChain(BoolExpr[] conds, IReadOnlyList<Expr> values)
    {
        var v = values[^1];
        for (int i = values.Count - 2; i >= 0; i--) v = E.Ite(conds[i], values[i], v);
        return v;
    }

    // =================================================================
    // 文
    // =================================================================

    private void Exec(Statement statement, State s, FnContext f)
    {
        if (s.Pc.IsFalse) return;
        switch (statement)
        {
            case EmptyStatement:
            case UsingStatement:
            case ClassDeclaration:
            case EnumDeclaration:
                break;
            case FunctionDeclaration fd:
                // 本文は別に解析します。ローカル関数は値を追跡しません
                if (f.Info is not null && !string.IsNullOrEmpty(fd.Function.Name) && s.Scopes[^1].TryGetValue(fd.Function.Name, out var fslot))
                {
                    fslot.Volatile = true;
                }
                break;
            case BlockStatement block:
                ExecBlock(block.Statements, s, f);
                break;
            case NamespaceDeclaration ns:
                if (ns.Body is not null) ExecBlock(ns.Body.Statements, s, f);
                break;
            case ExpressionStatement es:
                Eval(es.Expression, s, f);
                break;
            case CommandStatement cmd:
                EvalCall(new IdentifierExpression { Name = cmd.Name, Span = cmd.Span }, cmd.Arguments, cmd, s, f);
                break;
            case VariableDeclaration decl:
                ExecDeclaration(decl, s, f);
                break;
            case IfStatement ifs:
                ExecIf(ifs, s, f);
                break;
            case WhileStatement ws:
                ExecWhile(ws, s, f);
                break;
            case DoWhileStatement dw:
                ExecDoWhile(dw, s, f);
                break;
            case ForStatement fs:
                ExecFor(fs, s, f);
                break;
            case ForeachStatement fe:
                ExecForeach(fe, s, f);
                break;
            case SwitchStatement sw:
                ExecSwitch(sw, s, f);
                break;
            case TryStatement ts:
                ExecTry(ts, s, f);
                break;
            case ReturnStatement rs:
                {
                    var v = rs.Value is null ? new SymValue(E.NullValue, E.True, E.True) : Eval(rs.Value, s, f);
                    f.Returns.Add(new ReturnPoint(v, Snapshot(s, f)));
                    s.Pc = E.False;
                    break;
                }
            case BreakStatement:
                if (f.Breakables.Count > 0) f.Breakables[^1].Breaks.Add(Snapshot(s, f));
                s.Pc = E.False;
                break;
            case ContinueStatement:
                if (f.Breakables.LastOrDefault(b => !b.IsSwitch) is { } loop) loop.Continues.Add(Snapshot(s, f));
                s.Pc = E.False;
                break;
            case ThrowStatement th:
                Eval(th.Value, s, f);
                if (th.ErrorCode is not null) Eval(th.ErrorCode, s, f);
                s.Pc = E.False;
                break;
            default:
                // 未対応の文: 以降の解析を信用しません
                f.Unsound = true;
                Havoc(s, AstQueries.AssignedNames(statement));
                break;
        }
    }

    private void ExecBlock(IReadOnlyList<Statement> statements, State s, FnContext f)
    {
        var scope = State.NewScope();
        if (f.PredeclareBlocks) Predeclare(statements, scope, f);
        s.Scopes.Add(scope);
        int depth = s.Scopes.Count;
        foreach (var st in statements) Exec(st, s, f);
        if (s.Scopes.Count >= depth) s.Scopes.RemoveRange(depth - 1, s.Scopes.Count - depth + 1);
    }

    private void ExecDeclaration(VariableDeclaration decl, State s, FnContext f)
    {
        foreach (var d in decl.Declarators)
        {
            var v = d.Initializer is null ? new SymValue(E.NullValue, E.True, E.True) : Eval(d.Initializer, s, f);
            TypeRule? rule;
            if (decl.Type is not null)
            {
                rule = E.RuleOf(decl.Type);
                if (rule is not null) CheckType(rule, v, d.Name, d, s, f, $"{rule.Describe(d.Name)} の初期値");
            }
            else
            {
                rule = m_settings.TypeInference ? E.InferredRule(v.V) : null;
            }
            var scope = s.Scopes[^1];
            if (!scope.TryGetValue(d.Name, out var slot))
            {
                slot = new Slot(d.Name) { Volatile = IsVolatile(d.Name, f) };
                scope[d.Name] = slot;
            }
            slot.Value = v.V;
            slot.Exact = v.Exact;
            slot.IsSet = E.True;
            slot.Type = rule;
            slot.Readonly = decl.Kind == DeclarationKind.Const || decl.Modifiers.HasFlag(Modifiers.Readonly) || decl.Modifiers.HasFlag(Modifiers.Const);
        }
    }

    /// <summary>型の制約を検証条件として追加し、以降は成り立つものとします (実行時に型チェックされるため)</summary>
    private void CheckType(TypeRule rule, SymValue v, string name, Node at, State s, FnContext f, string message)
    {
        if (rule.Must is { } must)
        {
            AddObligation(new Obligation
            {
                Kind = ObligationKind.Assignment,
                Group = at,
                Span = at.Span,
                Message = message,
                Problem = "型の異なる値になる場合があります (実行時に TYPE_MISMATCH などのエラーになります)",
                Function = f.Name,
                Pc = s.Pc,
                Must = must(v.V),
                Refute = E.And(v.Exact, E.Not(rule.May(v.V))),
                Display = f.Inputs.Append((name, v.V)).ToList(),
                Inputs = f.Inputs.Select(i => i.Value).ToList(),
            });
        }
        Assume(s, rule.May(v.V));
    }

    private void ExecIf(IfStatement ifs, State s, FnContext f)
    {
        var results = new List<State>();
        foreach (var br in ifs.Branches)
        {
            var c = Eval(br.Condition, s, f);
            var t = E.Truthy(c.V);
            var then = s.Clone();
            Assume(then, t);
            Exec(br.Body, then, f);
            results.Add(then);
            Assume(s, E.Not(t));
        }
        if (ifs.Else is not null) Exec(ifs.Else, s, f);
        results.Add(s.Clone());
        s.Set(Merge(results));
    }

    private void ExecWhile(WhileStatement ws, State s, FnContext f)
    {
        var frame = new LoopFrame();
        f.Breakables.Add(frame);
        Havoc(s, AstQueries.AssignedNames(new Node[] { ws.Condition, ws.Body }));
        var c = Eval(ws.Condition, s, f);
        var t = E.Truthy(c.V);
        var body = s.Clone();
        Assume(body, t);
        Exec(ws.Body, body, f);
        Assume(s, E.Not(t));
        f.Breakables.RemoveAt(f.Breakables.Count - 1);
        s.Set(Merge(Trimmed(frame.Breaks, s).Prepend(s).ToList()));
    }

    /// <summary>ループの中から抜けた地点の状態を、ループの外側のスコープの深さに揃えます</summary>
    private static IEnumerable<State> Trimmed(IEnumerable<State> states, State outer)
    {
        int depth = outer.Scopes.Count;
        return states.Select(x => Trim(x, depth)).ToList();
    }

    private void ExecDoWhile(DoWhileStatement dw, State s, FnContext f)
    {
        var frame = new LoopFrame();
        f.Breakables.Add(frame);
        Havoc(s, AstQueries.AssignedNames(new Node[] { dw.Condition, dw.Body }));
        int depth = s.Scopes.Count;
        Exec(dw.Body, s, f);
        Trim(s, depth);
        s.Set(Merge(frame.Continues.Select(x => Trim(x, depth)).Prepend(s).ToList()));
        var c = Eval(dw.Condition, s, f);
        Assume(s, E.Not(E.Truthy(c.V)));
        f.Breakables.RemoveAt(f.Breakables.Count - 1);
        s.Set(Merge(frame.Breaks.Select(x => Trim(x, depth)).Prepend(s).ToList()));
    }

    private void ExecFor(ForStatement fs, State s, FnContext f)
    {
        s.Scopes.Add(State.NewScope());
        if (fs.InitDeclaration is not null) Exec(fs.InitDeclaration, s, f);
        foreach (var e in fs.InitExpressions) Eval(e, s, f);

        var frame = new LoopFrame();
        f.Breakables.Add(frame);
        var loopParts = new List<Node> { fs.Body };
        if (fs.Condition is not null) loopParts.Add(fs.Condition);
        loopParts.AddRange(fs.Update);
        Havoc(s, AstQueries.AssignedNames(loopParts));
        BoolExpr t = E.True;
        if (fs.Condition is not null)
        {
            var c = Eval(fs.Condition, s, f);
            t = E.Truthy(c.V);
        }
        var body = s.Clone();
        Assume(body, t);
        Exec(fs.Body, body, f);
        var afterBody = Merge(Trimmed(frame.Continues, s).Prepend(Trim(body, s.Scopes.Count)).ToList());
        foreach (var u in fs.Update) Eval(u, afterBody, f);
        Assume(s, E.Not(t));
        f.Breakables.RemoveAt(f.Breakables.Count - 1);
        s.Set(Merge(Trimmed(frame.Breaks, s).Prepend(s).ToList()));
        s.Scopes.RemoveAt(s.Scopes.Count - 1);
    }

    private void ExecForeach(ForeachStatement fe, State s, FnContext f)
    {
        Eval(fe.Iterable, s, f);
        var frame = new LoopFrame();
        f.Breakables.Add(frame);
        Havoc(s, AstQueries.AssignedNames(fe.Body));
        var body = s.Clone();
        var scope = State.NewScope();
        var rule = E.RuleOf(fe.Type);
        var item = E.Fresh(fe.Variable);
        if (rule is not null) Assume(body, rule.May(item));
        scope[fe.Variable] = new Slot(fe.Variable)
        {
            Value = item,
            Exact = E.False,
            IsSet = E.True,
            Type = rule,
            Volatile = IsVolatile(fe.Variable, f),
            Readonly = fe.Kind == DeclarationKind.Const,
        };
        body.Scopes.Add(scope);
        Exec(fe.Body, body, f);
        f.Breakables.RemoveAt(f.Breakables.Count - 1);
        s.Set(Merge(frame.Breaks.Select(b => Trim(b, s.Scopes.Count)).Prepend(s).ToList()));
    }

    private static State Trim(State s, int depth)
    {
        if (s.Scopes.Count > depth) s.Scopes.RemoveRange(depth, s.Scopes.Count - depth);
        return s;
    }

    private void ExecSwitch(SwitchStatement sw, State s, FnContext f)
    {
        Eval(sw.Value, s, f);
        var frame = new LoopFrame { IsSwitch = true };
        f.Breakables.Add(frame);
        Havoc(s, AstQueries.AssignedNames(sw.Sections.SelectMany(sec => sec.Body)));
        foreach (var section in sw.Sections)
        {
            var st = s.Clone();
            foreach (var label in section.Labels)
            {
                if (label is not null) Eval(label, st, f);
            }
            ExecBlock(section.Body, st, f);
        }
        f.Breakables.RemoveAt(f.Breakables.Count - 1);
        // switch の後は、書き換えられる変数を任意の値にした状態から続けます
    }

    private void ExecTry(TryStatement ts, State s, FnContext f)
    {
        var modified = AstQueries.AssignedNames(ts);
        var pre = s.Clone();
        var finallyNames = ts.Finally is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : AstQueries.AssignedNames(ts.Finally);
        f.FinallyHavoc.Add(finallyNames);

        var body = s.Clone();
        Exec(ts.Body, body, f);

        // 例外はどこで発生するか分からないので、catch 以降は書き換えられる変数を任意の値にします
        Havoc(pre, modified);
        foreach (var c in ts.Catches)
        {
            var cs = pre.Clone();
            var scope = State.NewScope();
            if (c.Variable is not null)
            {
                scope[c.Variable] = new Slot(c.Variable) { Value = E.Obj(ValueKind.Object), Exact = E.False, IsSet = E.True, Volatile = IsVolatile(c.Variable, f) };
            }
            cs.Scopes.Add(scope);
            if (c.Filter is not null)
            {
                var v = Eval(c.Filter, cs, f);
                Assume(cs, E.Truthy(v.V));
            }
            Exec(c.Body, cs, f);
        }
        f.FinallyHavoc.RemoveAt(f.FinallyHavoc.Count - 1);
        if (ts.Finally is not null)
        {
            var fs = pre.Clone();
            Exec(ts.Finally, fs, f);
        }
        s.Set(pre);
    }

    // =================================================================
    // 式
    // =================================================================

    private SymValue Opaque(BoolExpr? ok = null) => new(E.Fresh("v"), ok ?? E.False, E.False);

    private SymValue Eval(Expression expression, State s, FnContext f)
    {
        switch (expression)
        {
            case LiteralExpression lit:
                return E.Literal(lit.Value) is { } lv ? new SymValue(lv, E.True, E.True) : Opaque(E.True);
            case InterpolatedStringExpression interp:
                {
                    BoolExpr ok = E.True;
                    foreach (var part in interp.Parts)
                    {
                        if (part is Expression pe)
                        {
                            var pv = Eval(pe, s, f);
                            ok = E.And(ok, pv.Ok, E.Not(E.IsObj(pv.V)));
                        }
                    }
                    return new SymValue(E.Str(E.FreshString()), ok, E.False);
                }
            case IdentifierExpression id:
                return Read(id.Name, s, f);
            case ThisExpression:
                return new SymValue(E.Obj(ValueKind.Object), E.True, E.False);
            case ReturnValueExpression:
                return f.ReturnValue ?? Opaque();
            case TypeExpression:
                return new SymValue(E.Obj(ValueKind.Type), E.True, E.False);
            case MemberExpression me:
                Eval(me.Target, s, f);
                return Opaque();
            case IndexExpression ix:
                Eval(ix.Target, s, f);
                Eval(ix.Index, s, f);
                return Opaque();
            case CallExpression call:
                return EvalCall(call.Callee, call.Arguments, call, s, f);
            case UnaryExpression u:
                return EvalUnary(u, s, f);
            case BinaryExpression b:
                return EvalBinary(b, s, f);
            case IsExpression ie:
                {
                    var v = Eval(ie.Value, s, f);
                    if (ie.Type is TypeExpression te && E.RuleOf(te.Type) is { Must: { } must })
                    {
                        var r = must(v.V);
                        return new SymValue(E.Bool(ie.Negated ? E.Not(r) : r), v.Ok, v.Exact);
                    }
                    Eval(ie.Type, s, f);
                    return new SymValue(E.Bool(E.FreshBool()), E.False, E.False);
                }
            case AsExpression ae:
                Eval(ae.Value, s, f);
                Eval(ae.Type, s, f);
                return Opaque();
            case ConditionalExpression ce:
                {
                    var c = Eval(ce.Condition, s, f);
                    var t = E.Truthy(c.V);
                    var (vt, vf) = Fork(s, t, st => Eval(ce.WhenTrue, st, f), sf => Eval(ce.WhenFalse, sf, f));
                    return new SymValue(
                        E.Ite(t, vt.V, vf.V),
                        E.And(c.Ok, E.Ite(t, vt.Ok, vf.Ok)),
                        E.And(c.Exact, E.TruthyExact(c.V), E.Ite(t, vt.Exact, vf.Exact)));
                }
            case AssignmentExpression asg:
                return EvalAssignment(asg, s, f);
            case ArrayExpression arr:
                {
                    BoolExpr ok = E.True;
                    foreach (var el in arr.Elements)
                    {
                        if (el.Key is not null) ok = E.And(ok, Eval(el.Key, s, f).Ok);
                        var ev = Eval(el.Value, s, f);
                        ok = E.And(ok, ev.Ok, el.Kind == ArrayElementKind.Spread ? E.False : E.True);
                    }
                    return new SymValue(E.Obj(ValueKind.Array), ok, E.False);
                }
            case NewExpression ne:
                {
                    var values = new List<SymValue>(ne.Arguments.Count);
                    foreach (var a in ne.Arguments) values.Add(Eval(a.Value, s, f));
                    var instance = E.Obj(ValueKind.Object);
                    if (ResolveConstructor(ne) is { } ctor && m_applying.Add(ctor))
                    {
                        try
                        {
                            ApplyContract(ctor, ne.Arguments, values, instance, ne, s, f);
                        }
                        finally
                        {
                            m_applying.Remove(ctor);
                        }
                    }
                    // コンストラクタはトップレベルの変数を書き換える可能性があります
                    if (f.Info is null) HavocGlobals(s, E.False);
                    return new SymValue(instance, E.False, E.False);
                }
                return new SymValue(E.Obj(ValueKind.Object), E.False, E.False);
            case FunctionExpression:
                return new SymValue(E.Obj(ValueKind.Delegate), E.True, E.False);
            case EnumExpression en:
                foreach (var m in en.Members)
                {
                    if (m.Value is not null) Eval(m.Value, s, f);
                }
                return new SymValue(E.Obj(ValueKind.Enum), E.False, E.False);
            default:
                f.Unsound = true;
                return Opaque();
        }
    }

    /// <summary>条件 t で分岐して評価し、状態を合流させます</summary>
    private (SymValue WhenTrue, SymValue WhenFalse) Fork(State s, BoolExpr t, Func<State, SymValue> whenTrue, Func<State, SymValue> whenFalse)
    {
        var st = s.Clone();
        Assume(st, t);
        var vt = whenTrue(st);
        var sf = s.Clone();
        Assume(sf, E.Not(t));
        var vf = whenFalse(sf);
        s.Set(Merge(new[] { st, sf }));
        return (vt, vf);
    }

    private SymValue Read(string name, State s, FnContext f)
    {
        var slot = s.Lookup(name);
        if (slot is null)
        {
            // 未知の変数 (グローバル変数・組み込み関数など)
            return new SymValue(E.Fresh(name), E.False, E.False);
        }
        if (slot.Volatile || IsVolatile(name, f))
        {
            var v = E.Fresh(name);
            if (slot.Type is { } rule) Assume(s, rule.May(v));
            return new SymValue(v, slot.IsSet, E.False);
        }
        return new SymValue(slot.Value, slot.IsSet, slot.Exact);
    }

    /// <summary>変数に代入します。型の制約がある場合は検証条件を追加します。</summary>
    private void Assign(string name, SymValue v, Node at, State s, FnContext f, bool check = true)
    {
        if (s.Lookup(name) is not { } slot) return;
        if (slot.Readonly)
        {
            if (check)
            {
                AddObligation(new Obligation
                {
                    Kind = ObligationKind.Assignment,
                    Group = at,
                    Span = at.Span,
                    Message = $"定数または readonly の変数 `{name}` への代入",
                    Problem = "実行時にエラーになります (CANT_ASSIGN_TO_READ_ONLY)",
                    Function = f.Name,
                    Pc = s.Pc,
                    Must = E.False,
                    Refute = E.True,
                    Display = f.Inputs.ToList(),
                    Inputs = f.Inputs.Select(i => i.Value).ToList(),
                });
            }
            // 実行時に例外になるので、この経路は先に進みません
            s.Pc = E.False;
            return;
        }
        if (slot.Type is { } rule)
        {
            if (check) CheckType(rule, v, name, at, s, f, $"{rule.Describe(name)} への代入");
            else Assume(s, rule.May(v.V));
        }
        slot.Value = v.V;
        slot.Exact = v.Exact;
        slot.IsSet = E.True;
    }

    private SymValue EvalAssignment(AssignmentExpression asg, State s, FnContext f)
    {
        if (asg.Target is IdentifierExpression id)
        {
            SymValue v;
            if (asg.Operator is { } op)
            {
                var cur = Read(id.Name, s, f);
                var rhs = Eval(asg.Value, s, f);
                v = Binary(op, cur, rhs, s);
            }
            else
            {
                v = Eval(asg.Value, s, f);
            }
            Assign(id.Name, v, asg, s, f);
            return v;
        }
        // メンバー・要素への代入 (オブジェクトの中身は追跡しません)
        switch (asg.Target)
        {
            case MemberExpression me:
                Eval(me.Target, s, f);
                break;
            case IndexExpression ix:
                Eval(ix.Target, s, f);
                Eval(ix.Index, s, f);
                break;
        }
        var value = Eval(asg.Value, s, f);
        return asg.Operator is null ? new SymValue(value.V, E.False, value.Exact) : Opaque();
    }

    private SymValue EvalUnary(UnaryExpression u, State s, FnContext f)
    {
        if (AstQueries.IsStep(u.Operator))
        {
            if (u.Operand is IdentifierExpression id)
            {
                var cur = Read(id.Name, s, f);
                Assume(s, E.IsNum(cur.V));
                var one = Ctx.MkFP(1.0, E.Fp);
                bool inc = u.Operator is UnaryOperator.PreIncrement or UnaryOperator.PostIncrement;
                var next = new SymValue(
                    E.Num(inc ? Ctx.MkFPAdd(E.Rm, E.N(cur.V), one) : Ctx.MkFPSub(E.Rm, E.N(cur.V), one)),
                    E.And(cur.Ok, E.IsNum(cur.V)),
                    cur.Exact);
                Assign(id.Name, next, u, s, f, check: false);
                return u.Operator is UnaryOperator.PreIncrement or UnaryOperator.PreDecrement ? next : cur with { Ok = next.Ok };
            }
            Eval(u.Operand, s, f);
            return Opaque();
        }

        var v = Eval(u.Operand, s, f);
        switch (u.Operator)
        {
            case UnaryOperator.Not:
                return new SymValue(E.Bool(E.Not(E.Truthy(v.V))), v.Ok, E.And(v.Exact, E.TruthyExact(v.V)));
            case UnaryOperator.Minus:
                Assume(s, E.IsNum(v.V));
                return new SymValue(E.Num(Ctx.MkFPNeg(E.N(v.V))), E.And(v.Ok, E.IsNum(v.V)), v.Exact);
            case UnaryOperator.Plus:
                Assume(s, E.IsNum(v.V));
                return new SymValue(v.V, E.And(v.Ok, E.IsNum(v.V)), v.Exact);
            default:
                Assume(s, E.IsNum(v.V));
                return new SymValue(E.Num(E.FreshNum()), E.False, E.False);
        }
    }

    private SymValue EvalBinary(BinaryExpression b, State s, FnContext f)
    {
        switch (b.Operator)
        {
            case BinaryOperator.LogicalAnd:
            case BinaryOperator.LogicalOr:
                {
                    bool and = b.Operator == BinaryOperator.LogicalAnd;
                    var l = Eval(b.Left, s, f);
                    var tl = E.Truthy(l.V);
                    // 右辺は && なら左辺が真のとき、|| なら左辺が偽のときだけ評価されます
                    var evaluateRight = and ? tl : E.Not(tl);
                    var (r, _) = Fork(s, evaluateRight, st => Eval(b.Right, st, f), _ => new SymValue(E.NullValue, E.True, E.True));
                    var tr = E.Truthy(r.V);
                    var value = and ? E.And(tl, tr) : E.Or(tl, tr);
                    return new SymValue(
                        E.Bool(value),
                        E.And(l.Ok, E.Implies(evaluateRight, r.Ok)),
                        E.And(l.Exact, E.TruthyExact(l.V), E.Implies(evaluateRight, E.And(r.Exact, E.TruthyExact(r.V)))));
                }
            case BinaryOperator.NullCoalescing:
                {
                    var l = Eval(b.Left, s, f);
                    var isNull = E.IsNull(l.V);
                    var (r, _) = Fork(s, isNull, st => Eval(b.Right, st, f), _ => new SymValue(E.NullValue, E.True, E.True));
                    return new SymValue(E.Ite(isNull, r.V, l.V), E.And(l.Ok, E.Implies(isNull, r.Ok)), E.And(l.Exact, E.Implies(isNull, r.Exact)));
                }
            default:
                {
                    var l = Eval(b.Left, s, f);
                    var r = Eval(b.Right, s, f);
                    return Binary(b.Operator, l, r, s);
                }
        }
    }

    /// <summary>
    /// 二項演算 (Operators.Binary・RuntimeOps.Binary と同じ意味)。
    /// 例外にならない条件を仮定に加え、値・確実に成功する条件・値が正確に分かる条件を返します。
    /// </summary>
    private SymValue Binary(BinaryOperator op, SymValue a, SymValue b, State s)
    {
        var A = a.V;
        var B = b.V;
        var bothNum = E.And(E.IsNum(A), E.IsNum(B));
        var bothStr = E.And(E.IsStr(A), E.IsStr(B));
        var noObj = E.And(E.Not(E.IsObj(A)), E.Not(E.IsObj(B)));
        Expr value;
        BoolExpr may, must, exact;

        switch (op)
        {
            case BinaryOperator.Equal:
            case BinaryOperator.NotEqual:
                {
                    var fpEq = Ctx.MkFPEq(E.N(A), E.N(B));
                    // == は IEEE 754 の比較、!= は double.Equals による比較です (NaN != NaN は false)
                    var numEq = op == BinaryOperator.Equal
                        ? fpEq
                        : E.Or(fpEq, E.And(Ctx.MkFPIsNaN(E.N(A)), Ctx.MkFPIsNaN(E.N(B))));
                    var eq = E.Or(
                        E.And(bothNum, numEq),
                        E.And(E.IsBool(A), E.IsBool(B), Ctx.MkEq(E.B(A), E.B(B))),
                        E.And(bothStr, Ctx.MkEq(E.S(A), E.S(B))),
                        E.And(E.IsNull(A), E.IsNull(B)));
                    var result = op == BinaryOperator.Equal ? eq : E.Not(eq);
                    // オブジェクトはユーザー定義の演算子 (Equals) が呼ばれる可能性があります
                    value = E.Bool(E.Ite(noObj, result, E.FreshBool()));
                    may = E.True;
                    must = noObj;
                    exact = noObj;
                    break;
                }
            case BinaryOperator.Add:
            case BinaryOperator.Subtract:
            case BinaryOperator.Multiply:
            case BinaryOperator.Divide:
                {
                    FPExpr x = E.N(A), y = E.N(B);
                    var num = E.Num(op switch
                    {
                        BinaryOperator.Add => Ctx.MkFPAdd(E.Rm, x, y),
                        BinaryOperator.Subtract => Ctx.MkFPSub(E.Rm, x, y),
                        BinaryOperator.Multiply => Ctx.MkFPMul(E.Rm, x, y),
                        _ => Ctx.MkFPDiv(E.Rm, x, y),
                    });
                    if (op == BinaryOperator.Add)
                    {
                        var anyStr = E.Or(E.IsStr(A), E.IsStr(B));
                        var str = E.Ite(bothStr, E.Str(Ctx.MkConcat(E.S(A), E.S(B))), E.Str(E.FreshString()));
                        value = E.Ite(bothNum, num, E.Ite(E.And(anyStr, E.Not(E.IsObj(A))), str, E.Fresh("v")));
                        may = E.Or(bothNum, anyStr, E.IsObj(A));
                        must = E.Or(bothNum, E.And(anyStr, noObj));
                        exact = E.Or(bothNum, bothStr);
                    }
                    else
                    {
                        value = E.Ite(bothNum, num, E.Fresh("v"));
                        may = E.Or(bothNum, E.IsObj(A));
                        must = bothNum;
                        exact = bothNum;
                    }
                    break;
                }
            case BinaryOperator.Modulo:
            case BinaryOperator.Power:
                value = E.Ite(bothNum, E.Num(E.FreshNum()), E.Fresh("v"));
                may = E.Or(bothNum, E.IsObj(A));
                must = bothNum;
                exact = E.False;
                break;
            case BinaryOperator.Less:
            case BinaryOperator.Greater:
            case BinaryOperator.LessEqual:
            case BinaryOperator.GreaterEqual:
                {
                    FPExpr x = E.N(A), y = E.N(B);
                    BoolExpr cmp = op switch
                    {
                        BinaryOperator.Less => Ctx.MkFPLt(x, y),
                        BinaryOperator.Greater => Ctx.MkFPGt(x, y),
                        BinaryOperator.LessEqual => Ctx.MkFPLEq(x, y),
                        _ => Ctx.MkFPGEq(x, y),
                    };
                    value = E.Bool(E.Ite(bothNum, cmp, E.FreshBool()));
                    may = E.Or(bothNum, bothStr, E.IsObj(A));
                    must = E.Or(bothNum, bothStr);
                    exact = bothNum;
                    break;
                }
            default:
                // シフト・ビット演算 (整数への変換で例外になる可能性があります)
                value = E.Fresh("v");
                may = E.Or(bothNum, E.And(E.IsBool(A), E.IsBool(B)), E.IsObj(A));
                must = op is BinaryOperator.BitAnd or BinaryOperator.BitOr or BinaryOperator.BitXor
                    ? E.And(E.IsBool(A), E.IsBool(B))
                    : E.False;
                exact = E.False;
                break;
        }
        Assume(s, may);
        return new SymValue(value, E.And(a.Ok, b.Ok, must), E.And(a.Exact, b.Exact, exact));
    }

    // =================================================================
    // 関数呼び出し
    // =================================================================

    private SymValue EvalCall(Expression callee, IReadOnlyList<Argument> arguments, Node site, State s, FnContext f)
    {
        FunctionInfo? target = null;
        if (callee is IdentifierExpression id)
        {
            if (s.Lookup(id.Name) is null && m_topFunctions.TryGetValue(id.Name, out var fn)) target = fn;
        }
        else
        {
            Eval(callee, s, f);
        }

        var values = new List<SymValue>(arguments.Count);
        foreach (var a in arguments) values.Add(Eval(a.Value, s, f));

        var result = E.Fresh("ret");
        if (target is not null && m_applying.Add(target))
        {
            try
            {
                ApplyContract(target, arguments, values, result, site, s, f);
            }
            finally
            {
                m_applying.Remove(target);
            }
        }

        // ref 引数で渡した変数は書き換えられる可能性があります
        Havoc(s, arguments.Where(a => a.Kind == ArgumentKind.Ref && a.Value is IdentifierExpression)
            .Select(a => ((IdentifierExpression)a.Value).Name));

        // トップレベルの変数は、呼び出した先 (別のファイルや REPL の以前の行で定義された関数を含みます) から
        // 書き換えられる可能性があります。print・write に文字列・数値などを渡す場合だけは書き換えられません
        if (f.Info is null)
        {
            BoolExpr keep = E.False;
            if (callee is IdentifierExpression pid && s_pureOutput.Contains(pid.Name) && s.Lookup(pid.Name) is null && target is null
                && arguments.All(a => a.Kind == ArgumentKind.Positional))
            {
                keep = E.And(values.Select(v => E.Not(E.IsObj(v.V))).ToArray());
            }
            HavocGlobals(s, keep);
        }
        return new SymValue(result, E.False, E.False);
    }

    /// <summary>new 式で呼び出されるコンストラクタを静的に決めます (決められない場合は null)</summary>
    private FunctionInfo? ResolveConstructor(NewExpression ne)
    {
        if (ne.TypeName.Count != 1 || !m_topClasses.TryGetValue(ne.TypeName[0], out var cls)) return null;
        if (ne.Arguments.Any(a => a.Kind != ArgumentKind.Positional)) return null;
        var ctors = cls.Methods.Where(m => string.Equals(m.Name, cls.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        // 実行時と同じく、引数の数を受け取れる最初のコンストラクタを選びます
        int n = ne.Arguments.Count;
        return ctors.FirstOrDefault(c =>
        {
            int required = c.Parameters.Count(p => p.Default is null && !p.IsParams);
            bool hasParams = c.Parameters.Any(p => p.IsParams);
            return n >= required && (hasParams || n <= c.Parameters.Count);
        });
    }

    private static readonly HashSet<string> s_pureOutput = new(StringComparer.OrdinalIgnoreCase) { "print", "write" };

    /// <summary>トップレベルのすべての変数を、条件 keep が成り立たない場合は任意の値にします</summary>
    private void HavocGlobals(State s, BoolExpr keep)
    {
        if (keep.IsTrue) return;
        foreach (var scope in s.Scopes)
        {
            foreach (var slot in scope.Values)
            {
                var fresh = E.Fresh(slot.Name);
                if (slot.Type is { } rule) Assume(s, rule.May(fresh));
                slot.Value = E.Ite(keep, slot.Value, fresh);
                slot.Exact = E.And(keep, slot.Exact);
            }
        }
    }

    /// <summary>
    /// 呼び出し先の契約を適用します: 引数の型と事前条件を検証条件として追加し、
    /// 呼び出し後は事後条件が成り立つものとします (事後条件は実行時にチェックされるか、静的に証明されるため)。
    /// </summary>
    private void ApplyContract(FunctionInfo target, IReadOnlyList<Argument> arguments, List<SymValue> values, Expr result, Node site, State s, FnContext f)
    {
        var ps = target.Parameters;
        if (ps.Any(p => p.IsRef || p.IsThis) || arguments.Any(a => a.Kind is ArgumentKind.Spread or ArgumentKind.Ref)) return;

        var bound = new SymValue?[ps.Count];
        var passed = new bool[ps.Count];
        int position = 0;
        for (int i = 0; i < arguments.Count; i++)
        {
            int index;
            if (arguments[i].Kind == ArgumentKind.Named)
            {
                index = -1;
                for (int j = 0; j < ps.Count; j++)
                {
                    if (string.Equals(ps[j].Name, arguments[i].Name, StringComparison.OrdinalIgnoreCase)) index = j;
                }
                if (index < 0) return;
            }
            else
            {
                index = position++;
                if (index >= ps.Count) return;
                if (ps[index].IsParams) break;
            }
            bound[index] = values[i];
            passed[index] = true;
        }

        string name = target.Name;
        var cs = new State { Pc = s.Pc };
        var scope = State.NewScope();
        cs.Scopes.Add(scope);
        var display = new List<(string, Expr)>(f.Inputs);
        for (int i = 0; i < ps.Count; i++)
        {
            var p = ps[i];
            SymValue v;
            if (p.IsParams) v = new SymValue(E.Obj(ValueKind.Array), E.True, E.False);
            else if (bound[i] is { } b) v = b;
            else if (p.Default is LiteralExpression { Value: var dv } && E.Literal(dv) is { } literal) v = new SymValue(literal, E.True, E.True);
            else if (p.Default is not null) v = new SymValue(E.Fresh(p.Name), E.True, E.False);
            else return; // 引数が足りない (実行時エラー)

            var rule = p.IsParams ? null : E.RuleOf(p.Type);
            if (rule is not null)
            {
                if (passed[i] && rule.Must is { } must)
                {
                    AddObligation(new Obligation
                    {
                        Kind = ObligationKind.ArgumentType,
                        Group = (site, p),
                        Span = site.Span,
                        Message = $"関数 `{name}` の引数 `{p.Name}` (`{rule.Display}` 型)",
                        Problem = "異なる型の値が渡される場合があります (実行時に WRONG_TYPE_VARIABLE エラーになります)",
                        Function = f.Name,
                        Pc = cs.Pc,
                        Must = must(v.V),
                        Refute = E.And(v.Exact, E.Not(rule.May(v.V))),
                        Display = f.Inputs.Append((p.Name, v.V)).ToList(),
                        Inputs = f.Inputs.Select(x => x.Value).ToList(),
                    });
                }
                Assume(cs, rule.May(v.V));
            }
            scope[p.Name] = new Slot(p.Name) { Value = v.V, Exact = v.Exact, IsSet = E.True, Type = rule };
            if (!p.IsParams) display.Add((p.Name, v.V));
        }
        if (m_suppress == 0)
        {
            // 呼び出し箇所を記録します (反例が実際の呼び出しから起きうるかの判定に使います)
            var args = scope.Values.ToDictionary(x => x.Name, x => (x.Value, x.Exact), StringComparer.OrdinalIgnoreCase);
            if (!CallSites.TryGetValue(target, out var sites)) CallSites[target] = sites = new List<CallSite>();
            sites.Add(new CallSite(m_owner, cs.Pc, args, site.Span));
        }
        if (target.Body is not null) Predeclare(target.Body.Statements, scope, f);

        var calleeCtx = new FnContext
        {
            Info = target,
            Name = name,
            Volatile = AstQueries.AssignedInNestedFunctions(target),
            FunctionScope = 0,
            PredeclareBlocks = true,
        };

        foreach (var req in target.Requires)
        {
            var pc0 = cs.Pc;
            m_suppress++;
            var v = Eval(req, cs, calleeCtx);
            m_suppress--;
            var t = E.Truthy(v.V);
            var exactTruth = E.TruthyExact(v.V);
            AddObligation(new Obligation
            {
                Kind = ObligationKind.Requires,
                Group = (site, req),
                Span = site.Span,
                Message = $"関数 `{name}` の事前条件 (requires)",
                Problem = "満たされない場合があります",
                Function = f.Name,
                Pc = pc0,
                Must = E.And(v.Ok, exactTruth, t),
                Refute = E.And(v.Exact, v.Ok, exactTruth, E.Not(t)),
                Display = display,
                Inputs = f.Inputs.Select(x => x.Value).ToList(),
            });
            Assume(cs, t);
        }
        s.Pc = cs.Pc;

        // 呼び出し先が引数を書き換えない場合だけ、事後条件を呼び出し元の値で解釈できます
        var paramNames = ps.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 再定義 (REPL) や override で後から置き換えられる可能性のある関数の事後条件は仮定しません
        bool replaceable = m_allowRedeclaration || target.Modifiers.HasFlag(Modifiers.Virtual);
        if (target.Ensures.Count > 0 && !replaceable && !AstQueries.AssignedNames(target).Overlaps(paramNames))
        {
            calleeCtx.ReturnValue = new SymValue(result, E.True, E.False);
            m_suppress++;
            foreach (var ens in target.Ensures)
            {
                var v = Eval(ens, cs, calleeCtx);
                Assume(cs, E.Truthy(v.V));
            }
            m_suppress--;
            s.Pc = cs.Pc;
        }
    }
}
