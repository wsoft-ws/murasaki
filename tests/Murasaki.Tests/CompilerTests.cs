using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Murasaki.Compiler;
using Murasaki.Parsing;
using Murasaki.Runtime;

namespace Murasaki.Tests;

/// <summary>
/// AliceScript から IL へのコンパイラのテスト
/// </summary>
public class CompilerTests
{
    private static string ScriptsDirectory => Path.Combine(AppContext.BaseDirectory, "Scripts");

    public static IEnumerable<object[]> Scripts()
        => Directory.GetFiles(ScriptsDirectory, "*.alice")
            .Select(f => new object[] { Path.GetFileName(f) })
            .OrderBy(a => (string)a[0]);

    /// <summary>
    /// 生成したすべてのメソッドを JIT コンパイルし、不正な IL (InvalidProgramException) が含まれないことを確認します。
    /// 実行されない経路の IL も検査できます。
    /// </summary>
    [Theory]
    [MemberData(nameof(Scripts))]
    public void GeneratedIlIsValid(string script)
    {
        string path = Path.Combine(ScriptsDirectory, script);
        var parsed = ScriptParser.Parse(Interpreter.ReadSource(path), script);
        var image = ScriptCompiler.CompileToImage(parsed, new CompileOptions { Executable = true, SourcePath = path });

        var context = new AssemblyLoadContext("verify", isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(new MemoryStream(image));
            var type = assembly.GetType(ScriptCompiler.ProgramTypeName)!;
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
            Assert.NotEmpty(methods);
            foreach (var method in methods)
            {
                RuntimeHelpers.PrepareMethod(method.MethodHandle);
            }
            RuntimeHelpers.RunClassConstructor(type.TypeHandle);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void ExpressionResultFlowsThroughCompiledCode()
    {
        var interpreter = new Interpreter(new InterpreterOptions { Output = TextWriter.Null });
        interpreter.Execute("function sq(x) { return x * x; } var total = 0; for (var i = 1; i <= 10; i++) { total += sq(i); }");
        Assert.Equal(385, ((NumberValue)interpreter.Evaluate("total")).Value);
    }

    [Fact]
    public void ClosuresCaptureVariablesPerIteration()
    {
        var output = TestHelper.Run("""
            var fs = [];
            for (var i = 0; i < 3; i++) { var j = i * 10; fs.Add(() => j); }
            foreach (var f in fs) print(f());
            function counter() { var c = 0; return () => { c++; return c; }; }
            var c1 = counter();
            c1(); c1();
            print(c1());
            function later() { function get() { return y; } var y = 5; return get(); }
            print(later());
            """);
        Assert.Equal("0\n10\n20\n3\n5\n", output);
    }

    [Fact]
    public void FieldsTakePrecedenceOverOuterLocalsInMethods()
    {
        var output = TestHelper.Run("""
            function make() {
                var name = "outer";
                var other = "captured";
                class Local { var name = "field"; function show() { return name + ":" + other; } }
                return new Local();
            }
            print(make().show());
            """);
        Assert.Equal("field:captured\n", output);
    }

    [Fact]
    public void LoopBodyVariablesAreFreshEachIteration()
    {
        var ex = TestHelper.RunError("var n = 0; while (n < 2) { n++; if (n == 2) { print(x); } var x = 1; }");
        Assert.Equal((int)ErrorCode.COULDNT_FIND_VARIABLE, ex.Code);
    }

    [Fact]
    public void BreakAndContinueInsideTryFinally()
    {
        var output = TestHelper.Run("""
            for (var i = 0; i < 4; i++) {
                try {
                    if (i == 1) continue;
                    if (i == 3) break;
                    print(i);
                } finally {
                    print("f" + i);
                }
            }
            function g() { try { return "r"; } finally { print("fin"); } }
            print(g());
            """);
        Assert.Equal("0\nf0\nf1\n2\nf2\nf3\nfin\nr\n", output);
    }

    [Fact]
    public void CatchClauseFiltersAndRethrow()
    {
        var output = TestHelper.Run("""
            try {
                try { throw "inner"; } catch (e) when (e.Message == "other") { print("wrong"); }
            } catch (e) {
                print("outer " + e.Message);
            }
            try { [1][5]; } catch (e) { print(e.Error); }
            """);
        Assert.Equal("outer inner\nINDEX_OUT_OF_RANGE\n", output);
    }

    [Fact]
    public void ErrorReportsInnermostLocation()
    {
        var ex = TestHelper.RunError("var a = 1;\nvar d = [\"k\": 1,\n  undefinedKey: 2];");
        Assert.Equal(3, ex.Span?.Line);
        Assert.Equal(3, ex.Span?.Column);
    }

    [Fact]
    public void SavedAssemblyRunsWithDotnet()
    {
        string directory = Path.Combine(Path.GetTempPath(), "murasaki-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var parsed = ScriptParser.Parse("""
                function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); }
                print($"fib = {fib(15)}");
                print(Alice.Environment.env_commandlineargs());
                exit(3);
                """, "saved.alice");
            var files = ScriptCompiler.SaveExecutable(parsed, Path.Combine(directory, "saved"), null);
            Assert.True(File.Exists(Path.Combine(directory, "saved.dll")));
            Assert.True(File.Exists(Path.Combine(directory, "saved.runtimeconfig.json")));
            Assert.Contains(files, f => Path.GetFileName(f) == "Murasaki.Core.dll");

            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add(files[0]);
            start.ArgumentList.Add("x");
            start.ArgumentList.Add("y");
            using var process = Process.Start(start)!;
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 3, $"終了コード {process.ExitCode}\n{stdout}\n{stderr}");
            Assert.Equal("fib = 610\n[x, y]\n", stdout.ReplaceLineEndings("\n"));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
