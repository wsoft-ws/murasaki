using System.Text;
using Murasaki.Ast;
using Murasaki.Runtime;

namespace Murasaki.Parsing;

/// <summary>
/// 前処理の結果
/// </summary>
public sealed class PreprocessResult
{
    public required string Source { get; init; }
    public required ScriptSettings Settings { get; init; }
    public required IReadOnlySet<string> Defines { get; init; }
    /// <summary>#print で出力されたメッセージ</summary>
    public required IReadOnlyList<string> Messages { get; init; }
}

/// <summary>
/// 前処理指令 (#define, #if, #unneed_var など) を処理します。
/// 指令の行は空行に置き換えられるため、行番号は変わりません。
/// </summary>
public static class Preprocessor
{
    public static PreprocessResult Process(string source, string fileName, ScriptSettings? baseSettings = null, IEnumerable<string>? predefined = null)
    {
        var settings = baseSettings?.Clone() ?? new ScriptSettings();
        var defines = new HashSet<string>(predefined ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var messages = new List<string>();
        var output = new StringBuilder(source.Length);

        // 条件付きコンパイルの状態 (入れ子に対応)
        var conditions = new Stack<(bool Active, bool Taken)>();
        bool IsActive() => conditions.All(c => c.Active);

        var lines = source.Split('\n');
        bool inBlockComment = false;
        for (int lineNo = 0; lineNo < lines.Length; lineNo++)
        {
            string raw = lines[lineNo];
            string line = raw.TrimEnd('\r');
            string trimmed = line.TrimStart();
            bool isLast = lineNo == lines.Length - 1;

            // シバン (#!/usr/bin/env murasaki) は無視します
            bool isDirective = !inBlockComment && trimmed.StartsWith('#') && !(lineNo == 0 && trimmed.StartsWith("#!"));
            if (lineNo == 0 && trimmed.StartsWith("#!"))
            {
                AppendLine(output, string.Empty, isLast);
                continue;
            }

            if (!isDirective)
            {
                UpdateCommentState(line, ref inBlockComment);
                AppendLine(output, IsActive() ? line : string.Empty, isLast);
                continue;
            }

            var span = new SourceSpan(fileName, lineNo + 1, line.Length - trimmed.Length + 1);
            string body = trimmed.Substring(1).Trim();
            int commentIndex = body.IndexOf("//", StringComparison.Ordinal);
            if (commentIndex >= 0) body = body.Substring(0, commentIndex).Trim();
            int sep = body.IndexOfAny(new[] { ' ', '\t' });
            string command = (sep < 0 ? body : body.Substring(0, sep)).ToLowerInvariant();
            string arg = sep < 0 ? string.Empty : body.Substring(sep + 1).Trim();
            string replacement = string.Empty;

            switch (command)
            {
                case "if":
                    {
                        bool cond = EvaluateCondition(arg, defines);
                        bool active = IsActive() && cond;
                        conditions.Push((active, cond));
                        break;
                    }
                case "elif":
                    {
                        if (conditions.Count == 0) throw new AliceSyntaxException("#elif に対応する #if がありません", span);
                        var (_, taken) = conditions.Pop();
                        bool cond = !taken && EvaluateCondition(arg, defines);
                        conditions.Push((cond && IsActive(), taken || cond));
                        break;
                    }
                case "else":
                    {
                        if (conditions.Count == 0) throw new AliceSyntaxException("#else に対応する #if がありません", span);
                        var (_, taken) = conditions.Pop();
                        conditions.Push((!taken && IsActive(), true));
                        break;
                    }
                case "endif":
                    {
                        if (conditions.Count == 0) throw new AliceSyntaxException("#endif に対応する #if がありません", span);
                        conditions.Pop();
                        break;
                    }
                default:
                    if (IsActive())
                    {
                        replacement = HandleDirective(command, arg, span, settings, defines, messages);
                    }
                    break;
            }
            AppendLine(output, replacement, isLast);
        }

        if (conditions.Count > 0)
        {
            throw new AliceSyntaxException("#if に対応する #endif がありません", new SourceSpan(fileName, lines.Length, 1));
        }

        return new PreprocessResult
        {
            Source = output.ToString(),
            Settings = settings,
            Defines = defines,
            Messages = messages,
        };
    }

    private static void AppendLine(StringBuilder sb, string line, bool isLast)
    {
        sb.Append(line);
        if (!isLast) sb.Append('\n');
    }

    // 複数行コメントの中にある '#' を指令と誤認しないよう、コメントの状態を追跡します
    private static void UpdateCommentState(string line, ref bool inBlockComment)
    {
        bool inString = false;
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            char next = i + 1 < line.Length ? line[i + 1] : '\0';
            if (inBlockComment)
            {
                if (c == '*' && next == '/') { inBlockComment = false; i++; }
                continue;
            }
            if (inString)
            {
                if (c == '\\') { i++; continue; }
                if (c == quote) inString = false;
                continue;
            }
            if (c == '"' || c == '\'') { inString = true; quote = c; continue; }
            if (c == '/' && next == '/') return;
            if (c == '/' && next == '*') { inBlockComment = true; i++; }
        }
    }

    private static bool EvaluateCondition(string arg, HashSet<string> defines)
    {
        // 単純な式 (!SYMBOL, A && B, A || B) に対応します
        arg = arg.Trim();
        if (arg.Contains("||"))
        {
            return arg.Split("||").Any(a => EvaluateCondition(a, defines));
        }
        if (arg.Contains("&&"))
        {
            return arg.Split("&&").All(a => EvaluateCondition(a, defines));
        }
        if (arg.StartsWith('!'))
        {
            return !EvaluateCondition(arg.Substring(1), defines);
        }
        if (arg.StartsWith('(') && arg.EndsWith(')'))
        {
            return EvaluateCondition(arg[1..^1], defines);
        }
        return arg.ToLowerInvariant() switch
        {
            "true" => true,
            "false" => false,
            _ => defines.Contains(arg),
        };
    }

    private static string HandleDirective(string command, string arg, SourceSpan span, ScriptSettings settings, HashSet<string> defines, List<string> messages)
    {
        bool Flag()
        {
            switch (arg.ToLowerInvariant())
            {
                case "":
                case "true":
                case "enable":
                case "on":
                    return true;
                case "false":
                case "disable":
                case "off":
                    return false;
                default:
                    throw new AliceSyntaxException($"前処理指令 #{command} の引数 `{arg}` は無効です。enable または disable を指定してください", span);
            }
        }

        switch (command)
        {
            case "define":
                defines.Add(arg);
                return string.Empty;
            case "undef":
                defines.Remove(arg);
                return string.Empty;
            case "error":
                throw new AliceException(arg, ErrorCode.USER_DEFINED, span);
            case "warning":
            case "print":
                messages.Add(arg);
                return string.Empty;
            case "unneed_var":
                settings.UnneedVarKeyword = Flag();
                return string.Empty;
            case "type_inference":
                settings.TypeInference = Flag();
                return string.Empty;
            case "fall_through":
                settings.FallThrough = Flag();
                return string.Empty;
            case "check_break_when_case":
                settings.CheckBreakWhenEndCaseBlock = Flag();
                return string.Empty;
            case "enable_using":
                settings.EnableUsing = Flag();
                return string.Empty;
            case "enable_import":
                settings.EnableImport = Flag();
                return string.Empty;
            case "enable_include":
                settings.EnableInclude = Flag();
                return string.Empty;
            case "nullable":
                settings.Nullable = Flag();
                return string.Empty;
            case "include":
                // include 関数の呼び出しに置き換えます
                return $"include({QuoteIfNeeded(arg)});";
            case "region":
            case "endregion":
            case "pragma":
            case "line":
            case "follow_include":
            case "deny_to_toplevel_script":
            case "reset_defines":
                if (command == "reset_defines") defines.Clear();
                return string.Empty;
            default:
                throw new AliceSyntaxException($"前処理指令 #{command} は定義されていません", span);
        }
    }

    private static string QuoteIfNeeded(string arg)
    {
        arg = arg.Trim();
        if (arg.Length >= 2 && (arg[0] == '"' || arg[0] == '\'') && arg[^1] == arg[0])
        {
            return arg;
        }
        return "\"" + arg.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
