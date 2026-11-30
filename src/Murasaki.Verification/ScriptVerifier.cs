using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Z3;
using Murasaki.Ast;
using Murasaki.Parsing;

namespace Murasaki.Verification;

/// <summary>検証項目の種類</summary>
public enum VerificationKind
{
    /// <summary>呼び出し元で関数の事前条件 (requires) が成り立つか</summary>
    Requires,
    /// <summary>関数の事後条件 (ensures) が成り立つか</summary>
    Ensures,
    /// <summary>型付きの引数に正しい型の値が渡されるか</summary>
    ArgumentType,
    /// <summary>型付きの変数・定数への代入が正しいか</summary>
    Assignment,
}

/// <summary>検証の結果</summary>
public enum VerificationStatus
{
    /// <summary>常に成り立つことが証明されました</summary>
    Proved,
    /// <summary>成り立たない反例が見つかりました</summary>
    Refuted,
    /// <summary>証明も反証もできませんでした (実行時のチェックに任せます)</summary>
    Unknown,
    /// <summary>
    /// 関数の引数によっては成り立ちませんが、スクリプト中の呼び出しからは反例に到達しません
    /// (型のない引数に想定外の型の値が渡された場合など)
    /// </summary>
    Conditional,
}

/// <summary>検証項目ごとの結果</summary>
public sealed class VerificationResult
{
    public required VerificationKind Kind { get; init; }
    public required VerificationStatus Status { get; init; }
    public required SourceSpan Span { get; init; }
    /// <summary>検証した条件の説明</summary>
    public required string Subject { get; init; }
    /// <summary>反例がある場合の問題の説明</summary>
    public string Problem { get; init; } = "成り立たない場合があります";
    /// <summary>条件を含む関数の名前</summary>
    public required string Function { get; init; }
    /// <summary>反例 (Status が Refuted の場合)。例: "a = 7, b = 100, return = 0.07"</summary>
    public string? Counterexample { get; init; }
    /// <summary>静的に証明されたため、実行時のチェックを省略した契約かどうか</summary>
    public bool CheckElided { get; init; }

    public override string ToString()
    {
        string head = Status switch
        {
            VerificationStatus.Proved => "常に成り立ちます",
            VerificationStatus.Refuted => Problem,
            VerificationStatus.Conditional => $"スクリプト中の呼び出しからは起きませんが、引数によっては{Problem}",
            _ => "証明も反証もできませんでした (実行時にチェックします)",
        };
        string text = $"{Span}: {Subject}: {head}";
        if (Counterexample is not null) text += $"\n    反例: {Counterexample}";
        return text;
    }
}

/// <summary>検証の設定</summary>
public sealed class VerificationOptions
{
    /// <summary>検証条件1つあたりの証明の制限時間 (ミリ秒)</summary>
    public uint TimeoutMilliseconds { get; init; } = 2000;

    /// <summary>証明が時間切れになった場合に、具体的な値を試して反例を探す時間 (ミリ秒)。0 で探しません。</summary>
    public int CounterexampleSearchMilliseconds { get; init; } = 2000;

    /// <summary>
    /// 関数の再定義が許可されているかどうか (<see cref="Interpreter.AllowRedeclaration"/>。REPL など)。
    /// true の場合、後から置き換えられる可能性があるため、呼び出し先の事後条件を仮定しません。
    /// </summary>
    public bool AllowRedeclaration { get; init; }

    /// <summary>証明された事後条件 (ensures) の実行時のチェックを省略するかどうか</summary>
    public bool ElideProvenContracts { get; init; } = true;
}

/// <summary>
/// SMT ソルバー Z3 を用いて、AliceScript の契約 (requires / ensures) と型付きの変数への代入を静的に検証します。
/// </summary>
/// <remarks>
/// number は IEEE 754 の倍精度浮動小数点数として扱うため、丸め誤差や NaN による違反も見つけます。
/// 解析は健全性を優先しており、「証明された」結果は実行時にも必ず成り立ちます。
/// 一方で「反例」は、未知の関数の戻り値などを含まない経路で見つかったものですが、
/// 呼び出し元が渡しうる値かどうかまでは考慮しません (関数の中の検証項目では、引数は任意の値として扱います)。
/// </remarks>
public static class ScriptVerifier
{
    /// <summary>
    /// スクリプトを検証します。<see cref="VerificationOptions.ElideProvenContracts"/> が true の場合、
    /// 証明された事後条件を <see cref="ParsedScript.ProvenContracts"/> に追加し、コンパイル時に実行時のチェックを省略させます。
    /// </summary>
    public static IReadOnlyList<VerificationResult> Verify(ParsedScript script, VerificationOptions? options = null)
    {
        options ??= new VerificationOptions();
        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoding = new ValueEncoding(ctx);
        var executor = new SymbolicExecutor(encoding, script.Settings, script.Statements, options.AllowRedeclaration);

        executor.AnalyzeMain(script.Statements);
        var ensures = new List<(Expression Contract, string Function)>();
        foreach (var (info, cls) in executor.AllFunctions(script.Statements))
        {
            executor.AnalyzeFunction(info, cls);
            string name = string.IsNullOrEmpty(info.Name) ? "(ラムダ式)" : cls is null ? info.Name : $"{cls.Name}.{info.Name}";
            foreach (var e in info.Ensures) ensures.Add((e, name));
        }

        var solver = new ObligationSolver(encoding, options, new Reachability(encoding, executor));
        var results = new List<VerificationResult>();
        var groups = executor.Obligations.GroupBy(o => o.Group, ReferenceOrTupleComparer.Instance).ToDictionary(g => g.Key, g => g.ToList(), ReferenceOrTupleComparer.Instance);

        // 事後条件は、到達する return がない場合 (常に例外になる関数など) も結果を出します
        foreach (var (contract, function) in ensures)
        {
            if (!groups.ContainsKey(contract))
            {
                bool elide = options.ElideProvenContracts && AstQueries.IsSideEffectFree(contract);
                if (elide) script.ProvenContracts.Add(contract);
                results.Add(new VerificationResult
                {
                    Kind = VerificationKind.Ensures,
                    Status = VerificationStatus.Proved,
                    Span = contract.Span,
                    Subject = $"関数 `{function}` の事後条件 (ensures)",
                    Function = function,
                    CheckElided = elide,
                });
            }
        }

        foreach (var (_, obligations) in groups)
        {
            var first = obligations[0];
            var status = VerificationStatus.Proved;
            string? counterexample = null;
            foreach (var ob in obligations)
            {
                var (st, ce) = solver.Solve(ob);
                if (st == VerificationStatus.Proved && ob.Unsound) st = VerificationStatus.Unknown;
                if (st == VerificationStatus.Refuted)
                {
                    status = VerificationStatus.Refuted;
                    counterexample = ce;
                    break;
                }
                if (st == VerificationStatus.Conditional)
                {
                    status = VerificationStatus.Conditional;
                    counterexample = ce;
                }
                else if (st == VerificationStatus.Unknown && status != VerificationStatus.Conditional)
                {
                    status = VerificationStatus.Unknown;
                }
            }

            bool elided = false;
            if (status == VerificationStatus.Proved && first.Contract is { } c && options.ElideProvenContracts && AstQueries.IsSideEffectFree(c))
            {
                script.ProvenContracts.Add(c);
                elided = true;
            }
            results.Add(new VerificationResult
            {
                Kind = first.Kind switch
                {
                    ObligationKind.Requires => VerificationKind.Requires,
                    ObligationKind.Ensures => VerificationKind.Ensures,
                    ObligationKind.ArgumentType => VerificationKind.ArgumentType,
                    _ => VerificationKind.Assignment,
                },
                Status = status,
                Span = first.Span,
                Subject = first.Message,
                Problem = first.Problem,
                Function = first.Function,
                Counterexample = counterexample,
                CheckElided = elided,
            });
        }

        return results.OrderBy(r => r.Span.File, StringComparer.Ordinal).ThenBy(r => r.Span.Line).ThenBy(r => r.Span.Column).ToList();
    }

    /// <summary>検証項目のキー (ノードまたはノードの組) を比較します</summary>
    private sealed class ReferenceOrTupleComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceOrTupleComparer Instance = new();

        public new bool Equals(object? x, object? y) => x switch
        {
            ITuple tx when y is ITuple ty => tx.Length == ty.Length && Enumerable.Range(0, tx.Length).All(i => ReferenceEquals(tx[i], ty[i])),
            _ => ReferenceEquals(x, y),
        };

        public int GetHashCode(object obj)
        {
            if (obj is ITuple t)
            {
                var hash = new HashCode();
                for (int i = 0; i < t.Length; i++) hash.Add(t[i] is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(t[i]!));
                return hash.ToHashCode();
            }
            return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }
}

/// <summary>検証条件を Z3 で解きます</summary>
internal sealed class ObligationSolver
{
    public ObligationSolver(ValueEncoding encoding, VerificationOptions options, Reachability reachability)
    {
        E = encoding;
        m_options = options;
        m_reachability = reachability;
    }

    private readonly Reachability m_reachability;

    /// <summary>
    /// 検証条件を解きます。関数の中の検証条件 (事後条件を除きます) で反例が見つかった場合は、
    /// スクリプト中の呼び出しからその反例に到達できるかを調べ、到達できない場合は Conditional を返します。
    /// 事後条件は関数がすべての入力に対して約束するものなので、呼び出し元に関係なく反例を報告します。
    /// </summary>
    public (VerificationStatus Status, string? Counterexample) Solve(Obligation ob)
    {
        var (status, counterexample) = SolveModular(ob);
        if (status != VerificationStatus.Refuted || ob.Kind == ObligationKind.Ensures || ob.Owner is null || ob.Inputs.Count == 0)
        {
            return (status, counterexample);
        }
        var reach = m_reachability.Of(ob.Owner);
        if (!reach.IsFalse)
        {
            using var solver = NewSolver(m_options.TimeoutMilliseconds);
            solver.Assert(ob.Pc, ob.Refute, reach);
            if (solver.Check() == Status.SATISFIABLE)
            {
                string text = Describe(solver.Model, ob);
                if (m_reachability.SiteOf(ob.Owner, solver.Model) is { } site) text += $" (呼び出し: {site})";
                return (VerificationStatus.Refuted, text);
            }
        }
        return (VerificationStatus.Conditional, counterexample);
    }

    private ValueEncoding E { get; }
    private readonly VerificationOptions m_options;

    // 反例の探索で試す数値 (単純な値から順に試します)
    private static readonly double[] s_candidates =
    {
        0, 1, -1, 2, 3, 10, 0.5, -2, 0.1, 7, 100, 0.25, -0.5, 1e300, double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.0, 5e-324,
    };

    private (VerificationStatus Status, string? Counterexample) SolveModular(Obligation ob)
    {
        // 1. 証明: Pc ∧ ¬Must が充足不能なら、常に成り立ちます
        using (var solver = NewSolver(m_options.TimeoutMilliseconds))
        {
            solver.Assert(ob.Pc, E.Not(ob.Must));
            var status = solver.Check();
            if (status == Status.UNSATISFIABLE) return (VerificationStatus.Proved, null);
            if (status == Status.SATISFIABLE && solver.Model.Eval(ob.Refute, true).IsTrue)
            {
                return (VerificationStatus.Refuted, Describe(solver.Model, ob));
            }
            if (status == Status.UNKNOWN)
            {
                // 時間切れの場合、反証も時間切れになるため、具体的な値で反例を探します
                return SearchCounterexample(ob) is { } found ? (VerificationStatus.Refuted, found) : (VerificationStatus.Unknown, null);
            }
        }

        // 2. 反証: Pc ∧ Refute が充足可能なら、反例があります
        using (var solver = NewSolver(m_options.TimeoutMilliseconds))
        {
            solver.Assert(ob.Pc, ob.Refute);
            var status = solver.Check();
            if (status == Status.SATISFIABLE) return (VerificationStatus.Refuted, Describe(solver.Model, ob));
            if (status == Status.UNSATISFIABLE) return (VerificationStatus.Unknown, null);
        }

        // 3. 時間切れの場合: 入力に具体的な数値を入れて反例を探します (浮動小数点数の演算は定数なら正確に評価されます)
        return SearchCounterexample(ob) is { } ce ? (VerificationStatus.Refuted, ce) : (VerificationStatus.Unknown, null);
    }

    private Solver NewSolver(uint timeout)
    {
        var solver = E.Ctx.MkSolver();
        var p = E.Ctx.MkParams();
        p.Add("timeout", timeout);
        solver.Parameters = p;
        return solver;
    }

    private string? SearchCounterexample(Obligation ob)
    {
        if (ob.Inputs.Count == 0 || m_options.CounterexampleSearchMilliseconds <= 0) return null;
        var watch = Stopwatch.StartNew();
        var formula = E.And(ob.Pc, ob.Refute);
        var inputs = ob.Inputs.ToArray();
        int n = inputs.Length;
        // 各入力の候補の位置の最大値が小さい組み合わせから順に試します
        for (int level = 0; level < s_candidates.Length; level++)
        {
            foreach (var combo in Combinations(n, level))
            {
                if (watch.ElapsedMilliseconds > m_options.CounterexampleSearchMilliseconds) return null;
                // 入力を定数に置き換えて簡約すると、浮動小数点数の演算が畳み込まれます
                var values = combo.Select(i => E.Num(s_candidates[i])).ToArray();
                var g = (BoolExpr)formula.Substitute(inputs, values).Simplify();
                if (g.IsFalse) continue;
                using var solver = NewSolver(300);
                solver.Assert(g);
                if (solver.Check() == Status.SATISFIABLE)
                {
                    return Describe(solver.Model, ob, inputs, values);
                }
            }
        }
        return null;
    }

    /// <summary>n 個の入力について、候補の位置の最大値がちょうど level になる組み合わせを列挙します</summary>
    private static IEnumerable<int[]> Combinations(int n, int level)
    {
        var combo = new int[n];
        IEnumerable<int[]> Rec(int i, bool hasLevel)
        {
            if (i == n)
            {
                if (hasLevel) yield return (int[])combo.Clone();
                yield break;
            }
            for (int v = 0; v <= level; v++)
            {
                combo[i] = v;
                foreach (var c in Rec(i + 1, hasLevel || v == level)) yield return c;
            }
        }
        return Rec(0, false);
    }

    private string Describe(Model model, Obligation ob, Expr[]? from = null, Expr[]? to = null)
        => string.Join(", ", ob.Display.Select(d => $"{d.Name} = {E.Render(model, from is null ? d.Value : d.Value.Substitute(from, to!))}"));
}

/// <summary>
/// 関数の引数の値が、スクリプト中の呼び出し (呼び出し元の呼び出し元を含みます) から渡されうる条件を作ります
/// </summary>
internal sealed class Reachability
{
    public Reachability(ValueEncoding encoding, SymbolicExecutor executor)
    {
        E = encoding;
        m_executor = executor;
    }

    private ValueEncoding E { get; }
    private readonly SymbolicExecutor m_executor;
    private readonly Dictionary<(FunctionInfo, int), BoolExpr> m_cache = new();

    /// <summary>呼び出し元をたどる深さの上限 (再帰呼び出しなど)。上限を超えた経路は到達しないものとします</summary>
    private const int MaxDepth = 4;

    public BoolExpr Of(FunctionInfo function) => Of(function, 0);

    private BoolExpr Of(FunctionInfo? function, int depth)
    {
        if (function is null) return E.True;
        if (depth > MaxDepth) return E.False;
        if (m_cache.TryGetValue((function, depth), out var cached)) return cached;
        BoolExpr result = E.False;
        if (m_executor.CallSites.TryGetValue(function, out var sites) && m_executor.FunctionInputs.ContainsKey(function))
        {
            result = E.Or(sites.Select(site => E.And(site.Pc, Binding(function, site), Of(site.Caller, depth + 1))).ToArray());
        }
        m_cache[(function, depth)] = result;
        return result;
    }

    /// <summary>関数の引数が、呼び出し箇所で渡された値に等しい条件 (値が正確に分かる場合だけ)</summary>
    private BoolExpr Binding(FunctionInfo function, CallSite site)
        => E.And(m_executor.FunctionInputs[function]
            .Select(input => site.Arguments.TryGetValue(input.Name, out var arg)
                ? E.And(E.Ctx.MkEq(input.Value, arg.Value), arg.Exact)
                : E.True)
            .ToArray());

    /// <summary>モデルで反例に到達する直接の呼び出し箇所</summary>
    public SourceSpan? SiteOf(FunctionInfo function, Model model)
    {
        if (!m_executor.CallSites.TryGetValue(function, out var sites)) return null;
        foreach (var site in sites)
        {
            if (model.Eval(E.And(site.Pc, Binding(function, site)), true).IsTrue) return site.Span;
        }
        return null;
    }
}
