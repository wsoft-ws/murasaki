using Murasaki;
using Murasaki.Compiler;
using Murasaki.Hosting;
using Murasaki.Parsing;
using Murasaki.Runtime;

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
            return Compile(file, code, output);
        }

        var interpreter = new Interpreter { ScriptArguments = scriptArgs };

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

    /// <summary>スクリプトを .NET のアセンブリ (IL) にコンパイルして保存します</summary>
    private static int Compile(string? file, string? code, string output)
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
              murasaki -i, --interactive  標準入力がリダイレクトされていても REPL を起動します
              murasaki -v, --version      バージョン情報を表示します
              murasaki -h, --help         このヘルプを表示します
            """);
    }
}
