using Antlr4.Runtime;
using Antlr4.Runtime.Atn;
using Antlr4.Runtime.Misc;
using Murasaki.Ast;
using Murasaki.Parsing.Generated;
using Murasaki.Runtime;

namespace Murasaki.Parsing;

/// <summary>
/// 解析済みのスクリプト
/// </summary>
public sealed class ParsedScript
{
    public required string FileName { get; init; }
    public required IReadOnlyList<Statement> Statements { get; init; }
    public required ScriptSettings Settings { get; init; }
    public required IReadOnlyList<string> Messages { get; init; }

    /// <summary>
    /// 静的検証によって常に成り立つことが証明された契約 (ensures 句の条件式)。
    /// ここに含まれる条件式は、コンパイル時に実行時のチェックが省略されます。
    /// </summary>
    public ISet<Expression> ProvenContracts { get; } = new HashSet<Expression>(ReferenceEqualityComparer.Instance);
}

/// <summary>
/// ANTLR4 で生成した字句解析器・構文解析器を用いて AliceScript のソースコードを解析します
/// </summary>
public static class ScriptParser
{
    /// <summary>ソースコード全体を解析します</summary>
    public static ParsedScript Parse(string source, string fileName = "", ScriptSettings? baseSettings = null)
    {
        var pre = Preprocessor.Process(source, fileName, baseSettings);
        var parser = CreateParser(pre.Source, fileName, 1, 0, insertAtEof: true);
        var tree = ParseWithFallback(parser, p => p.program());
        var builder = new AstBuilder(fileName, 1, 0);
        return new ParsedScript
        {
            FileName = fileName,
            Statements = builder.BuildProgram((AliceScriptParser.ProgramContext)tree),
            Settings = pre.Settings,
            Messages = pre.Messages,
        };
    }

    /// <summary>式を1つ解析します (文字列補間の埋め込み式などに使用)</summary>
    public static Expression ParseExpression(string source, string fileName, int line, int column)
    {
        var parser = CreateParser(source, fileName, line, column, insertAtEof: false);
        var tree = ParseWithFallback(parser, p => p.standaloneExpression());
        var builder = new AstBuilder(fileName, line, column);
        return builder.BuildExpression(((AliceScriptParser.StandaloneExpressionContext)tree).expression());
    }

    private static AliceScriptParser CreateParser(string source, string fileName, int line, int column, bool insertAtEof)
    {
        var input = new AntlrInputStream(source) { name = fileName };
        var lexer = new AliceScriptLexer(input);
        if (line != 1 || column != 0)
        {
            lexer.Line = line;
            lexer.Column = column;
        }
        var errorListener = new ThrowingErrorListener(fileName);
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(errorListener);
        var tokens = new CommonTokenStream(new ListTokenSource(InsertVirtualSemicolons(lexer, insertAtEof), fileName));
        var parser = new AliceScriptParser(tokens);
        parser.RemoveErrorListeners();
        parser.AddErrorListener(errorListener);
        return parser;
    }

    /// <summary>
    /// '}' とファイル終端の直前に、仮想的な ';' を挿入します。
    /// これにより、ブロックの最後の文の ';' を省略できるようになります。
    /// </summary>
    private static List<IToken> InsertVirtualSemicolons(AliceScriptLexer lexer, bool insertAtEof)
    {
        var result = new List<IToken>();
        IToken? previous = null;
        foreach (var token in lexer.GetAllTokens())
        {
            if (token.Type == AliceScriptLexer.ERROR_CHAR)
            {
                var span = new SourceSpan(lexer.SourceName == IntStreamConstants.UnknownSourceName ? string.Empty : lexer.SourceName, token.Line, token.Column + 1);
                throw token.Text is "\"" or "'"
                    ? new AliceSyntaxException("クオーテーションが不均等です", span, ErrorCode.UNBALANCED_QUOTES)
                    : new AliceSyntaxException($"`{token.Text}`は無効な文字です", span, ErrorCode.INVALID_TOKEN);
            }
            if (token.Channel == TokenConstants.DefaultChannel)
            {
                if (token.Type == AliceScriptLexer.RBRACE && previous is not null && previous.Type != AliceScriptLexer.SEMI)
                {
                    result.Add(CreateVirtualSemicolon(previous));
                }
                previous = token;
            }
            result.Add(token);
        }
        if (insertAtEof && previous is not null && previous.Type != AliceScriptLexer.SEMI)
        {
            result.Add(CreateVirtualSemicolon(previous));
        }
        return result;
    }

    private static CommonToken CreateVirtualSemicolon(IToken previous)
        => new(AliceScriptLexer.SEMI, ";")
        {
            Line = previous.Line,
            Column = previous.Column + (previous.Text?.Length ?? 0),
            StartIndex = previous.StopIndex + 1,
            StopIndex = previous.StopIndex,
            Channel = TokenConstants.DefaultChannel,
        };

    // まず高速な SLL モードで解析し、失敗した場合のみ完全な LL モードで解析し直します
    private static ParserRuleContext ParseWithFallback(AliceScriptParser parser, Func<AliceScriptParser, ParserRuleContext> rule)
    {
        parser.Interpreter.PredictionMode = PredictionMode.SLL;
        var originalHandler = parser.ErrorHandler;
        parser.ErrorHandler = new BailErrorStrategy();
        try
        {
            return rule(parser);
        }
        catch (ParseCanceledException)
        {
            ((CommonTokenStream)parser.InputStream).Seek(0);
            parser.Reset();
            parser.ErrorHandler = originalHandler;
            parser.Interpreter.PredictionMode = PredictionMode.LL;
            return rule(parser);
        }
        catch (AliceSyntaxException)
        {
            ((CommonTokenStream)parser.InputStream).Seek(0);
            parser.Reset();
            parser.ErrorHandler = originalHandler;
            parser.Interpreter.PredictionMode = PredictionMode.LL;
            return rule(parser);
        }
    }

    private static string DescribeSyntaxError(IRecognizer recognizer, IToken? offending, string msg)
    {
        string near = offending is null || offending.Type == TokenConstants.EOF
            ? "ファイルの終端"
            : $"`{offending.Text}`";
        if (offending is not null && offending.Type == AliceScriptLexer.SEMI && offending.StartIndex > offending.StopIndex)
        {
            near = "文の終わり";
        }

        // 期待されるトークンが少ない場合は、それを示します
        if (recognizer is Parser parser)
        {
            try
            {
                var expected = parser.GetExpectedTokens();
                var names = expected.ToArray()
                    .Where(t => t > 0)
                    .Select(t => parser.Vocabulary.GetLiteralName(t))
                    .Where(n => n is not null)
                    .Select(n => n!.Trim('\''))
                    .ToList();
                if (names.Count is > 0 and <= 3)
                {
                    return $"構文エラー: {near} の付近で {string.Join("、", names.Select(n => $"`{n}`"))} が必要です";
                }
            }
            catch (Exception)
            {
                // 期待されるトークンを取得できない場合は、一般的なメッセージを使用します
            }
        }
        if (msg.StartsWith("missing ", StringComparison.Ordinal))
        {
            return $"構文エラー: {near} の付近でトークンが不足しています";
        }
        return $"構文エラー: {near} の付近を解析できません";
    }

    private sealed class ThrowingErrorListener : IAntlrErrorListener<int>, IAntlrErrorListener<IToken>
    {
        private readonly string m_fileName;

        public ThrowingErrorListener(string fileName) => m_fileName = fileName;

        public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e)
        {
            throw new AliceSyntaxException($"無効な文字です ({msg})", new SourceSpan(m_fileName, line, charPositionInLine + 1), ErrorCode.INVALID_TOKEN);
        }

        public void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e)
        {
            throw new AliceSyntaxException(DescribeSyntaxError(recognizer, offendingSymbol, msg), new SourceSpan(m_fileName, line, charPositionInLine + 1));
        }
    }
}
