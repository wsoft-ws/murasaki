using System.Text;
using Murasaki.Runtime;

namespace Murasaki.Hosting;

/// <summary>
/// コマンドラインからスクリプトを実行するための補助機能
/// (murasaki コマンドと、コンパイルして保存した実行可能なアセンブリから使用されます)
/// </summary>
public static class ScriptHost
{
    /// <summary>AliceScript の深い再帰に耐えられるよう、スクリプトはこの大きさのスタックを持つスレッドで実行します</summary>
    public const int StackSize = 256 * 1024 * 1024;

    /// <summary>標準入出力を UTF-8 に設定し、大きなスタックを持つスレッドで処理を実行します</summary>
    public static int RunWithLargeStack(Func<int> action)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        int exitCode = 0;
        var thread = new Thread(() => exitCode = action(), StackSize);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    /// <summary>スクリプトを実行し、終了コードを返します。エラーは標準エラー出力に表示します。</summary>
    public static int Execute(Func<AliceValue> action)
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

    /// <summary>コンパイルして保存したスクリプトのエントリポイントから呼び出されます</summary>
    /// <param name="args">スクリプトに渡すコマンドライン引数</param>
    /// <param name="body">スクリプトのトップレベル</param>
    /// <param name="sourcePath">コンパイル元のスクリプトのファイルの場所</param>
    public static int RunMain(string[] args, CompiledBody body, string sourcePath)
        => RunWithLargeStack(() =>
        {
            var interpreter = new Interpreter { ScriptArguments = args };
            return Execute(() => interpreter.RunCompiled(body, sourcePath));
        });
}
