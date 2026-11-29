using Murasaki.Runtime;

namespace Murasaki.Tests;

/// <summary>
/// Scripts ディレクトリの *.alice を実行し、同名の *.out ファイルと標準出力を比較します。
/// </summary>
public class ScriptTests
{
    private static string ScriptsDirectory => Path.Combine(AppContext.BaseDirectory, "Scripts");

    public static IEnumerable<object[]> Scripts()
        => Directory.GetFiles(ScriptsDirectory, "*.alice")
            .Where(f => File.Exists(Path.ChangeExtension(f, ".out")))
            .Select(f => new object[] { Path.GetFileName(f) })
            .OrderBy(a => (string)a[0]);

    [Theory]
    [MemberData(nameof(Scripts))]
    public void ScriptProducesExpectedOutput(string script)
    {
        string path = Path.Combine(ScriptsDirectory, script);
        string expected = File.ReadAllText(Path.ChangeExtension(path, ".out")).ReplaceLineEndings("\n");

        var output = new StringWriter();
        var interpreter = new Interpreter(new InterpreterOptions { Output = output, ErrorOutput = output, Input = new StringReader("murasaki\n") });
        try
        {
            interpreter.ExecuteFile(path);
        }
        catch (AliceException ex)
        {
            Assert.Fail($"{script} の実行中にエラーが発生しました:\n{ex.Describe()}\n--- 出力 ---\n{output}");
        }

        Assert.Equal(expected, output.ToString().ReplaceLineEndings("\n"));
    }
}
