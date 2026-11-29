using System.Text;
using Murasaki;
using Murasaki.Runtime;

namespace Murasaki.Cli;

internal static class Program
{
    // AliceScript の深い再帰に耐えられるよう、大きなスタックを持つスレッドで実行します
    private const int StackSize = 256 * 1024 * 1024;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);

        int exitCode = 0;
        var thread = new Thread(() => exitCode = Run(args), StackSize);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static int Run(string[] args)
    {
        string? file = null;
        string? code = null;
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

    private static int Execute(Func<AliceValue> action)
    {
        try
        {
            action();
            return 0;
        }
        catch (AliceExitException exit)
        {
            return exit.ExitCode;
        }
        catch (AliceException ex)
        {
            Console.Out.Flush();
            Console.Error.WriteLine("エラー: " + ex.Describe());
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"""
            {Interpreter.ImplementationName} - The next generation AliceScript interpreter

            使い方:
              murasaki                    対話型実行モード (REPL) を起動します
              murasaki <file> [args...]   スクリプトファイルを実行します
              murasaki -e <code>          指定したコードを実行します
              murasaki -i, --interactive  標準入力がリダイレクトされていても REPL を起動します
              murasaki -v, --version      バージョン情報を表示します
              murasaki -h, --help         このヘルプを表示します
            """);
    }
}
