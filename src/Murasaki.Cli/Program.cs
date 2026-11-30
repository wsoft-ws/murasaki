using Murasaki;
using Murasaki.Compiler;
using Murasaki.Hosting;
using Murasaki.Parsing;
using Murasaki.Runtime;
using Murasaki.Verification;

namespace Murasaki.Cli;

internal static class Program
{
    // AliceScript の深い再帰に耐えられるよう、大きなスタックを持つスレッドで実行します
    private static int Main(string[] args) => ScriptHost.RunWithLargeStack(() => Run(args));

    private static int Run(string[] args)
    {
        string? file = null;
        string? code = null;
        string? output = null;
        var scriptArgs = new List<string>();
        bool interactive = false;
        VerifyMode verify = VerifyMode.None;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (file is not null || code is not null)
            {
                scriptArgs.Add(arg);
                continue;
            }
            switch (arg)
            {
                case "-h":
                case "--help":
                    PrintHelp();
                    return 0;
                case "-v":
                case "--version":
                    Console.WriteLine($"{Interpreter.ImplementationName} {Interpreter.ImplementationVersion.ToString(3)} (AliceScript {Interpreter.LanguageVersion})");
                    return 0;
                case "--verify":
                    verify = VerifyMode.Warnings;
                    break;
                case "--verify-all":
                    verify = VerifyMode.All;
                    break;
                case "-i":
                case "--interactive":
                    interactive = true;
                    break;
                case "-e":
                case "--eval":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("murasaki: -e オプションには実行するコードを指定してください");
                        return 2;
                    }
                    code = args[++i];
                    break;
                case "-o":
                case "--output":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("murasaki: -o オプションには出力するファイルの名前を指定してください");
                        return 2;
                    }
                    output = args[++i];
                    break;
                case "--":
                    if (i + 1 < args.Length) file = args[++i];
                    break;
                default:
                    if (arg.StartsWith('-') && arg.Length > 1)
                    {
                        Console.Error.WriteLine($"murasaki: 不明なオプション `{arg}` です。--help で使い方を確認できます");
                        return 2;
                    }
                    file = arg;
                    break;
            }
        }

        if (output is not null)
        {
            return Compile(file, code, output, verify);
        }

        var interpreter = new Interpreter { ScriptArguments = scriptArgs };
        if (verify != VerifyMode.None)
        {
            interpreter.ScriptParsed = parsed => Verify(parsed, verify, interpreter.AllowRedeclaration);
        }

        if (code is not null)
        {
            return Execute(() => interpreter.Execute(code, "<eval>"));
        }
        if (file is not null)
        {
            return Execute(() => interpreter.ExecuteFile(file));
        }
        if (Console.IsInputRedirected && !interactive)
        {
            string source = Console.In.ReadToEnd();
            interpreter.Input = TextReader.Null;
            return Execute(() => interpreter.Execute(source, "<stdin>"));
        }
        return new Repl(interpreter).Run();
    }

    private static int Execute(Func<AliceValue> action) => ScriptHost.Execute(action);

    private enum VerifyMode { None, Warnings, All }

    /// <summary>SMT ソルバーでスクリプトを検証し、結果を標準エラー出力に表示します</summary>
    private static void Verify(ParsedScript parsed, VerifyMode mode, bool allowRedeclaration = false)
    {
        IReadOnlyList<VerificationResult> results;
        try
        {
            results = ScriptVerifier.Verify(parsed, new VerificationOptions { AllowRedeclaration = allowRedeclaration });
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException)
        {
            Console.Error.WriteLine($"murasaki: SMT ソルバー (Z3) を読み込めないため、検証できませんでした: {ex.Message}");
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 検証は任意の機能なので、失敗してもスクリプトの実行は続けます (途中の証明結果は使いません)
            parsed.ProvenContracts.Clear();
            Console.Error.WriteLine($"murasaki: 検証中にエラーが発生したため、検証を中止しました: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        foreach (var r in results)
        {
            if (mode == VerifyMode.All || r.Status == VerificationStatus.Refuted)
            {
                string label = r.Status switch
                {
                    VerificationStatus.Proved => "証明",
                    VerificationStatus.Refuted => "警告",
                    VerificationStatus.Conditional => "注意",
                    _ => "不明",
                };
                Console.Error.WriteLine($"検証{label}: {r}{(r.CheckElided ? " (実行時のチェックを省略します)" : "")}");
            }
        }
        if (results.Count > 0)
        {
            int proved = results.Count(r => r.Status == VerificationStatus.Proved);
            int refuted = results.Count(r => r.Status == VerificationStatus.Refuted);
            int conditional = results.Count(r => r.Status == VerificationStatus.Conditional);
            int unknown = results.Count - proved - refuted - conditional;
            int elided = results.Count(r => r.CheckElided);
            string file = string.IsNullOrEmpty(parsed.FileName) ? "" : parsed.FileName + ": ";
            Console.Error.WriteLine($"検証結果: {file}証明 {proved} 件、反例あり {refuted} 件、条件付き {conditional} 件、不明 {unknown} 件 (実行時のチェックを省略した事後条件 {elided} 件)");
        }
    }

    /// <summary>スクリプトを .NET のアセンブリ (IL) にコンパイルして保存します</summary>
    private static int Compile(string? file, string? code, string output, VerifyMode verify)
    {
        if (file is null && code is null)
        {
            Console.Error.WriteLine("murasaki: コンパイルするスクリプトのファイル、または -e でコードを指定してください");
            return 2;
        }
        try
        {
            ParsedScript parsed;
            string? sourcePath = null;
            if (file is not null)
            {
                sourcePath = Path.GetFullPath(file);
                parsed = ScriptParser.Parse(Interpreter.ReadSource(sourcePath), Path.GetFileName(sourcePath));
            }
            else
            {
                parsed = ScriptParser.Parse(code!, "<eval>");
            }
            if (verify != VerifyMode.None)
            {
                Verify(parsed, verify);
            }
            var written = ScriptCompiler.SaveExecutable(parsed, output, sourcePath);
            Console.WriteLine($"{written[0]} を出力しました。");
            string relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), written[0]);
            Console.WriteLine($"実行するには: dotnet {(relative.StartsWith("..", StringComparison.Ordinal) ? written[0] : relative)}");
            return 0;
        }
        catch (AliceException ex)
        {
            Console.Error.WriteLine("エラー: " + ex.Describe());
            return 1;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"murasaki: ファイルを出力できませんでした: {ex.Message}");
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"""
            {Interpreter.ImplementationName} - The next generation AliceScript compiler

            スクリプトは .NET の IL にコンパイルしてから実行します。

            使い方:
              murasaki                    対話型実行モード (REPL) を起動します
              murasaki <file> [args...]   スクリプトファイルをコンパイルして実行します
              murasaki -e <code>          指定したコードをコンパイルして実行します
              murasaki -o <out.dll> <file>
              murasaki -o <out.dll> -e <code>
                                          スクリプトを .NET のアセンブリにコンパイルして保存します
                                          (dotnet <out.dll> で実行できます)
              murasaki --verify ...       実行・コンパイルの前に SMT ソルバー (Z3) で契約と型付きの変数への
                                          代入を検証し、反例が見つかった項目を警告します
                                          (証明できた ensures は実行時のチェックを省略します)
              murasaki --verify-all ...   --verify と同様に検証し、すべての検証項目の結果を表示します
              murasaki -i, --interactive  標準入力がリダイレクトされていても REPL を起動します
              murasaki -v, --version      バージョン情報を表示します
              murasaki -h, --help         このヘルプを表示します
            """);
    }
}
