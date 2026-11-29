using Murasaki.Runtime;

namespace Murasaki.Tests;

/// <summary>
/// C# から murasaki を利用する API のテスト
/// </summary>
public class ApiTests
{
    [Fact]
    public void ExecuteReturnsLastValue()
    {
        var interpreter = new Interpreter(new InterpreterOptions { Output = TextWriter.Null });
        var result = interpreter.Execute("var x = 20; x * 2 + 2;");
        Assert.Equal(42, Assert.IsType<NumberValue>(result).Value);
    }

    [Fact]
    public void ExecuteReturnsReturnValue()
    {
        var interpreter = new Interpreter(new InterpreterOptions { Output = TextWriter.Null });
        var result = interpreter.Execute("return \"done\"; print(\"unreachable\");");
        Assert.Equal("done", result.AsString());
    }

    [Fact]
    public void EvaluateExpression()
    {
        var interpreter = new Interpreter(new InterpreterOptions { Output = TextWriter.Null });
        interpreter.Execute("var items = [1, 2, 3];");
        Assert.Equal("[2, 4, 6]", interpreter.Evaluate("items.Select(x => x * 2)").AsString());
    }

    [Fact]
    public void CallScriptFunctionFromCSharp()
    {
        var interpreter = new Interpreter(new InterpreterOptions { Output = TextWriter.Null });
        interpreter.Execute("function add(a, b) { return a + b; }");
        Assert.Equal(7, ((NumberValue)interpreter.Call("add", 3, 4)).Value);
        Assert.Equal("ab", interpreter.Call("add", "a", "b").AsString());
    }

    [Fact]
    public void RegisterNativeFunction()
    {
        var output = new StringWriter();
        var interpreter = new Interpreter(new InterpreterOptions { Output = output });
        interpreter.RegisterFunction("twice", (Func<double, double>)(x => x * 2));
        interpreter.RegisterFunction("greet", 1, 1, ctx => new StringValue("Hello, " + ctx.String(0)), nameSpace: "My.Lib");
        interpreter.Execute("print(twice(21)); using My.Lib; print(greet(\"Alice\")); print(My.Lib.greet(\"Bob\"));");
        Assert.Equal("42\nHello, Alice\nHello, Bob\n", output.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ExitThrowsExitException()
    {
        var interpreter = new Interpreter(new InterpreterOptions { Output = TextWriter.Null });
        var ex = Assert.Throws<AliceExitException>(() => interpreter.Execute("exit(3);"));
        Assert.Equal(3, ex.ExitCode);
    }

    [Fact]
    public void ReadUsesConfiguredInput()
    {
        var output = new StringWriter();
        var interpreter = new Interpreter(new InterpreterOptions { Output = output, Input = new StringReader("World\n") });
        interpreter.Execute("print($\"Hello, {read()}!\");");
        Assert.Equal("Hello, World!\n", output.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void GlobalStatePersistsBetweenExecutions()
    {
        var output = new StringWriter();
        var interpreter = new Interpreter(new InterpreterOptions { Output = output });
        interpreter.Execute("var count = 1;");
        interpreter.Execute("count++; print(count);");
        Assert.Equal("2\n", output.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void SystemApisCanBeDisabled()
    {
        var interpreter = new Interpreter(new InterpreterOptions { Output = TextWriter.Null, EnableSystemApis = false });
        Assert.ThrowsAny<AliceException>(() => interpreter.Execute("using Alice.IO;"));
    }
}
