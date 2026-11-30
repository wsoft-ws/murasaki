using Murasaki.Ast;
using Murasaki.Parsing;
using Murasaki.Runtime;
using Murasaki.Verification;

namespace Murasaki.Tests;

/// <summary>
/// SMT ソルバー (Z3) による静的検証のテスト
/// </summary>
public class VerifierTests
{
    private static (IReadOnlyList<VerificationResult> Results, ParsedScript Script) Verify(string code)
    {
        var script = ScriptParser.Parse(code, "test.alice");
        return (ScriptVerifier.Verify(script), script);
    }

    private static VerificationResult Single(IReadOnlyList<VerificationResult> results, VerificationKind kind, int line)
        => Assert.Single(results, r => r.Kind == kind && r.Span.Line == line);

    // ----------------------------------------------------------------
    // 事後条件 (ensures)
    // ----------------------------------------------------------------

    [Fact]
    public void ProvedEnsuresIsElided()
    {
        var (results, script) = Verify("""
            function sign(number x) ensures(return == 1 || return == -1 || return == 0) {
                if (x > 0) return 1;
                if (x < 0) return -1;
                return 0;
            }
            """);
        var r = Single(results, VerificationKind.Ensures, 1);
        Assert.Equal(VerificationStatus.Proved, r.Status);
        Assert.True(r.CheckElided);
        Assert.Single(script.ProvenContracts);
    }

    [Fact]
    public void ScriptWithElidedContractStillRuns()
    {
        var output = new StringWriter();
        var interpreter = new Interpreter(new InterpreterOptions { Output = output, ErrorOutput = output });
        int elided = 0;
        interpreter.ScriptParsed = parsed => elided += ScriptVerifier.Verify(parsed).Count(r => r.CheckElided);
        interpreter.Execute("""
            function abs(number x) requires(x == x) ensures(return >= 0) {
                if (x < 0) return -x;
                return x;
            }
            print(abs(-3));
            print(abs(4));
            """);
        Assert.Equal(1, elided);
        Assert.Equal("3\n4\n", output.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void NaNViolatesEnsures()
    {
        var (results, script) = Verify("""
            function clamp(number x) ensures(return >= 0 && return <= 10) {
                if (x < 0) return 0;
                if (x > 10) return 10;
                return x;
            }
            """);
        var r = Single(results, VerificationKind.Ensures, 1);
        Assert.Equal(VerificationStatus.Refuted, r.Status);
        Assert.Contains("x = NaN", r.Counterexample);
        Assert.Empty(script.ProvenContracts);
    }

    [Fact]
    public void RoundingErrorViolatesEnsures()
    {
        var (results, _) = Verify("""
            function safeDiv(a, b) requires(b != 0) ensures(return * b == a) {
                return a / b;
            }
            """);
        var r = Single(results, VerificationKind.Ensures, 1);
        Assert.Equal(VerificationStatus.Refuted, r.Status);
        Assert.NotNull(r.Counterexample);
    }

    [Fact]
    public void RefutedEnsuresIsStillCheckedAtRuntime()
    {
        var output = new StringWriter();
        var interpreter = new Interpreter(new InterpreterOptions { Output = output, ErrorOutput = output });
        interpreter.ScriptParsed = parsed => ScriptVerifier.Verify(parsed);
        var ex = Assert.ThrowsAny<AliceException>(() => interpreter.Execute("""
            function clamp(number x) ensures(return >= 0 && return <= 10) {
                if (x < 0) return 0;
                if (x > 10) return 10;
                return x;
            }
            clamp(0 / 0);
            """));
        Assert.Contains("事後条件", ex.Message);
    }

    // ----------------------------------------------------------------
    // 呼び出し元での事前条件 (requires) と引数の型
    // ----------------------------------------------------------------

    [Fact]
    public void CallSiteRequires()
    {
        var (results, _) = Verify("""
            function positive(number n) requires(n > 0) { return n; }
            positive(10);
            var limit = 10;
            limit = limit - 20;
            positive(limit);
            """);
        Assert.Equal(VerificationStatus.Proved, Single(results, VerificationKind.Requires, 2).Status);
        var bad = Single(results, VerificationKind.Requires, 5);
        Assert.Equal(VerificationStatus.Refuted, bad.Status);
        Assert.Equal("n = -10", bad.Counterexample);
    }

    [Fact]
    public void ArgumentType()
    {
        var (results, _) = Verify("""
            function twice(number x) { return x * 2; }
            twice(1);
            twice("1");
            """);
        Assert.Equal(VerificationStatus.Proved, Single(results, VerificationKind.ArgumentType, 2).Status);
        Assert.Equal(VerificationStatus.Refuted, Single(results, VerificationKind.ArgumentType, 3).Status);
    }

    [Fact]
    public void CallerUsesCalleeEnsures()
    {
        var (results, _) = Verify("""
            function abs(number x) requires(x == x) ensures(return >= 0) {
                if (x < 0) return -x;
                return x;
            }
            function nonNegative(number n) requires(n >= 0) { return n; }
            function f(number y) requires(y == y) {
                return nonNegative(abs(y));
            }
            """);
        var r = Assert.Single(results, r => r.Kind == VerificationKind.Requires && r.Subject.Contains("nonNegative"));
        Assert.Equal(VerificationStatus.Proved, r.Status);
    }

    // ----------------------------------------------------------------
    // 型付きの変数への代入
    // ----------------------------------------------------------------

    [Fact]
    public void TypedAssignment()
    {
        var (results, _) = Verify("""
            number total = 0;
            var label = "合計";
            total = label;
            """);
        Assert.Equal(VerificationStatus.Proved, Single(results, VerificationKind.Assignment, 1).Status);
        var bad = Single(results, VerificationKind.Assignment, 3);
        Assert.Equal(VerificationStatus.Refuted, bad.Status);
        Assert.Equal("total = \"合計\"", bad.Counterexample);
    }

    [Fact]
    public void NullableAndInferredTypes()
    {
        var (results, _) = Verify("""
            number? maybe = null;
            number notNull = null;
            """);
        Assert.Equal(VerificationStatus.Proved, Single(results, VerificationKind.Assignment, 1).Status);
        Assert.Equal(VerificationStatus.Refuted, Single(results, VerificationKind.Assignment, 2).Status);

        (results, _) = Verify("""
            var inferred = "a";
            inferred = "b";
            inferred = 1;
            """);
        Assert.Equal(VerificationStatus.Proved, Single(results, VerificationKind.Assignment, 2).Status);
        Assert.Equal(VerificationStatus.Refuted, Single(results, VerificationKind.Assignment, 3).Status);
    }

    [Fact]
    public void CodeAfterCertainErrorIsUnreachable()
    {
        // 3行目は必ず例外になるため、4行目には到達しません
        var (results, _) = Verify("""
            number total = 0;
            var label = "合計";
            total = label;
            total = "到達しない";
            """);
        Assert.Equal(VerificationStatus.Refuted, Single(results, VerificationKind.Assignment, 3).Status);
        Assert.Equal(VerificationStatus.Proved, Single(results, VerificationKind.Assignment, 4).Status);
    }

    [Fact]
    public void BranchesAreTrackedPerPath()
    {
        var (results, _) = Verify("""
            function pick(bool flag) {
                var v = 0;
                if (flag) { v = 1; } else { v = 2; }
                number n = v;
                return n;
            }
            """);
        Assert.Equal(VerificationStatus.Proved, Single(results, VerificationKind.Assignment, 4).Status);
    }

    // ----------------------------------------------------------------
    // 健全性: 証明できないものを「証明された」としないこと
    // ----------------------------------------------------------------

    [Fact]
    public void LoopIsNotOverApproximatedAsProved()
    {
        var (results, script) = Verify("""
            function count(number n) requires(n >= 0) ensures(return >= 0) {
                var i = 0;
                while (i < n) { i = i + 1; }
                return i;
            }
            """);
        Assert.NotEqual(VerificationStatus.Proved, Single(results, VerificationKind.Ensures, 1).Status);
        Assert.Empty(script.ProvenContracts);
    }

    [Fact]
    public void GlobalModifiedByFunctionIsNotTracked()
    {
        var (results, _) = Verify("""
            var x = 1;
            function bump() { x = -1; }
            function needPositive(number v) requires(v > 0) { return v; }
            bump();
            needPositive(x);
            """);
        Assert.NotEqual(VerificationStatus.Proved, Single(results, VerificationKind.Requires, 5).Status);
    }

    [Fact]
    public void EnsuresOfFunctionReassigningParameterIsNotAssumed()
    {
        var (results, _) = Verify("""
            function next(number x) ensures(return == x) {
                x = x + 1;
                return x;
            }
            function one(number y) requires(y == 1) { return y; }
            one(next(1));
            """);
        Assert.NotEqual(VerificationStatus.Proved, Single(results, VerificationKind.Requires, 6).Status);
    }

    [Fact]
    public void ExceptionInTryIsConsidered()
    {
        var (results, script) = Verify("""
            function h(number x) ensures(return > 0) {
                var r = 1;
                try {
                    r = -1;
                    unknownFunction();
                    r = 1;
                } catch (e) {
                }
                return r;
            }
            """);
        Assert.NotEqual(VerificationStatus.Proved, Single(results, VerificationKind.Ensures, 1).Status);
        Assert.Empty(script.ProvenContracts);
    }

    [Fact]
    public void UnknownCallResultDoesNotProduceFalseAlarm()
    {
        var (results, _) = Verify("""
            function needPositive(number v) requires(v > 0) { return v; }
            needPositive(Alice.Math.Abs(5) + 1);
            """);
        Assert.Equal(VerificationStatus.Unknown, Single(results, VerificationKind.Requires, 2).Status);
    }

    // ----------------------------------------------------------------
    // レビューで見つかった問題の回帰テスト
    // ----------------------------------------------------------------

    private static VerificationResult EnsuresOf(IReadOnlyList<VerificationResult> results, string function)
        => Assert.Single(results, r => r.Kind == VerificationKind.Ensures && r.Function == function);

    private static VerificationResult RequiresOf(IReadOnlyList<VerificationResult> results, string function)
        => Assert.Single(results, r => r.Kind == VerificationKind.Requires && r.Function == function);

    [Fact]
    public void EnsuresOfReplaceableFunctionIsNotAssumed()
    {
        const string code = """
            function g() ensures(return > 0) { return 1; }
            function pos(number n) requires(n > 0) { return n; }
            function f() { return pos(g()); }
            """;
        // 通常は呼び出し先 g の事後条件を仮定して、pos の事前条件を証明できます
        Assert.Equal(VerificationStatus.Proved, RequiresOf(Verify(code).Results, "f").Status);

        // REPL では g が後から再定義される可能性があります
        var script = ScriptParser.Parse(code, "test.alice");
        var results = ScriptVerifier.Verify(script, new VerificationOptions { AllowRedeclaration = true });
        Assert.NotEqual(VerificationStatus.Proved, RequiresOf(results, "f").Status);

        // virtual の関数は override で置き換えられる可能性があります
        var (virtualResults, _) = Verify("virtual " + code);
        Assert.NotEqual(VerificationStatus.Proved, RequiresOf(virtualResults, "f").Status);
    }

    [Fact]
    public void EnsuresCanUseResultOfCall()
    {
        var (results, _) = Verify("""
            // 戻り値 (メンバーの値) は return の時点で計算済みなので、ensures の中で参照しても例外になりません
            function len(s) ensures(return is number || !(return is number)) { return s.Length; }
            """);
        Assert.Equal(VerificationStatus.Proved, EnsuresOf(results, "len").Status);
    }

    [Fact]
    public void CapturedNameIsNotResolvedToTopLevelFunction()
    {
        var (results, _) = Verify("""
            function g() ensures(return > 0) { return 1; }
            function pos(number n) requires(n > 0) { return n; }
            function apply(g) {
                function h() { return pos(g()); }
                return h();
            }
            """);
        Assert.NotEqual(VerificationStatus.Proved, RequiresOf(results, "h").Status);
    }

    [Fact]
    public void CatchVariableIsNotResolvedToTopLevelFunction()
    {
        var (results, _) = Verify("""
            function e() ensures(return > 0) { return 1; }
            function pos(number n) requires(n > 0) { return n; }
            function k() {
                try { } catch (e) {
                    function q() { return pos(e()); }
                }
            }
            """);
        Assert.NotEqual(VerificationStatus.Proved, RequiresOf(results, "q").Status);
    }

    [Fact]
    public void RecursiveContractDoesNotOverflow()
    {
        var (results, _) = Verify("""
            function ok(n) requires(n <= 0 || ok(n - 1)) { return true; }
            ok(3);
            """);
        Assert.NotEmpty(results);
    }

    [Fact]
    public void LoopBodyScopeDoesNotLeakAfterBreak()
    {
        var (results, script) = Verify("""
            function f() ensures(return == 2) {
                for (;;) {
                    var t = 2;
                    if (c()) break;
                }
                return t;
            }
            """);
        Assert.NotEqual(VerificationStatus.Proved, EnsuresOf(results, "f").Status);
        Assert.Empty(script.ProvenContracts);
    }

    [Fact]
    public void UnknownCallMayModifyGlobals()
    {
        // bump は別のファイルや REPL の以前の行で定義されていて、x を書き換えるかもしれません
        var (results, _) = Verify("""
            function pos(number n) requires(n > 0) { return n; }
            var x = 1;
            bump();
            pos(x);
            """);
        Assert.NotEqual(VerificationStatus.Proved, Single(results, VerificationKind.Requires, 4).Status);

        // print に数値を渡すだけなら変数は書き換えられません
        (results, _) = Verify("""
            function pos(number n) requires(n > 0) { return n; }
            var x = 1;
            print(x);
            pos(x);
            """);
        Assert.Equal(VerificationStatus.Proved, Single(results, VerificationKind.Requires, 4).Status);
    }

    // ----------------------------------------------------------------
    // 呼び出し箇所を考慮した反例 (Conditional)
    // ----------------------------------------------------------------

    [Fact]
    public void UntypedParameterIsConditionalUnlessCalledWithWrongType()
    {
        var (results, _) = Verify("""
            function setTotal(v) { number total = v; return total; }
            setTotal(1);
            """);
        Assert.Equal(VerificationStatus.Conditional, Single(results, VerificationKind.Assignment, 1).Status);

        (results, _) = Verify("""
            function setTotal(v) { number total = v; return total; }
            setTotal(1);
            setTotal("x");
            """);
        var r = Single(results, VerificationKind.Assignment, 1);
        Assert.Equal(VerificationStatus.Refuted, r.Status);
        Assert.Contains("v = \"x\"", r.Counterexample);
        Assert.Contains("呼び出し: test.alice:3行", r.Counterexample);
    }

    [Fact]
    public void ReachabilityFollowsCallers()
    {
        var (results, _) = Verify("""
            function inner(v) { number t = v; return t; }
            function outer(w) { return inner(w); }
            outer("x");
            """);
        Assert.Equal(VerificationStatus.Refuted, Single(results, VerificationKind.Assignment, 1).Status);

        (results, _) = Verify("""
            function inner(v) { number t = v; return t; }
            function outer(w) { return inner(w); }
            outer(5);
            """);
        Assert.Equal(VerificationStatus.Conditional, Single(results, VerificationKind.Assignment, 1).Status);
    }

    [Fact]
    public void InexactArgumentDoesNotMakeRefutation()
    {
        // read() の戻り値は分からないので、実際の呼び出しから起きるとは言えません
        var (results, _) = Verify("""
            function setTotal(v) { number total = v; return total; }
            setTotal(read());
            """);
        Assert.Equal(VerificationStatus.Conditional, Single(results, VerificationKind.Assignment, 1).Status);
    }

    [Fact]
    public void EnsuresIsReportedRegardlessOfCallSites()
    {
        var (results, _) = Verify("""
            function clamp(number x) ensures(return >= 0 && return <= 10) {
                if (x < 0) return 0;
                if (x > 10) return 10;
                return x;
            }
            clamp(5);
            """);
        Assert.Equal(VerificationStatus.Refuted, EnsuresOf(results, "clamp").Status);
    }

    [Fact]
    public void ConstructorCallSites()
    {
        const string cls = """
            class P {
                number x = 0;
                P(px) requires(px != 0) { x = px; }
            }

            """;
        var (results, _) = Verify(cls + "new P(1);");
        Assert.Equal(VerificationStatus.Conditional, Single(results, VerificationKind.Assignment, 3).Status);
        Assert.Equal(VerificationStatus.Proved, Single(results, VerificationKind.Requires, 5).Status);

        (results, _) = Verify(cls + "new P(\"a\");");
        Assert.Equal(VerificationStatus.Refuted, Single(results, VerificationKind.Assignment, 3).Status);

        (results, _) = Verify(cls + "new P(0);");
        Assert.Equal(VerificationStatus.Refuted, Single(results, VerificationKind.Requires, 5).Status);
    }
}
