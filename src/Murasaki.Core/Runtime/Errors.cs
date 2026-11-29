using Murasaki.Ast;

namespace Murasaki.Runtime;

/// <summary>
/// AliceScript のエラーコード。Losetta の Exceptions 列挙体と同じ値を使用します。
/// </summary>
public enum ErrorCode
{
    NONE = 0x000,
    COULDNT_FIND_FUNCTION = 0x001,
    COULDNT_FIND_ARRAY = 0x002,
    INVALID_OPERAND = 0x003,
    COULDNT_FIND_VARIABLE = 0x004,
    ITS_RESERVED_NAME = 0x005,
    ILLEGAL_IDENTIFIER = 0x006,
    INCOMPLETE_ARGUMENTS = 0x009,
    INCOMPLETE_FUNCTION_DEFINITION = 0x00a,
    OBJECT_DOESNT_EXIST = 0x00b,
    PROPERTY_OR_METHOD_NOT_FOUND = 0x00c,
    INVALID_ARGUMENT = 0x00d,
    INVALID_ARGUMENT_FUNCTION = 0x00e,
    EXPECTED_ARRRAY = 0x00f,
    NUMBER_OUT_OF_RANGE = 0x012,
    TYPE_MISMATCH = 0x013,
    INSUFFICIENT_ARGUMETS = 0x014,
    BAD_PACKAGE = 0x015,
    NOT_EXISTS_INHERITANCE_BASE = 0x016,
    ARRAY_IS_DOESNT_HAVE_TUPLE = 0x017,
    VARIABLE_IS_NULL = 0x018,
    USER_DEFINED = 0x019,
    COULDNT_ADD_PARAMETERS_AFTER_PARMS_KEYWORD = 0x01a,
    FILE_NOT_FOUND = 0x01b,
    NAMESPACE_NOT_FOUND = 0x01c,
    NAMESPACE_NOT_LOADED = 0x01d,
    TOO_MANY_REPETITIONS = 0x01e,
    TRY_BLOCK_MISSING_HANDLERS = 0x01f,
    COULDNT_EXECUTE_BLOCK = 0x020,
    NEED_BRACKETS = 0x021,
    UNNEED_TO_BRACKETS = 0x022,
    WRONG_TYPE_VARIABLE = 0x023,
    COULDNT_FIND_ITEM = 0x024,
    COULDNT_DEFINE_IN_CLASS = 0x025,
    INVALID_TOKEN = 0x026,
    COULDNT_FIND_LABEL = 0x027,
    COULDNT_FIND_LABEL_IN_FUNCTION = 0x028,
    INVALID_SYNTAX = 0x029,
    FUNCTION_IS_ALREADY_DEFINED = 0x02a,
    INVALID_NUMERIC_REPRESENTATION = 0x02b,
    COULDNT_ASSIGN_THIS_PROPERTY = 0x02c,
    COULDNT_FIND_OPERATOR = 0x02e,
    CANT_ASSIGN_TO_READ_ONLY = 0x02f,
    CANT_MIX_VALUE_AND_SET_GET = 0x030,
    INDEX_OUT_OF_RANGE = 0x031,
    COULDNT_PARSE = 0x032,
    COULDNT_READ_FILE = 0x033,
    NOT_IMPLEMENTED = 0x034,
    COULDNT_CONVERT_VARIABLE = 0x035,
    UNBALANCED_CURLY_BRACES = 0x036,
    UNBALANCED_SQUARE_BLACKETS = 0x037,
    UNBALANCED_PARENTHESES = 0x038,
    UNBALANCED_QUOTES = 0x039,
    COULDNT_FIND_PACKAGE = 0x03b,
    NOT_COMPATIBLE_PACKAGES = 0x03c,
    VARIABLE_ALREADY_DEFINED = 0x03e,
    FUNCTION_NOT_GLOBAL = 0x03f,
    LIBRARY_EXCEPTION = 0x040,
    TOO_MANY_ARGUREMENTS = 0x041,
    FORBIDDEN_OPERATION = 0x042,
    ARGUMENT_MUST_BE_PASSED_WITH_KEYWORD = 0x043,
    ARGUMENT_CANT_USE_WITH_KEYWORD = 0x044,
    VARIABLE_CANT_USE_WITH_ARRAY_SUBSCRIPT = 0x045,
    INVALID_FUNCTION_SIGNATURE = 0x046,
    COULDNT_EXTRACT_BASE_CLASSES = 0x047,
    NAMESPACE_CANT_BE_NESTED = 0x048,
    COULDNT_FIND_CLASS = 0x049,
    CASE_BLOCK_MISSING_BREAK = 0x04a,
    UNKNOWN_ESCAPE_CHAR = 0x04b,
    ASSERTION_ERROR = 0x04c,
    AMBIGUOUS_IDENTIFIER = 0x04d,
    INVALID_KEYWORD_CONBINATION = 0x04e,
}

/// <summary>
/// 呼び出し履歴の1フレーム
/// </summary>
public readonly record struct StackFrame(string FunctionName, SourceSpan CallSite);

/// <summary>
/// AliceScript の実行中に発生したエラー
/// </summary>
public class AliceException : Exception
{
    public AliceException(string message, ErrorCode code = ErrorCode.USER_DEFINED, SourceSpan? span = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = (int)code;
        Span = span;
    }

    public AliceException(string message, int code, SourceSpan? span = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        Span = span;
    }

    /// <summary>エラーコード (数値)</summary>
    public int Code { get; }

    /// <summary>エラーコードの名前 (既知のコードの場合)</summary>
    public string CodeName => Enum.IsDefined(typeof(ErrorCode), Code) ? ((ErrorCode)Code).ToString() : Code.ToString();

    /// <summary>エラーが発生した位置</summary>
    public SourceSpan? Span { get; internal set; }

    /// <summary>エラー発生時の呼び出し履歴</summary>
    public IReadOnlyList<StackFrame> ScriptStackTrace { get; internal set; } = Array.Empty<StackFrame>();

    /// <summary>throw 文で投げられた値 (例外オブジェクト)</summary>
    public AliceValue? Thrown { get; internal set; }

    public string HelpUrl => "https://a.wsoft.ws/alice/exceptions/0x" + Code.ToString("x3");

    /// <summary>エラーの詳細を人が読める形式で返します</summary>
    public string Describe()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"{CodeName}(0x{Code:x3}): {Message}");
        if (Span is { } span && span.Line > 0)
        {
            sb.AppendLine();
            sb.Append($"  場所: {span}");
        }
        foreach (var frame in ScriptStackTrace.Reverse())
        {
            sb.AppendLine();
            sb.Append($"  呼び出し元: {frame.FunctionName} ({frame.CallSite})");
        }
        return sb.ToString();
    }
}

/// <summary>
/// 構文エラー
/// </summary>
public sealed class AliceSyntaxException : AliceException
{
    public AliceSyntaxException(string message, SourceSpan span, ErrorCode code = ErrorCode.INVALID_SYNTAX)
        : base(message, code, span)
    {
    }
}

/// <summary>
/// exit 関数によってスクリプトの終了が要求されたことを表します
/// </summary>
public sealed class AliceExitException : Exception
{
    public AliceExitException(int exitCode) : base($"exit({exitCode})") => ExitCode = exitCode;
    public int ExitCode { get; }
}
