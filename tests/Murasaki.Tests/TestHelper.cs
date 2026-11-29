using Murasaki.Runtime;

namespace Murasaki.Tests;

internal static class TestHelper
{
    /// <summary>コードを実行し、標準出力の内容を返します</summary>
    public static string Run(string code)
    {
        var output = new StringWriter();
        var interpreter = new Interpreter(new InterpreterOptions { Output = output, ErrorOutput = output });
        interpreter.Execute(code);
        return output.ToString().ReplaceLineEndings("\n");
    }

    /// <summary>コードを実行し、発生したエラーを返します</summary>
    public static AliceException RunError(string code)
    {
        var output = new StringWriter();
        var interpreter = new Interpreter(new InterpreterOptions { Output = output, ErrorOutput = output });
        return Assert.ThrowsAny<AliceException>(() => interpreter.Execute(code));
    }
}
