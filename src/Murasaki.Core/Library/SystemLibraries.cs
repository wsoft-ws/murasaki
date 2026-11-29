using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Murasaki.Runtime;

namespace Murasaki.Library;

/// <summary>
/// 名前空間に関数を登録するための補助クラス
/// </summary>
internal sealed class NamespaceBuilder
{
    private readonly AliceNamespace m_ns;

    public NamespaceBuilder(Interpreter interp, string name) => m_ns = interp.GetOrCreateNamespace(name);

    public NamespaceBuilder Fn(string name, int min, int max, NativeFunction body)
    {
        m_ns.DefineFunction(new BuiltinFunction(name, min, max, body));
        return this;
    }

    public NamespaceBuilder Num(string name, Func<double, double> f)
        => Fn(name, 1, 1, ctx => NumberValue.Of(f(ctx.Number(0))));

    public NamespaceBuilder Bool(string name, Func<double, bool> f)
        => Fn(name, 1, 1, ctx => AliceValue.FromBool(f(ctx.Number(0))));

    public NamespaceBuilder Const(string name, AliceValue value)
    {
        m_ns.Define(name, value);
        return this;
    }

    public NamespaceBuilder Action(string name, int min, int max, Action<NativeCallContext> body)
        => Fn(name, min, max, ctx => { body(ctx); return AliceValue.Void; });
}

/// <summary>
/// Alice.Math 名前空間
/// </summary>
internal static class MathLibrary
{
    public static void Register(Interpreter interp)
    {
        new NamespaceBuilder(interp, "Alice.Math")
            .Const("Math_PI", new NumberValue(Math.PI))
            .Const("Math_E", new NumberValue(Math.E))
            .Const("Math_Tau", new NumberValue(Math.Tau))
            .Fn("Math_IsPrime", 1, 1, ctx => AliceValue.FromBool(IsPrime(ctx.Number(0))))
            .Bool("Math_IsNaN", double.IsNaN)
            .Bool("Math_IsInfinity", double.IsInfinity)
            .Bool("Math_IsPositiveInfinity", double.IsPositiveInfinity)
            .Bool("Math_IsNegativeInfinity", double.IsNegativeInfinity)
            .Bool("Math_IsFinite", double.IsFinite)
            .Bool("Math_IsNormal", double.IsNormal)
            .Bool("Math_IsSubnormal", double.IsSubnormal)
            .Bool("Math_IsInteger", d => d % 1 == 0)
            .Fn("Math_Pow", 2, 2, ctx => NumberValue.Of(Math.Pow(ctx.Number(0), ctx.Number(1))))
            .Num("Math_Abs", Math.Abs)
            .Num("Math_Ceiling", Math.Ceiling)
            .Num("Math_Floor", Math.Floor)
            .Num("Math_Truncate", Math.Truncate)
            .Fn("Math_Clamp", 3, 3, ctx => NumberValue.Of(Math.Clamp(ctx.Number(0), ctx.Number(1), ctx.Number(2))))
            .Fn("Math_CopySign", 2, 2, ctx => NumberValue.Of(Math.CopySign(ctx.Number(0), ctx.Number(1))))
            .Num("Math_Exp", Math.Exp)
            .Fn("Math_FusedMultiplyAdd", 3, 3, ctx => NumberValue.Of(Math.FusedMultiplyAdd(ctx.Number(0), ctx.Number(1), ctx.Number(2))))
            .Num("Math_Sqrt", Math.Sqrt)
            .Num("Math_Cbrt", Math.Cbrt)
            .Fn("Math_Log", 1, 2, ctx => NumberValue.Of(ctx.Has(1) ? Math.Log(ctx.Number(0), ctx.Number(1)) : Math.Log(ctx.Number(0))))
            .Num("Math_Log10", Math.Log10)
            .Num("Math_Log2", Math.Log2)
            .Fn("Math_Max", 1, -1, ctx => NumberValue.Of(Numbers(ctx).Max()))
            .Fn("Math_Min", 1, -1, ctx => NumberValue.Of(Numbers(ctx).Min()))
            .Fn("Math_Factorial", 1, 1, ctx =>
            {
                double n = ctx.Number(0);
                if (n < 0 || n % 1 != 0) throw new AliceException("階乗は0以上の整数に対してのみ計算できます", ErrorCode.NUMBER_OUT_OF_RANGE);
                double result = 1;
                for (int i = 2; i <= n; i++) result *= i;
                return NumberValue.Of(result);
            })
            .Fn("Math_Round", 1, 3, ctx =>
            {
                double x = ctx.Number(0);
                int digits = ctx.Count >= 2 && ctx[1] is NumberValue ? ctx.Int(1) : 0;
                var lastArg = ctx.Count >= 2 ? ctx[ctx.Count - 1] : null;
                var mode = lastArg is BooleanValue b && b.Value ? MidpointRounding.AwayFromZero : MidpointRounding.ToEven;
                return NumberValue.Of(Math.Round(x, digits, mode));
            })
            .Num("Math_BitIncrement", Math.BitIncrement)
            .Num("Math_BitDecrement", Math.BitDecrement)
            .Num("Math_Sign", d => Math.Sign(d))
            .Num("Math_Sin", Math.Sin)
            .Num("Math_Cos", Math.Cos)
            .Num("Math_Tan", Math.Tan)
            .Num("Math_Asin", Math.Asin)
            .Num("Math_Acos", Math.Acos)
            .Num("Math_Atan", Math.Atan)
            .Fn("Math_Atan2", 2, 2, ctx => NumberValue.Of(Math.Atan2(ctx.Number(0), ctx.Number(1))))
            .Num("Math_Sinh", Math.Sinh)
            .Num("Math_Cosh", Math.Cosh)
            .Num("Math_Consh", Math.Cosh)
            .Num("Math_Tanh", Math.Tanh)
            .Num("Math_Asinh", Math.Asinh)
            .Num("Math_Acosh", Math.Acosh)
            .Num("Math_Atanh", Math.Atanh);
    }

    private static IEnumerable<double> Numbers(NativeCallContext ctx)
    {
        if (ctx.Count == 1 && ctx[0] is ArrayValue a)
        {
            return a.Items.Select(x => x is NumberValue n ? n.Value : throw new AliceException("配列に数値以外の要素が含まれています", ErrorCode.WRONG_TYPE_VARIABLE));
        }
        return Enumerable.Range(0, ctx.Count).Select(i => ctx.Number(i));
    }

    private static bool IsPrime(double x)
    {
        if (x < 2 || x % 1 != 0) return false;
        if (x == 2) return true;
        if (x % 2 == 0) return false;
        long n = (long)x;
        for (long i = 3; i * i <= n; i += 2)
        {
            if (n % i == 0) return false;
        }
        return true;
    }
}

/// <summary>
/// Alice.Console 名前空間
/// </summary>
internal static class ConsoleLibrary
{
    public static void Register(Interpreter interp)
    {
        new NamespaceBuilder(interp, "Alice.Console")
            .Action("Console_Write", 0, -1, ctx => ctx.Interpreter.Write(string.Concat(ctx.Arguments.Values.Select(v => CoreLibrary.Display(ctx.Interpreter, v)))))
            .Action("Console_WriteLine", 0, -1, ctx => ctx.Interpreter.Write(string.Concat(ctx.Arguments.Values.Select(v => CoreLibrary.Display(ctx.Interpreter, v))) + Environment.NewLine))
            .Fn("Console_ReadLine", 0, 0, ctx => ctx.Interpreter.ReadLine() is { } line ? new StringValue(line) : AliceValue.Null)
            .Fn("Console_Read", 0, 0, ctx => NumberValue.Of(ctx.Interpreter.Input.Read()))
            .Fn("Console_ReadKey", 0, 1, ctx =>
            {
                if (Console.IsInputRedirected) return new StringValue(((char)ctx.Interpreter.Input.Read()).ToString());
                return new StringValue(Console.ReadKey(ctx.Bool(0, false)).KeyChar.ToString());
            })
            .Action("Console_Clear", 0, 0, _ => { if (!Console.IsOutputRedirected) Console.Clear(); })
            .Action("Console_SetCursorPosition", 2, 2, ctx => { if (!Console.IsOutputRedirected) Console.SetCursorPosition(ctx.Int(0), ctx.Int(1)); })
            .Action("Console_ResetColor", 0, 0, _ => Console.ResetColor())
            .Action("Console_SetForegroundColor", 1, 1, ctx => Console.ForegroundColor = (ConsoleColor)ctx.Int(0))
            .Action("Console_SetBackgroundColor", 1, 1, ctx => Console.BackgroundColor = (ConsoleColor)ctx.Int(0))
            .Action("Console_SetTitle", 1, 1, ctx => { if (OperatingSystem.IsWindows()) Console.Title = ctx.String(0); })
            .Action("Console_Beep", 0, 2, _ => Console.Beep())
            .Fn("Console_WindowWidth", 0, 0, _ => NumberValue.Of(Console.IsOutputRedirected ? 0 : Console.WindowWidth))
            .Fn("Console_WindowHeight", 0, 0, _ => NumberValue.Of(Console.IsOutputRedirected ? 0 : Console.WindowHeight));
    }
}

/// <summary>
/// Alice.Random 名前空間
/// </summary>
internal static class RandomLibrary
{
    public static void Register(Interpreter interp)
    {
        static AliceValue RandInt(NativeCallContext ctx) => NumberValue.Of(ctx.Count switch
        {
            0 => Random.Shared.Next(),
            1 => Random.Shared.Next(ctx.Int(0)),
            _ => Random.Shared.Next(ctx.Int(0), ctx.Int(1)),
        });
        static AliceValue RandBytes(NativeCallContext ctx)
        {
            var bytes = new byte[ctx.Int(0)];
            Random.Shared.NextBytes(bytes);
            return new BytesValue(bytes);
        }

        new NamespaceBuilder(interp, "Alice.Random")
            .Fn("Rand", 0, 2, RandInt)
            .Fn("Random_Int", 0, 2, RandInt)
            .Fn("Rand_Double", 0, 0, _ => NumberValue.Of(Random.Shared.NextDouble()))
            .Fn("Rand_Bytes", 1, 1, RandBytes)
            .Fn("Random_Bytes", 1, 1, RandBytes)
            .Fn("Guid_New_Text", 0, 0, _ => new StringValue(Guid.NewGuid().ToString()))
            .Fn("Guid_New_Bytes", 0, 0, _ => new BytesValue(Guid.NewGuid().ToByteArray()));
    }
}

/// <summary>
/// Alice.Regex 名前空間と、文字列の正規表現メソッド
/// </summary>
internal static class RegexLibrary
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static void Register(Interpreter interp)
    {
        new NamespaceBuilder(interp, "Alice.Regex")
            .Fn("Regex_Escape", 1, 1, ctx => new StringValue(Regex.Escape(ctx.String(0))))
            .Fn("Regex_IsMatch", 2, 2, ctx => AliceValue.FromBool(Regex.IsMatch(ctx.String(0), ctx.String(1), RegexOptions.None, Timeout)))
            .Fn("Regex_Match", 2, 2, ctx => new StringValue(Regex.Match(ctx.String(0), ctx.String(1), RegexOptions.None, Timeout).Value))
            .Fn("Regex_Matches", 2, 2, ctx => StandardLibrary.ToArray(Regex.Matches(ctx.String(0), ctx.String(1), RegexOptions.None, Timeout).Select(m => m.Value)))
            .Fn("Regex_Replace", 3, 3, ctx => new StringValue(Regex.Replace(ctx.String(0), ctx.String(1), ctx.String(2), RegexOptions.None, Timeout)))
            .Fn("Regex_Split", 2, 2, ctx => StandardLibrary.ToArray(Regex.Split(ctx.String(0), ctx.String(1), RegexOptions.None, Timeout)))
            .Fn("Regex_FromWildCard", 1, 1, ctx => new StringValue(FromWildCard(ctx.String(0))));

        void S(BuiltinFunction f) => interp.RegisterMember(ValueKind.String, f);
        static string Str(NativeCallContext ctx) => ((StringValue)ctx.This).Value;
        S(StandardLibrary.Fn("IsMatch", 1, 1, ctx => AliceValue.FromBool(Regex.IsMatch(Str(ctx), ctx.String(0), RegexOptions.None, Timeout))));
        S(StandardLibrary.Fn("Matches", 1, 1, ctx => StandardLibrary.ToArray(Regex.Matches(Str(ctx), ctx.String(0), RegexOptions.None, Timeout).Select(m => m.Value))));
        S(StandardLibrary.Fn("Like", 1, 1, ctx => AliceValue.FromBool(Regex.IsMatch(Str(ctx), FromWildCard(ctx.String(0)), RegexOptions.None, Timeout))));
        S(StandardLibrary.Fn("ReplaceAll", 2, 2, ctx => new StringValue(Regex.Replace(Str(ctx), ctx.String(0), ctx.String(1), RegexOptions.None, Timeout))));
        S(StandardLibrary.Fn("ReplaceFirst", 2, 2, ctx => new StringValue(new Regex(ctx.String(0), RegexOptions.None, Timeout).Replace(Str(ctx), ctx.String(1), 1))));
    }

    private static string FromWildCard(string wildCard)
        => "^" + Regex.Escape(wildCard).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
}

/// <summary>
/// Alice.Diagnostics 名前空間
/// </summary>
internal static class DiagnosticsLibrary
{
    private static int s_indent;

    public static void Register(Interpreter interp)
    {
        static string Text(NativeCallContext ctx, int start)
        {
            if (ctx.Count <= start) return string.Empty;
            string first = CoreLibrary.Display(ctx.Interpreter, ctx[start]);
            return ctx.Count == start + 1 ? first : StandardLibrary.Format(first, ctx.Rest(start + 1));
        }
        static void DebugWrite(NativeCallContext ctx, string text)
        {
            var writer = ctx.Interpreter.ErrorOutput;
            writer.Write(new string(' ', s_indent * 4) + text);
            writer.Flush();
        }

        new NamespaceBuilder(interp, "Alice.Diagnostics")
            .Action("Assert", 1, 2, ctx =>
            {
                if (!ctx[0].AsBool())
                {
                    throw new AliceException(ctx.Has(1) ? ctx.String(1) : "アサーションに失敗しました", ErrorCode.ASSERTION_ERROR);
                }
            })
            .Action("AssertEqual", 2, 3, ctx =>
            {
                if (!ctx[0].ValueEquals(ctx[1]))
                {
                    string detail = $"期待値: {ctx[0].AsString()}, 実際の値: {ctx[1].AsString()}";
                    throw new AliceException(ctx.Has(2) ? ctx.String(2) + " (" + detail + ")" : "値が一致しません (" + detail + ")", ErrorCode.ASSERTION_ERROR);
                }
            })
            .Action("Debug_Indent", 0, 0, _ => s_indent++)
            .Action("Debug_Unindent", 0, 0, _ => s_indent = Math.Max(0, s_indent - 1))
            .Action("Debug_Print", 0, -1, ctx => DebugWrite(ctx, Text(ctx, 0) + Environment.NewLine))
            .Action("Debug_Write", 0, -1, ctx => DebugWrite(ctx, Text(ctx, 0)))
            .Action("Debug_PrintIf", 1, -1, ctx => { if (ctx[0].AsBool()) DebugWrite(ctx, Text(ctx, 1) + Environment.NewLine); })
            .Action("Debug_WriteIf", 1, -1, ctx => { if (ctx[0].AsBool()) DebugWrite(ctx, Text(ctx, 1)); })
            .Fn("Stopwatch_Timestamp", 0, 0, _ => NumberValue.Of(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency));
    }
}

/// <summary>
/// Alice.IO 名前空間 (ファイル・ディレクトリ・パス)
/// </summary>
internal static class IOLibrary
{
    private static Encoding GetEncoding(NativeCallContext ctx, int index)
        => !ctx.Has(index) ? new UTF8Encoding(false)
            : ctx[index] is NumberValue ? Encoding.GetEncoding(ctx.Int(index))
            : Encoding.GetEncoding(ctx.String(index));

    public static void Register(Interpreter interp)
    {
        new NamespaceBuilder(interp, "Alice.IO")
            .Fn("File_Read_Text", 1, 2, ctx => new StringValue(File.ReadAllText(ctx.String(0), GetEncoding(ctx, 1))))
            .Fn("File_Read_Lines", 1, 2, ctx => StandardLibrary.ToArray(File.ReadAllLines(ctx.String(0), GetEncoding(ctx, 1))))
            .Fn("File_Read_Data", 1, 1, ctx => new BytesValue(File.ReadAllBytes(ctx.String(0))))
            .Fn("File_Read_CodePage", 2, 2, ctx => new StringValue(File.ReadAllText(ctx.String(0), Encoding.GetEncoding(ctx.Int(1)))))
            .Fn("File_Read_CharCode", 2, 2, ctx => new StringValue(File.ReadAllText(ctx.String(0), Encoding.GetEncoding(ctx.String(1)))))
            .Action("File_Write_Text", 2, 3, ctx => File.WriteAllText(ctx.String(0), ctx[1].AsString(), GetEncoding(ctx, 2)))
            .Action("File_Append_Text", 2, 3, ctx => File.AppendAllText(ctx.String(0), ctx[1].AsString(), GetEncoding(ctx, 2)))
            .Action("File_Write_Data", 2, 2, ctx => File.WriteAllBytes(ctx.String(0), ctx.Bytes(1)))
            .Fn("File_Exists", 1, 1, ctx => AliceValue.FromBool(File.Exists(ctx.String(0))))
            .Action("File_Delete", 1, 1, ctx => File.Delete(ctx.String(0)))
            .Action("File_Copy", 2, 3, ctx => File.Copy(ctx.String(0), ctx.String(1), ctx.Bool(2, false)))
            .Action("File_Move", 2, 3, ctx => File.Move(ctx.String(0), ctx.String(1), ctx.Bool(2, false)))
            .Action("File_Replace", 3, 3, ctx => File.Replace(ctx.String(0), ctx.String(1), ctx.StringOrNull(2)))
            .Fn("File_Size", 1, 1, ctx => NumberValue.Of(new FileInfo(ctx.String(0)).Length))
            .Fn("Directory_Current", 0, 1, ctx =>
            {
                if (ctx.Has(0)) Directory.SetCurrentDirectory(ctx.String(0));
                return new StringValue(Directory.GetCurrentDirectory());
            })
            .Fn("Directory_Exists", 1, 1, ctx => AliceValue.FromBool(Directory.Exists(ctx.String(0))))
            .Action("Directory_Create", 1, 1, ctx => Directory.CreateDirectory(ctx.String(0)))
            .Action("Directory_Delete", 1, 2, ctx => Directory.Delete(ctx.String(0), ctx.Bool(1, true)))
            .Action("Directory_Move", 2, 2, ctx => Directory.Move(ctx.String(0), ctx.String(1)))
            .Action("Directory_Copy", 2, 3, ctx => CopyDirectory(ctx.String(0), ctx.String(1), ctx.Bool(2, true)))
            .Fn("Directory_GetFiles", 1, 3, ctx => StandardLibrary.ToArray(Directory.GetFiles(ctx.String(0), ctx.String(1, "*"),
                ctx.Bool(2, false) ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)))
            .Fn("Directory_GetDirectories", 1, 3, ctx => StandardLibrary.ToArray(Directory.GetDirectories(ctx.String(0), ctx.String(1, "*"),
                ctx.Bool(2, false) ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)))
            .Fn("Directory_GetRoot", 1, 1, ctx => new StringValue(Directory.GetDirectoryRoot(ctx.String(0))))
            .Fn("Directory_GetLogicalDrives", 0, 0, _ => StandardLibrary.ToArray(Directory.GetLogicalDrives()))
            .Fn("Path_Combine", 1, -1, ctx => new StringValue(Path.Combine(Enumerable.Range(0, ctx.Count).Select(i => ctx.String(i)).ToArray())))
            .Fn("Path_Join", 1, -1, ctx => new StringValue(Path.Join(Enumerable.Range(0, ctx.Count).Select(i => ctx.String(i)).ToArray())))
            .Fn("Path_ChangeExtension", 2, 2, ctx => new StringValue(Path.ChangeExtension(ctx.String(0), ctx.StringOrNull(1)) ?? string.Empty))
            .Fn("Path_ChageExtension", 2, 2, ctx => new StringValue(Path.ChangeExtension(ctx.String(0), ctx.StringOrNull(1)) ?? string.Empty))
            .Fn("Path_Get_DirectoryName", 1, 1, ctx => new StringValue(Path.GetDirectoryName(ctx.String(0)) ?? string.Empty))
            .Fn("Path_Get_Extension", 1, 1, ctx => new StringValue(Path.GetExtension(ctx.String(0))))
            .Fn("Path_Get_FileName", 1, 1, ctx => new StringValue(Path.GetFileName(ctx.String(0))))
            .Fn("Path_Get_FileNameWithoutExtension", 1, 1, ctx => new StringValue(Path.GetFileNameWithoutExtension(ctx.String(0))))
            .Fn("Path_Get_FullPath", 1, 1, ctx => new StringValue(Path.GetFullPath(ctx.String(0))))
            .Fn("Path_Get_PathRoot", 1, 1, ctx => new StringValue(Path.GetPathRoot(ctx.String(0)) ?? string.Empty))
            .Fn("Path_Get_RandomFileName", 0, 0, _ => new StringValue(Path.GetRandomFileName()))
            .Fn("Path_Get_RelativePath", 2, 2, ctx => new StringValue(Path.GetRelativePath(ctx.String(0), ctx.String(1))))
            .Fn("Path_Get_TempFileName", 0, 0, _ => new StringValue(Path.GetTempFileName()))
            .Fn("Path_Get_TempPath", 0, 0, _ => new StringValue(Path.GetTempPath()))
            .Fn("Path_Has_Extension", 1, 1, ctx => AliceValue.FromBool(Path.HasExtension(ctx.String(0))))
            .Fn("Path_IsPathFullyQualified", 1, 1, ctx => AliceValue.FromBool(Path.IsPathFullyQualified(ctx.String(0))))
            .Fn("Path_IsPathRooted", 1, 1, ctx => AliceValue.FromBool(Path.IsPathRooted(ctx.String(0))))
            .Fn("Path_EndsInDirectorySeparator", 1, 1, ctx => AliceValue.FromBool(Path.EndsInDirectorySeparator(ctx.String(0))))
            .Fn("Path_TrimEndingDirectorySeparator", 1, 1, ctx => new StringValue(Path.TrimEndingDirectorySeparator(ctx.String(0))));
    }

    private static void CopyDirectory(string source, string dest, bool recursive)
    {
        var dir = new DirectoryInfo(source);
        if (!dir.Exists) throw new DirectoryNotFoundException($"ディレクトリ`{source}`が見つかりませんでした");
        Directory.CreateDirectory(dest);
        foreach (var file in dir.GetFiles())
        {
            file.CopyTo(Path.Combine(dest, file.Name), true);
        }
        if (!recursive) return;
        foreach (var sub in dir.GetDirectories())
        {
            CopyDirectory(sub.FullName, Path.Combine(dest, sub.Name), true);
        }
    }
}

/// <summary>
/// Alice.Environment 名前空間
/// </summary>
internal static class EnvironmentLibrary
{
    public static void Register(Interpreter interp)
    {
        new NamespaceBuilder(interp, "Alice.Environment")
            .Fn("Env_CommandLineArgs", 0, 0, ctx => StandardLibrary.ToArray(ctx.Interpreter.ScriptArguments))
            .Fn("Env_CommandLine", 0, 0, _ => new StringValue(Environment.CommandLine))
            .Fn("Env_Get_EnvironmentVariable", 1, 1, ctx => Environment.GetEnvironmentVariable(ctx.String(0)) is { } v ? new StringValue(v) : AliceValue.Null)
            .Action("Env_Set_EnvironmentVariable", 2, 2, ctx => Environment.SetEnvironmentVariable(ctx.String(0), ctx.StringOrNull(1)))
            .Fn("Env_Expand_EnvironmentVariables", 1, 1, ctx => new StringValue(Environment.ExpandEnvironmentVariables(ctx.String(0))))
            .Fn("Env_Exit", 0, 1, ctx => throw new AliceExitException(ctx.Int(0, 0)))
            .Fn("Env_Is64BitOperatingSystem", 0, 0, _ => AliceValue.FromBool(Environment.Is64BitOperatingSystem))
            .Fn("Env_Is64BitProcess", 0, 0, _ => AliceValue.FromBool(Environment.Is64BitProcess))
            .Fn("Env_MachineName", 0, 0, _ => new StringValue(Environment.MachineName))
            .Fn("Env_UserName", 0, 0, _ => new StringValue(Environment.UserName))
            .Fn("Env_NewLine", 0, 0, _ => new StringValue(Environment.NewLine))
            .Fn("Env_OS_Platform", 0, 0, _ => new StringValue(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "OSX" : OperatingSystem.IsLinux() ? "Linux" : RuntimeInformation.OSDescription))
            .Fn("Env_OS_Version", 0, 0, _ => new StringValue(Environment.OSVersion.VersionString))
            .Fn("Env_ProcessId", 0, 0, _ => NumberValue.Of(Environment.ProcessId))
            .Fn("Env_ProcessPath", 0, 0, _ => new StringValue(Environment.ProcessPath ?? string.Empty))
            .Fn("Env_ProcessorCount", 0, 0, _ => NumberValue.Of(Environment.ProcessorCount))
            .Fn("Env_SystemPageSize", 0, 0, _ => NumberValue.Of(Environment.SystemPageSize))
            .Fn("Env_SystemDirectory", 0, 0, _ => new StringValue(Environment.SystemDirectory))
            .Fn("Env_TickCount", 0, 0, _ => NumberValue.Of(Environment.TickCount))
            .Fn("Env_TickCount64", 0, 0, _ => NumberValue.Of(Environment.TickCount64))
            .Fn("Env_UserInteractive", 0, 0, _ => AliceValue.FromBool(Environment.UserInteractive))
            .Fn("Env_WorkingSet", 0, 0, _ => NumberValue.Of(Environment.WorkingSet))
            .Fn("Env_Current", 0, 0, _ => new StringValue(Environment.CurrentDirectory))
            .Fn("Env_Clr_Version", 0, 0, _ => new StringValue(Environment.Version.ToString()))
            .Fn("Env_Impl_Name", 0, 0, _ => new StringValue(Interpreter.ImplementationName))
            .Fn("Env_Impl_Version", 0, 0, _ => new StringValue(Interpreter.ImplementationVersion.ToString()))
            .Fn("Env_Impl_Architecture", 0, 0, _ => new StringValue(RuntimeInformation.ProcessArchitecture.ToString()))
            .Fn("Env_Impl_Location", 0, 0, _ => new StringValue(AppContext.BaseDirectory))
            .Fn("Env_Impl_Target", 0, 0, _ => new StringValue(RuntimeInformation.FrameworkDescription))
            .Fn("Env_Lang_Name", 0, 0, _ => new StringValue("AliceScript"))
            .Fn("Env_Lang_Version", 0, 0, _ => new StringValue(Interpreter.LanguageVersion.ToString()));
    }
}

/// <summary>
/// AliceScript の値と CLR の値の相互変換
/// </summary>
public static class Interop
{
    public static object? ToClr(AliceValue value, Type type)
    {
        if (type == typeof(AliceValue) || type == typeof(object) && value is ObjectValue) return value;
        if (value.IsNull) return type.IsValueType ? Activator.CreateInstance(type) : null;
        if (type == typeof(string)) return value.AsString();
        if (type == typeof(bool)) return value.AsBool();
        if (type == typeof(double)) return value is NumberValue n ? n.Value : Convert.ToDouble(value.AsString(), System.Globalization.CultureInfo.InvariantCulture);
        if (type.IsPrimitive || type == typeof(decimal))
        {
            double d = value is NumberValue nn ? nn.Value : value.AsBool() ? 1 : 0;
            return Convert.ChangeType(d, type, System.Globalization.CultureInfo.InvariantCulture);
        }
        if (type == typeof(byte[]) && value is BytesValue b) return b.Value;
        if (type.IsArray && value is ArrayValue a)
        {
            var elementType = type.GetElementType()!;
            var arr = Array.CreateInstance(elementType, a.Count);
            for (int i = 0; i < a.Count; i++) arr.SetValue(ToClr(a.Items[i], elementType), i);
            return arr;
        }
        if (type == typeof(object))
        {
            return value switch
            {
                NumberValue n2 => n2.Value,
                StringValue s => s.Value,
                BooleanValue bo => bo.Value,
                BytesValue by => by.Value,
                ArrayValue ar => ar.Items.Select(i => ToClr(i, typeof(object))).ToArray(),
                _ => value,
            };
        }
        throw new AliceException($"`{AliceType.Of(value)}`型の値を`{type.Name}`型に変換できません", ErrorCode.COULDNT_CONVERT_VARIABLE);
    }
}
