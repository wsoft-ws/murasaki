using System.Text;
using Murasaki.Ast;
using Murasaki.Compiler;
using Murasaki.Library;
using Murasaki.Parsing;
using Murasaki.Runtime;

namespace Murasaki;

/// <summary>
/// murasaki の AliceScript 処理系。
/// スクリプトは .NET の IL にコンパイルしてから実行します。
/// </summary>
/// <example>
/// <code>
/// var interpreter = new Interpreter();
/// interpreter.Execute("print(\"Hello, World!\");");
/// </code>
/// </example>
public sealed class Interpreter
{
    /// <summary>実装の名前</summary>
    public const string ImplementationName = "murasaki";

    /// <summary>この処理系が実装する AliceScript の言語バージョン</summary>
    public static readonly Version LanguageVersion = new(3, 0);

    /// <summary>この処理系のバージョン</summary>
    public static Version ImplementationVersion => typeof(Interpreter).Assembly.GetName().Version ?? new Version(0, 1);

    [ThreadStatic]
    private static Interpreter? t_current;

    /// <summary>現在のスレッドで実行中のインタプリタ</summary>
    public static Interpreter? Current => t_current;

    public Interpreter() : this(new InterpreterOptions()) { }

    public Interpreter(InterpreterOptions options)
    {
        Options = options;
        Output = options.Output ?? Console.Out;
        ErrorOutput = options.ErrorOutput ?? Console.Error;
        Input = options.Input ?? Console.In;
        GlobalNamespace = GetOrCreateNamespace("Alice");
        GlobalScope = new Scope(null, new ScriptSettings());
        GlobalScope.AddUsing(GlobalNamespace);
        StandardLibrary.Register(this);
    }

    public InterpreterOptions Options { get; }

    /// <summary>print などの出力先</summary>
    public TextWriter Output { get; set; }

    /// <summary>エラーの出力先</summary>
    public TextWriter ErrorOutput { get; set; }

    /// <summary>read などの入力元</summary>
    public TextReader Input { get; set; }

    /// <summary>スクリプトに渡されたコマンドライン引数</summary>
    public IReadOnlyList<string> ScriptArguments { get; set; } = Array.Empty<string>();

    internal List<StackFrame> CallStackList { get; } = new();

    /// <summary>実行中の AliceScript の関数の呼び出し履歴</summary>
    public IReadOnlyList<StackFrame> CallStack => CallStackList;

    /// <summary>関数呼び出しの深さの上限</summary>
    public int MaxCallDepth { get; set; } = 2000;

    /// <summary>グローバルスコープ</summary>
    public Scope GlobalScope { get; }

    /// <summary>Alice 名前空間 (常に参照可能な組み込み関数の名前空間)</summary>
    public AliceNamespace GlobalNamespace { get; }

    /// <summary>登録されているすべての名前空間</summary>
    public Dictionary<string, AliceNamespace> Namespaces { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>トップレベルでの変数・関数の再定義を許可するかどうか (REPL 用)</summary>
    public bool AllowRedeclaration { get; set; }

    private readonly Dictionary<ValueKind, Dictionary<string, BuiltinFunction>> m_members = new();
    private readonly Dictionary<string, BuiltinFunction> m_commonMembers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<UserFunction>> m_extensions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> m_imported = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> m_namespacePrefixes = new(StringComparer.OrdinalIgnoreCase);

    // =================================================================
    // 実行
    // =================================================================

    /// <summary>ソースコードをコンパイルして実行します</summary>
    /// <param name="code">AliceScript のソースコード</param>
    /// <param name="fileName">エラーメッセージに表示するファイル名</param>
    /// <returns>最後に評価した式の値、または return で返された値</returns>
    public AliceValue Execute(string code, string fileName = "")
    {
        var parsed = ScriptParser.Parse(code, fileName, GlobalScope.Settings);
        return Run(parsed, GlobalScope);
    }

    /// <summary>ファイルを読み込み、コンパイルして実行します</summary>
    public AliceValue ExecuteFile(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string code = ReadSource(fullPath);
        m_imported.Add(fullPath);
        var parsed = ScriptParser.Parse(code, Path.GetFileName(fullPath), GlobalScope.Settings);
        var previous = GlobalScope.File;
        GlobalScope.File = fullPath;
        try
        {
            return Run(parsed, GlobalScope);
        }
        finally
        {
            GlobalScope.File = previous;
        }
    }

    /// <summary>式を評価して値を返します</summary>
    public AliceValue Evaluate(string expression)
    {
        var expr = ScriptParser.ParseExpression(expression, string.Empty, 1, 0);
        var parsed = new ParsedScript
        {
            FileName = string.Empty,
            Statements = new Statement[] { new ReturnStatement { Value = expr, Span = expr.Span } },
            Settings = GlobalScope.Settings.Clone(),
            Messages = Array.Empty<string>(),
        };
        var previous = GlobalScope.Settings;
        try
        {
            return Run(parsed, GlobalScope);
        }
        finally
        {
            GlobalScope.Settings = previous;
        }
    }

    /// <summary>
    /// コンパイル済みのスクリプトを実行します (コンパイルして保存したスクリプトから使用されます)
    /// </summary>
    /// <param name="body">スクリプトのトップレベル</param>
    /// <param name="sourcePath">コンパイル元のスクリプトのファイルの場所 (include の基準になります)</param>
    public AliceValue RunCompiled(CompiledBody body, string? sourcePath = null)
    {
        var previous = GlobalScope.File;
        if (!string.IsNullOrEmpty(sourcePath))
        {
            string fullPath = Path.GetFullPath(sourcePath);
            GlobalScope.File = fullPath;
            m_imported.Add(fullPath);
        }
        try
        {
            return WithCurrent(() => body(new Frame(this, GlobalScope)));
        }
        finally
        {
            GlobalScope.File = previous;
        }
    }

    /// <summary>AliceScript で定義された関数を呼び出します</summary>
    public AliceValue Call(string functionName, params object?[] args)
    {
        if (!GlobalScope.TryLookup(functionName, out var v) && !TryLookupGlobal(functionName, out v))
        {
            throw new AliceException($"関数[{functionName}]は定義されていません", ErrorCode.COULDNT_FIND_FUNCTION);
        }
        if (v.Value is not DelegateValue d)
        {
            throw new AliceException($"[{functionName}]は関数ではありません", ErrorCode.COULDNT_FIND_FUNCTION);
        }
        var values = args.Select(AliceValue.From).ToArray();
        return WithCurrent(() => d.Invoke(this, new CallArguments(values)));
    }

    /// <summary>
    /// スクリプトを解析した後、コンパイルする前に呼び出されます (include したファイルを含みます)。
    /// 静的検証などに使用できます。
    /// </summary>
    public Action<ParsedScript>? ScriptParsed { get; set; }

    /// <summary>スクリプトを IL にコンパイルし、指定したスコープで実行します</summary>
    private AliceValue Run(ParsedScript parsed, Scope scope)
    {
        ScriptParsed?.Invoke(parsed);
        var body = WithCurrent(() => ScriptCompiler.Compile(parsed));
        return WithCurrent(() => body(new Frame(this, scope)));
    }

    private T WithCurrent<T>(Func<T> func)
    {
        var previous = t_current;
        t_current = this;
        try
        {
            return func();
        }
        catch (Exception ex) when (ex is not AliceException and not AliceExitException and not OutOfMemoryException)
        {
            throw WrapException(ex);
        }
        finally
        {
            t_current = previous;
        }
    }

    internal static AliceException WrapException(Exception ex) => ex switch
    {
        AliceException ae => ae,
        FileNotFoundException or DirectoryNotFoundException => new AliceException(ex.Message, ErrorCode.FILE_NOT_FOUND, null, ex),
        IOException or UnauthorizedAccessException => new AliceException(ex.Message, ErrorCode.COULDNT_READ_FILE, null, ex),
        ArgumentOutOfRangeException or IndexOutOfRangeException => new AliceException(ex.Message, ErrorCode.INDEX_OUT_OF_RANGE, null, ex),
        FormatException or InvalidCastException => new AliceException(ex.Message, ErrorCode.COULDNT_CONVERT_VARIABLE, null, ex),
        ArgumentException => new AliceException(ex.Message, ErrorCode.INVALID_ARGUMENT, null, ex),
        InsufficientExecutionStackException => new AliceException("関数の呼び出しが深すぎます (スタックが不足しています)", ErrorCode.TOO_MANY_REPETITIONS, null, ex),
        _ => new AliceException(ex.Message, ErrorCode.LIBRARY_EXCEPTION, null, ex),
    };

    /// <summary>スクリプトのファイルを読み込みます (BOM がなければ UTF-8 として読み込みます)</summary>
    public static string ReadSource(string path)
    {
        if (!File.Exists(path))
        {
            throw new AliceException($"ファイル`{path}`が見つかりませんでした", ErrorCode.FILE_NOT_FOUND);
        }
        var bytes = File.ReadAllBytes(path);
        // BOM を判定し、なければ UTF-8 として読み込みます
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 別のファイルを読み込んで実行します (include / import 関数の実装)
    /// </summary>
    internal AliceValue IncludeFile(string path, Scope? callerScope, bool onlyOnce)
    {
        var settings = callerScope?.Settings ?? GlobalScope.Settings;
        if (onlyOnce ? !settings.EnableImport : !settings.EnableInclude)
        {
            throw new AliceException("その操作は禁止されています", ErrorCode.FORBIDDEN_OPERATION);
        }
        string baseDir = callerScope is not null && !string.IsNullOrEmpty(callerScope.Root.File)
            ? Path.GetDirectoryName(callerScope.Root.File) ?? Directory.GetCurrentDirectory()
            : Directory.GetCurrentDirectory();
        string fullPath = Path.GetFullPath(Path.Combine(baseDir, path));
        if (onlyOnce && !m_imported.Add(fullPath))
        {
            return AliceValue.Void;
        }
        string code = ReadSource(fullPath);
        var parsed = ScriptParser.Parse(code, Path.GetFileName(fullPath), settings);
        ScriptParsed?.Invoke(parsed);
        var body = ScriptCompiler.Compile(parsed);
        var root = GlobalScope;
        var previousFile = root.File;
        var previousSettings = root.Settings;
        root.File = fullPath;
        try
        {
            return body(new Frame(this, root));
        }
        finally
        {
            root.File = previousFile;
            root.Settings = previousSettings;
        }
    }

    // =================================================================
    // 名前空間・組み込み関数の登録
    // =================================================================

    /// <summary>名前空間を取得します。存在しない場合は作成します。</summary>
    public AliceNamespace GetOrCreateNamespace(string name)
    {
        if (!Namespaces.TryGetValue(name, out var ns))
        {
            ns = new AliceNamespace(name);
            Namespaces[name] = ns;
            var parts = name.Split('.');
            for (int i = 1; i <= parts.Length; i++)
            {
                m_namespacePrefixes.Add(string.Join('.', parts.Take(i)));
            }
        }
        return ns;
    }

    /// <summary>指定された名前が名前空間 (またはその親) の名前かどうか</summary>
    public bool HasNamespacePrefix(string name) => m_namespacePrefixes.Contains(name);

    /// <summary>Alice 名前空間から名前を検索します</summary>
    public bool TryLookupGlobal(string name, out Variable variable)
        => GlobalNamespace.Members.TryGetValue(name, out variable!);

    /// <summary>グローバルな関数を登録します</summary>
    public void RegisterFunction(string name, int minArgs, int maxArgs, NativeFunction body, bool isCommand = false, string? nameSpace = null)
    {
        var ns = nameSpace is null ? GlobalNamespace : GetOrCreateNamespace(nameSpace);
        ns.DefineFunction(new BuiltinFunction(name, minArgs, maxArgs, body, isCommand));
    }

    /// <summary>C# の関数をグローバルな関数として登録します</summary>
    public void RegisterFunction(string name, Delegate function, string? nameSpace = null)
    {
        var parameters = function.Method.GetParameters();
        int min = parameters.Count(p => !p.HasDefaultValue);
        RegisterFunction(name, min, parameters.Length, ctx =>
        {
            var args = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                args[i] = i < ctx.Count ? Interop.ToClr(ctx[i], parameters[i].ParameterType) : parameters[i].DefaultValue;
            }
            return AliceValue.From(function.DynamicInvoke(args));
        }, false, nameSpace);
    }

    /// <summary>グローバルな定数を登録します</summary>
    public void RegisterConstant(string name, AliceValue value, string? nameSpace = null)
    {
        var ns = nameSpace is null ? GlobalNamespace : GetOrCreateNamespace(nameSpace);
        ns.Define(name, value);
    }

    /// <summary>指定した種類の値に組み込みのメソッド・プロパティを登録します</summary>
    public void RegisterMember(ValueKind kind, BuiltinFunction member)
    {
        if (!m_members.TryGetValue(kind, out var dict))
        {
            dict = new Dictionary<string, BuiltinFunction>(StringComparer.OrdinalIgnoreCase);
            m_members[kind] = dict;
        }
        dict[member.Name] = member;
    }

    /// <summary>すべての値に共通する組み込みのメソッド・プロパティを登録します</summary>
    public void RegisterCommonMember(BuiltinFunction member) => m_commonMembers[member.Name] = member;

    internal bool TryGetBuiltinMember(AliceValue target, string name, out BuiltinFunction member)
    {
        var kind = target.Kind == ValueKind.Void ? ValueKind.Null : target.Kind;
        if (m_members.TryGetValue(kind, out var dict) && dict.TryGetValue(name, out member!))
        {
            return true;
        }
        return m_commonMembers.TryGetValue(name, out member!);
    }

    internal void RegisterExtension(UserFunction fn)
    {
        if (!m_extensions.TryGetValue(fn.Name, out var list))
        {
            list = new List<UserFunction>();
            m_extensions[fn.Name] = list;
        }
        list.RemoveAll(f => SameReceiverType(f, fn));
        list.Add(fn);
    }

    private static bool SameReceiverType(UserFunction a, UserFunction b)
        => a.Template.Parameters[a.ThisIndex].Type?.DisplayName == b.Template.Parameters[b.ThisIndex].Type?.DisplayName;

    internal bool TryGetExtension(AliceValue target, string name, out UserFunction function)
    {
        if (m_extensions.TryGetValue(name, out var list))
        {
            // 型の一致するものを優先します
            UserFunction? fallback = null;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var fn = list[i];
                var p = fn.Template.Parameters[fn.ThisIndex];
                if (p.Type is null)
                {
                    fallback ??= fn;
                    continue;
                }
                if (RuntimeOps.ResolveType(this, p.Type, fn.Closure).Matches(target))
                {
                    function = fn;
                    return true;
                }
            }
            if (fallback is not null)
            {
                function = fallback;
                return true;
            }
        }
        function = null!;
        return false;
    }

    // =================================================================
    // 入出力
    // =================================================================

    /// <summary>出力先に文字列を書き込みます</summary>
    public void Write(string text)
    {
        Output.Write(text);
        if (Options.AutoFlush) Output.Flush();
    }

    /// <summary>入力元から1行読み込みます</summary>
    public string? ReadLine() => Input.ReadLine();
}

/// <summary>
/// インタプリタの設定
/// </summary>
public sealed class InterpreterOptions
{
    public TextWriter? Output { get; init; }
    public TextWriter? ErrorOutput { get; init; }
    public TextReader? Input { get; init; }
    /// <summary>書き込みのたびに出力をフラッシュするかどうか</summary>
    public bool AutoFlush { get; init; } = true;
    /// <summary>ファイル・環境変数・プロセスにアクセスする API を有効にするかどうか</summary>
    public bool EnableSystemApis { get; init; } = true;
}
