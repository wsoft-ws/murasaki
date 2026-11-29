using System.Text;
using Murasaki;
using Murasaki.Runtime;

namespace Murasaki.Cli;

/// <summary>
/// 対話型実行モード (REPL)
/// </summary>
internal sealed class Repl
{
    private readonly Interpreter m_interpreter;

    public Repl(Interpreter interpreter)
    {
        m_interpreter = interpreter;
        // REPL では同じ名前の変数・関数を何度でも定義し直せるようにします
        m_interpreter.AllowRedeclaration = true;
    }

    public int Run()
    {
        Console.WriteLine($"{Interpreter.ImplementationName} {Interpreter.ImplementationVersion.ToString(3)} (AliceScript {Interpreter.LanguageVersion})");
        Console.WriteLine("終了するには exit; と入力するか、Ctrl+D (Windows では Ctrl+Z) を押してください。");

        var buffer = new StringBuilder();
        while (true)
        {
            Console.Write(buffer.Length == 0 ? "alice> " : "  ...> ");
            string? line = Console.ReadLine();
            if (line is null)
            {
                Console.WriteLine();
                return 0;
            }
            buffer.AppendLine(line);
            if (!IsComplete(buffer.ToString()))
            {
                continue;
            }

            string code = buffer.ToString();
            buffer.Clear();
            if (string.IsNullOrWhiteSpace(code))
            {
                continue;
            }

            try
            {
                var result = m_interpreter.Execute(code, "<repl>");
                if (result.Kind != ValueKind.Void && !IsStatementOnly(code))
                {
                    Console.WriteLine(Format(result));
                }
            }
            catch (AliceExitException exit)
            {
                return exit.ExitCode;
            }
            catch (AliceException ex)
            {
                Console.Out.Flush();
                Console.Error.WriteLine("エラー: " + ex.Describe());
            }
        }
    }

    // 値を REPL で見やすい形式に整形します
    private static string Format(AliceValue value) => value switch
    {
        StringValue s => "\"" + s.Value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
        NullValue => "null",
        ArrayValue a => "[" + string.Join(", ", a.Items.Select(Format)) + "]",
        _ => value.AsString(),
    };

    private static bool IsStatementOnly(string code)
    {
        string t = code.TrimStart();
        return t.StartsWith("var ") || t.StartsWith("const ") || t.StartsWith("function ") || t.StartsWith("class ");
    }

    // 括弧の対応が取れているかどうかで、入力が完結しているかを判定します
    private static bool IsComplete(string code)
    {
        int depth = 0;
        char quote = '\0';
        bool lineComment = false;
        bool blockComment = false;
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            char next = i + 1 < code.Length ? code[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\n') lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/') { blockComment = false; i++; }
                continue;
            }
            if (quote != '\0')
            {
                if (c == '\\') { i++; continue; }
                if (c == quote) quote = '\0';
                continue;
            }
            switch (c)
            {
                case '"':
                case '\'':
                    quote = c;
                    break;
                case '/' when next == '/':
                    lineComment = true;
                    break;
                case '/' when next == '*':
                    blockComment = true;
                    i++;
                    break;
                case '(':
                case '[':
                case '{':
                    depth++;
                    break;
                case ')':
                case ']':
                case '}':
                    depth--;
                    break;
            }
        }
        return depth <= 0 && !blockComment;
    }
}
