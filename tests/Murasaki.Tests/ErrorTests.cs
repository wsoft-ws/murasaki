using Murasaki.Runtime;

namespace Murasaki.Tests;

/// <summary>
/// Losetta と同じエラーコードで失敗することを確認します
/// </summary>
public class ErrorTests
{
    [Theory]
    [InlineData("number x = 1; x = \"a\";", ErrorCode.TYPE_MISMATCH)]
    [InlineData("var x = 1; x = \"s\";", ErrorCode.TYPE_MISMATCH)]
    [InlineData("number x = null;", ErrorCode.VARIABLE_IS_NULL)]
    [InlineData("const c = 1; c = 2;", ErrorCode.CANT_ASSIGN_TO_READ_ONLY)]
    [InlineData("readonly var r = 1; r = 2;", ErrorCode.CANT_ASSIGN_TO_READ_ONLY)]
    [InlineData("y = 3;", ErrorCode.COULDNT_FIND_VARIABLE)]
    [InlineData("print(undefinedName);", ErrorCode.COULDNT_FIND_VARIABLE)]
    [InlineData("undefinedFunc();", ErrorCode.COULDNT_FIND_FUNCTION)]
    [InlineData("var a = 1; var a = 2;", ErrorCode.VARIABLE_ALREADY_DEFINED)]
    [InlineData("var v = 1; function h() { var v = 2; } h();", ErrorCode.VARIABLE_ALREADY_DEFINED)]
    [InlineData("function f() {} function f() {}", ErrorCode.FUNCTION_IS_ALREADY_DEFINED)]
    [InlineData("switch (1) { case 1: print(1); }", ErrorCode.CASE_BLOCK_MISSING_BREAK)]
    [InlineData("function f(a) {} f(1, 2);", ErrorCode.TOO_MANY_ARGUREMENTS)]
    [InlineData("function f(a) {} f();", ErrorCode.INCOMPLETE_ARGUMENTS)]
    [InlineData("function f(number a) {} f(\"s\");", ErrorCode.WRONG_TYPE_VARIABLE)]
    [InlineData("function f(ref a) {} var x = 1; f(x);", ErrorCode.ARGUMENT_MUST_BE_PASSED_WITH_KEYWORD)]
    [InlineData("function f(a) {} var x = 1; f(ref x);", ErrorCode.ARGUMENT_CANT_USE_WITH_KEYWORD)]
    [InlineData("number function f() { return \"s\"; } f();", ErrorCode.TYPE_MISMATCH)]
    [InlineData("void function f() { return 1; } f();", ErrorCode.TYPE_MISMATCH)]
    [InlineData("function f(x) requires(x > 0) { } f(-1);", ErrorCode.ASSERTION_ERROR)]
    [InlineData("function f(x) ensures(return > 0) { return x; } f(-1);", ErrorCode.ASSERTION_ERROR)]
    [InlineData("print([1, 2][5]);", ErrorCode.INDEX_OUT_OF_RANGE)]
    [InlineData("\"abc\".NoSuchMethod();", ErrorCode.PROPERTY_OR_METHOD_NOT_FOUND)]
    [InlineData("var s = \"abc;", ErrorCode.UNBALANCED_QUOTES)]
    [InlineData("print(1 + );", ErrorCode.INVALID_SYNTAX)]
    [InlineData("try { }", ErrorCode.TRY_BLOCK_MISSING_HANDLERS)]
    [InlineData("print(\"\\q\");", ErrorCode.UNKNOWN_ESCAPE_CHAR)]
    [InlineData("var n = 1__;", ErrorCode.INVALID_NUMERIC_REPRESENTATION)]
    [InlineData("using No.Such.Namespace;", ErrorCode.NAMESPACE_NOT_FOUND)]
    [InlineData("class B : NoSuchBase { }", ErrorCode.COULDNT_FIND_CLASS)]
    [InlineData("#error stop", ErrorCode.USER_DEFINED)]
    [InlineData("throw \"user error\";", ErrorCode.USER_DEFINED)]
    [InlineData("Alice.Diagnostics.Assert(false);", ErrorCode.ASSERTION_ERROR)]
    [InlineData("function f() { f(); } f();", ErrorCode.TOO_MANY_REPETITIONS)]
    [InlineData("var x = 1 + true;", ErrorCode.INVALID_OPERAND)]
    [InlineData("function g(x) {} g x;", ErrorCode.INVALID_SYNTAX)]
    public void ReportsExpectedErrorCode(string code, ErrorCode expected)
    {
        var ex = TestHelper.RunError(code);
        Assert.Equal((int)expected, ex.Code);
    }

    [Fact]
    public void ErrorHasSourceLocation()
    {
        var ex = TestHelper.RunError("var a = 1;\nvar b = 2;\nprint(c);");
        Assert.Equal(3, ex.Span?.Line);
    }

    [Fact]
    public void ErrorHasScriptStackTrace()
    {
        var ex = TestHelper.RunError("function inner() { throw \"x\"; }\nfunction outer() { inner(); }\nouter();");
        Assert.Equal(new[] { "outer", "inner" }, ex.ScriptStackTrace.Select(f => f.FunctionName));
    }

    [Fact]
    public void ThrowWithErrorCode()
    {
        var ex = TestHelper.RunError("throw(\"custom\", 300);");
        Assert.Equal(300, ex.Code);
        Assert.Equal("custom", ex.Message);
    }
}
