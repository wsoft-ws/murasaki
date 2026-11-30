using System.Runtime.CompilerServices;
using Murasaki.Ast;

namespace Murasaki.Runtime;

/// <summary>
/// コンパイル済みの AliceScript のコードから呼び出される実行時ヘルパー
/// </summary>
/// <remarks>
/// コンパイラが生成する IL は、値の演算・名前の動的な解決・関数呼び出しなどをこのクラスのメソッドに委譲します。
/// 生成されたアセンブリから呼び出せるよう、すべて public になっています。
/// </remarks>
public static class RuntimeOps
{
    // =================================================================
    // ソースコード上の位置
    // =================================================================

    /// <summary>行と列を1つの整数にまとめます (列は 4095 までを保持します)</summary>
    public static int EncodePosition(int line, int column) => (line << 12) | Math.Clamp(column, 0, 0xFFF);

    public static SourceSpan DecodeSpan(string file, int position)
        => new(file, position >> 12, position & 0xFFF);

    // =================================================================
    // スクリプトの実行
    // =================================================================

    /// <summary>コンパイル単位 (ファイル) の実行を開始します</summary>
    public static void EnterUnit(Frame frame, int settings, string[] messages)
    {
        frame.Scope.Settings = ScriptSettings.FromFlags(settings);
        foreach (var message in messages)
        {
            frame.Interpreter.Output.WriteLine(message);
        }
    }

    // =================================================================
    // 例外
    // =================================================================

    /// <summary>
    /// 関数の本体から送出された例外に位置と呼び出し履歴を記録します (例外フィルターから呼び出されます)。
    /// AliceScript の例外に変換する必要がある場合は true を返します。
    /// </summary>
    public static bool Filter(object exception, Interpreter interpreter, string file, int position)
    {
        switch (exception)
        {
            case AliceException ae:
                Annotate(ae, interpreter, file, position);
                return false;
            case AliceExitException or OutOfMemoryException:
                return false;
            default:
                return true;
        }
    }

    private static void Annotate(AliceException ex, Interpreter interpreter, string file, int position)
    {
        if (ex.Span is null)
        {
            ex.Span = DecodeSpan(file, position);
            if (ex.ScriptStackTrace.Count == 0) ex.ScriptStackTrace = interpreter.CallStack.ToArray();
        }
    }

    /// <summary>.NET の例外を AliceScript の例外に変換します</summary>
    public static Exception Wrap(object exception, Interpreter interpreter, string file, int position)
    {
        var wrapped = Interpreter.WrapException((Exception)exception);
        Annotate(wrapped, interpreter, file, position);
        return wrapped;
    }

    /// <summary>try 文の catch 節で捕捉できる例外かどうか</summary>
    public static bool IsCatchable(object exception)
        => exception is Exception and not AliceExitException and not OutOfMemoryException;

    public static AliceException ToAliceException(object exception, Interpreter interpreter, string file, int position)
    {
        var ex = exception as AliceException ?? Interpreter.WrapException((Exception)exception);
        Annotate(ex, interpreter, file, position);
        return ex;
    }

    /// <summary>catch 節の変数に格納する例外オブジェクト</summary>
    public static AliceValue ExceptionValue(AliceException ex)
        => ex.Thrown as ExceptionObject ?? new ExceptionObject(ex.Message, ex.Code, ex.Describe());

    /// <summary>throw 文</summary>
    public static Exception Throw(Interpreter interpreter, AliceValue value, AliceValue? errorCode, string file, int position)
    {
        int? code = errorCode is not null ? ToInt(errorCode, "エラーコード") : null;
        var span = DecodeSpan(file, position);
        var stack = interpreter.CallStack.ToArray();
        return value switch
        {
            ExceptionObject eo => new AliceException(eo.Message, code ?? eo.ErrorCode, span) { Thrown = eo, ScriptStackTrace = stack },
            NumberValue n when code is null => new AliceException(string.Empty, (int)n.Value, span) { ScriptStackTrace = stack },
            _ => new AliceException(value.AsString(), code ?? (int)ErrorCode.USER_DEFINED, span) { ScriptStackTrace = stack },
        };
    }

    public static Exception RequiresFailed(string file, int position)
        => new AliceException("この呼び出しは、関数が表明した事前条件を満たしませんでした", ErrorCode.ASSERTION_ERROR, DecodeSpan(file, position));

    public static Exception EnsuresFailed(string file, int position)
        => new AliceException("この関数は、関数が表明した事後条件を満たしませんでした", ErrorCode.ASSERTION_ERROR, DecodeSpan(file, position));

    public static Exception CaseMissingBreak(bool isDefault, string file, int position)
        => new AliceException(isDefault ? "defaultブロックはbreakまたはreturnで抜ける必要があります" : "caseブロックはbreakまたはreturnで抜ける必要があります",
            ErrorCode.CASE_BLOCK_MISSING_BREAK, DecodeSpan(file, position));

    public static Exception ReturnOutsideEnsures(string file, int position)
        => new AliceException("return式はensures句の中でのみ使用できます", ErrorCode.INVALID_SYNTAX, DecodeSpan(file, position));

    public static Exception AlreadyDefined(string name)
        => new AliceException($"変数[{name}]はすでに定義されています", ErrorCode.VARIABLE_ALREADY_DEFINED);

    public static Exception NotAssignable(string file, int position)
        => new AliceException("代入式の左辺には変数、プロパティまたは配列の要素を指定する必要があります", ErrorCode.INVALID_OPERAND, DecodeSpan(file, position));

    public static Exception RefNotVariable(string file, int position)
        => new AliceException("refキーワードと共に渡すことができるのは変数のみです", ErrorCode.INVALID_ARGUMENT, DecodeSpan(file, position));

    public static Exception CannotExecute(string file, int position)
        => new AliceException("この文は実行できません", ErrorCode.COULDNT_EXECUTE_BLOCK, DecodeSpan(file, position));

    // =================================================================
    // 関数呼び出し
    // =================================================================

    /// <summary>位置引数だけの呼び出しの引数を作ります</summary>
    public static CallArguments Arguments(AliceValue[] values, Scope caller, string file, int position)
        => new(values) { CallSite = DecodeSpan(file, position), CallerScope = caller };

    public static ArgumentBuilder NewArguments() => new();

    /// <summary>値を関数として呼び出します</summary>
    public static AliceValue Invoke(Interpreter interpreter, AliceValue callee, CallArguments args)
    {
        switch (callee)
        {
            case DelegateValue d:
                return d.Invoke(interpreter, args);
            case TypeValue { Type.Class: { } cls }:
                return Instantiate(interpreter, cls, args);
            default:
                throw new AliceException($"`{AliceType.Of(callee)}`型の値は関数として呼び出すことはできません", ErrorCode.COULDNT_FIND_FUNCTION);
        }
    }

    /// <summary>ユーザー定義関数を呼び出します</summary>
    public static AliceValue CallUserFunction(Interpreter interpreter, UserFunction fn, CallArguments args)
    {
        var template = fn.Template;
        var stack = interpreter.CallStackList;
        bool hidden = template.Hidden;
        if (!hidden)
        {
            if (stack.Count >= interpreter.MaxCallDepth)
            {
                throw new AliceException($"関数の呼び出しが深すぎます (上限: {interpreter.MaxCallDepth})", ErrorCode.TOO_MANY_REPETITIONS);
            }
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                throw new AliceException("関数の呼び出しが深すぎます (スタックが不足しています)", ErrorCode.TOO_MANY_REPETITIONS);
            }
        }

        bool isInstanceCall = fn.OwnerClass is not null && args.This is ClassInstance;
        Scope scope = fn.Closure;
        if (isInstanceCall)
        {
            scope = new Scope(fn.Closure)
            {
                Instance = (ClassInstance)args.This!,
                IsInstanceBoundary = true,
                Class = fn.OwnerClass,
                // 呼び出しごとに作られるスコープのため、名前の解決結果をキャッシュしません
                // (フィールドの初期化中はフィールドが増えていくため、キャッシュすると誤った結果になります)
                NoCache = true,
            };
        }
        var frame = new Frame(interpreter, scope) { Function = fn, Arguments = args, Environments = fn.Environments };

        // 引数の束縛と戻り値の検査で発生したエラーの呼び出し履歴には、この関数を含めません
        // (例外フィルターは finally より先に実行されるため、呼び出し履歴に積んでいる間に発生したエラーにはこの関数が含まれます)
        frame.Parameters = BindParameters(interpreter, fn, args, isInstanceCall, frame);
        AliceValue result;
        if (!hidden) stack.Add(new StackFrame(fn.Name, args.CallSite));
        try
        {
            result = template.Body(frame);
        }
        finally
        {
            if (!hidden) stack.RemoveAt(stack.Count - 1);
        }
        var returnType = fn.GetReturnType(interpreter);
        if (returnType is not null)
        {
            bool ok = returnType.Kind == ValueKind.Void ? result.Kind == ValueKind.Void : returnType.Matches(result);
            if (!ok)
            {
                throw new AliceException($"関数は宣言とは異なり{AliceType.Of(result)}型を返しました", ErrorCode.TYPE_MISMATCH, template.Span);
            }
        }
        return result;
    }

    private static Variable?[] BindParameters(Interpreter interpreter, UserFunction fn, CallArguments args, bool isInstanceCall, Frame frame)
    {
        var template = fn.Template;
        var parameters = template.Parameters;
        IReadOnlyList<AliceValue> positional = args.Values;
        IReadOnlyDictionary<int, Variable>? refs = args.Refs;

        // 頻出する、単純な引数だけの関数の高速パス
        if (template.IsSimple && args.Named.Count == 0 && refs is null)
        {
            if (positional.Count > parameters.Count)
            {
                throw new AliceException($"関数 `{fn.Name}`は、{parameters.Count}個よりも多く引数を持つことができません", ErrorCode.TOO_MANY_ARGUREMENTS);
            }
            if (positional.Count < parameters.Count)
            {
                throw new AliceException($"関数 `{fn.Name}` で引数 `{parameters[positional.Count].Name}` が指定されていません。", ErrorCode.INCOMPLETE_ARGUMENTS);
            }
            var simple = new Variable?[parameters.Count];
            for (int i = 0; i < simple.Length; i++)
            {
                simple[i] = new Variable(Normalize(positional[i]));
            }
            return simple;
        }

        // 拡張メソッドとして呼び出された場合、レシーバーを this 引数の位置に挿入します
        if (!isInstanceCall && template.ThisIndex >= 0 && args.This is not null)
        {
            var list = positional.ToList();
            int at = Math.Min(template.ThisIndex, list.Count);
            list.Insert(at, args.This);
            positional = list;
            if (refs is not null)
            {
                refs = refs.ToDictionary(kv => kv.Key >= at ? kv.Key + 1 : kv.Key, kv => kv.Value);
            }
        }

        int maxPositional = parameters.Count > 0 && parameters[^1].IsParams ? int.MaxValue : parameters.Count;
        if (positional.Count > maxPositional)
        {
            throw new AliceException($"関数 `{fn.Name}`は、{parameters.Count}個よりも多く引数を持つことができません", ErrorCode.TOO_MANY_ARGUREMENTS);
        }

        foreach (var named in args.Named)
        {
            int index = -1;
            for (int i = 0; i < parameters.Count; i++)
            {
                if (string.Equals(parameters[i].Name, named.Key, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
            }
            if (index < 0)
            {
                throw new AliceException($"関数 `{fn.Name}` に引数 `{named.Key}` は存在しません", ErrorCode.INVALID_ARGUMENT_FUNCTION);
            }
            if (index < positional.Count)
            {
                throw new AliceException($"関数 `{fn.Name}` の引数 `{named.Key}` が複数回指定されています", ErrorCode.INVALID_ARGUMENT_FUNCTION);
            }
        }

        var types = fn.GetParameterTypes(interpreter);
        frame.ParameterTypes = types;
        var cells = new Variable?[parameters.Count];
        for (int i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            var type = types[i];

            if (p.IsParams)
            {
                var rest = new ArrayValue();
                for (int j = i; j < positional.Count; j++)
                {
                    if (type is not null && type.Kind != ValueKind.Array && !type.Matches(positional[j]))
                    {
                        throw new AliceException("この引数にその型を使用することはできません", ErrorCode.WRONG_TYPE_VARIABLE);
                    }
                    rest.Items.Add(positional[j]);
                }
                cells[i] = new Variable(rest);
                break;
            }

            AliceValue value;
            Variable? refSlot = null;
            if (i < positional.Count)
            {
                value = positional[i];
                refs?.TryGetValue(i, out refSlot);
            }
            else if (TryGetNamed(args, p.Name, out var namedValue))
            {
                value = namedValue;
            }
            else if (p.HasDefault)
            {
                // 既定値はコンパイル済みの関数本体で評価し、BindDefault で束縛します
                cells[i] = null;
                continue;
            }
            else
            {
                throw new AliceException($"関数 `{fn.Name}` で引数 `{p.Name}` が指定されていません。", ErrorCode.INCOMPLETE_ARGUMENTS);
            }
            cells[i] = BindValue(p, type, value, refSlot);
        }
        return cells;
    }

    private static Variable BindValue(ParameterSpec p, AliceType? type, AliceValue value, Variable? refSlot)
    {
        if (p.IsRef && refSlot is null)
        {
            throw new AliceException($"引数 `{p.Name}` は `ref` キーワードと共に渡さなければなりません。", ErrorCode.ARGUMENT_MUST_BE_PASSED_WITH_KEYWORD);
        }
        if (!p.IsRef && refSlot is not null)
        {
            throw new AliceException($"引数 `{p.Name}` は `ref` キーワードと共に使用することができません。", ErrorCode.ARGUMENT_CANT_USE_WITH_KEYWORD);
        }
        value = Normalize(value);
        if (type is not null && !type.Matches(value))
        {
            throw new AliceException($"この引数にその型を使用することはできません (引数 `{p.Name}` には `{type}` 型が必要ですが、`{AliceType.Of(value)}` 型の値が渡されました)", ErrorCode.WRONG_TYPE_VARIABLE);
        }
        return refSlot ?? new Variable(value, type is { IsAny: false } ? type : null);
    }

    /// <summary>既定値を評価した引数を束縛します</summary>
    public static Variable BindDefault(Frame frame, int index, AliceValue value)
    {
        var p = frame.Function!.Template.Parameters[index];
        var type = frame.ParameterTypes?[index];
        var slot = BindValue(p, type, value, null);
        frame.Parameters![index] = slot;
        return slot;
    }

    private static bool TryGetNamed(CallArguments args, string name, out AliceValue value)
    {
        foreach (var kv in args.Named)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        value = AliceValue.Null;
        return false;
    }

    internal static bool IsCommand(DelegateValue d)
        => d.Functions.Count == 1 && d.Functions[0] switch
        {
            BuiltinFunction bf => bf.IsCommand,
            UserFunction uf => uf.IsCommand,
            BoundMethod bm => bm.Method is UserFunction { IsCommand: true },
            _ => false,
        };

    /// <summary>識別子だけの式文 (例: exit;)。command 関数であれば引数なしで呼び出します。</summary>
    public static AliceValue IdentifierStatement(Interpreter interpreter, AliceValue value, Scope caller, string file, int position)
    {
        if (value is DelegateValue d && IsCommand(d))
        {
            return d.Invoke(interpreter, Arguments(Array.Empty<AliceValue>(), caller, file, position));
        }
        return value;
    }

    /// <summary>丸括弧なしの関数呼び出し (例: print "Hello";) の呼び出し先を確認します</summary>
    public static AliceValue CommandTarget(Variable? slot, string name)
    {
        if (slot is null || slot.Value is not DelegateValue d)
        {
            throw new AliceException($"関数[{name}]は定義されていません", ErrorCode.COULDNT_FIND_FUNCTION);
        }
        if (!IsCommand(d))
        {
            throw new AliceException($"関数[{name}]は丸括弧なしで呼び出すことはできません。関数にcommand属性を付与することを検討してください。", ErrorCode.INVALID_SYNTAX);
        }
        return d;
    }

    // =================================================================
    // 名前の解決
    // =================================================================

    /// <summary>識別子の値を取得します</summary>
    public static AliceValue LoadName(NameSite site, Interpreter interpreter, Scope scope)
    {
        var v = site.Resolve(interpreter, scope);
        if (v is not null) return v.Value;
        if (interpreter.HasNamespacePrefix(site.Name))
        {
            interpreter.Namespaces.TryGetValue(site.Name, out var ns);
            return new NamespaceValue(site.Name, ns);
        }
        throw new AliceException($"変数または関数[{site.Name}]は定義されていません", ErrorCode.COULDNT_FIND_VARIABLE);
    }

    /// <summary>
    /// メソッドの本体から、インスタンスのフィールドではない名前の値を取得します。
    /// メソッドの実行時のスコープは呼び出しごとに作られるため、その外側 (クラスを定義したスコープ) から解決してキャッシュを効かせます。
    /// </summary>
    public static AliceValue LoadNameOutsideInstance(NameSite site, Interpreter interpreter, Scope scope)
        => LoadName(site, interpreter, scope.IsInstanceBoundary ? scope.Parent! : scope);

    public static AliceValue LoadCalleeOutsideInstance(NameSite site, Interpreter interpreter, Scope scope)
        => LoadCallee(site, interpreter, scope.IsInstanceBoundary ? scope.Parent! : scope);

    /// <summary>関数呼び出しの呼び出し先を取得します</summary>
    public static AliceValue LoadCallee(NameSite site, Interpreter interpreter, Scope scope)
        => site.Resolve(interpreter, scope)?.Value
           ?? throw new AliceException($"関数[{site.Name}]は定義されていません", ErrorCode.COULDNT_FIND_FUNCTION);

    /// <summary>変数の格納場所を取得します</summary>
    public static Variable LoadVariable(NameSite site, Interpreter interpreter, Scope scope)
        => site.Resolve(interpreter, scope)
           ?? throw new AliceException($"変数[{site.Name}]は定義されていません", ErrorCode.COULDNT_FIND_VARIABLE);

    /// <summary>変数の格納場所を取得します。見つからない場合は null を返します。</summary>
    public static Variable? TryLoadVariable(NameSite site, Interpreter interpreter, Scope scope)
        => site.Resolve(interpreter, scope);

    /// <summary>メソッドを実行中のインスタンスのフィールド (またはメソッド) を検索します</summary>
    public static Variable? FindField(Scope scope, string name)
    {
        for (var s = scope; s is not null; s = s.Parent)
        {
            if (s.IsInstanceBoundary && s.Instance is not null)
            {
                return s.Instance.TryGetField(name, out var v) ? v : null;
            }
        }
        return null;
    }

    /// <summary>動的に解決される変数への単純代入</summary>
    public static void AssignName(NameSite site, Interpreter interpreter, Scope scope, AliceValue value, bool unneedVar)
    {
        var slot = site.Resolve(interpreter, scope);
        if (slot is null)
        {
            if (!unneedVar)
            {
                throw new AliceException($"変数[{site.Name}]は定義されていません", ErrorCode.COULDNT_FIND_VARIABLE);
            }
            DeclareDynamic(interpreter, scope, site.Name, new Variable(value));
            return;
        }
        slot.Assign(value);
    }

    /// <summary>修飾名 (a.b.c) の先頭の名前を解決します。見つからない場合は null を返します。</summary>
    public static AliceValue? QualifiedRoot(NameSite site, Interpreter interpreter, Scope scope)
    {
        var v = site.Resolve(interpreter, scope);
        if (v is not null) return v.Value;
        if (interpreter.HasNamespacePrefix(site.Name))
        {
            interpreter.Namespaces.TryGetValue(site.Name, out var ns);
            return new NamespaceValue(site.Name, ns);
        }
        return null;
    }

    /// <summary>修飾名の2つ目以降の名前を解決します。見つからない場合は null を返します。</summary>
    public static AliceValue? QualifiedRest(Interpreter interpreter, AliceValue? root, string[] parts)
    {
        var current = root;
        for (int i = 1; i < parts.Length && current is not null; i++)
        {
            current = current is ObjectValue obj && obj.TryGetMember(interpreter, parts[i], out var member) ? member : null;
        }
        return current;
    }

    private static AliceValue? ResolveQualified(Interpreter interpreter, IReadOnlyList<string> parts, Scope scope)
    {
        AliceValue current;
        if (scope.TryLookup(parts[0], out var v) || interpreter.TryLookupGlobal(parts[0], out v))
        {
            current = v.Value;
        }
        else if (interpreter.HasNamespacePrefix(parts[0]))
        {
            interpreter.Namespaces.TryGetValue(parts[0], out var ns);
            current = new NamespaceValue(parts[0], ns);
        }
        else
        {
            return null;
        }
        for (int i = 1; i < parts.Count; i++)
        {
            if (current is ObjectValue obj && obj.TryGetMember(interpreter, parts[i], out var member))
            {
                current = member;
            }
            else
            {
                return null;
            }
        }
        return current;
    }

    /// <summary>this</summary>
    public static AliceValue This(Scope scope)
        => scope.Instance ?? throw new AliceException("thisはクラスのメソッドの中でのみ使用できます", ErrorCode.INVALID_SYNTAX);

    // =================================================================
    // 型
    // =================================================================

    /// <summary>ソースコード上の型指定を実行時の型に解決します</summary>
    public static AliceType ResolveType(Interpreter interpreter, TypeSpec spec, Scope scope)
    {
        if (spec.IsAny) return AliceType.Any;
        if (spec.Primitive is { } kind)
        {
            return AliceType.FromKind(kind).WithNullable(spec.Nullable);
        }
        return TypeFromResolved(ResolveQualified(interpreter, spec.QualifiedName!, scope), spec);
    }

    /// <summary>組み込み型の型指定を解決します</summary>
    public static AliceType PrimitiveType(TypeSpec spec)
        => spec.IsAny ? AliceType.Any : AliceType.FromKind(spec.Primitive!.Value).WithNullable(spec.Nullable);

    /// <summary>修飾名を解決した結果から型を取り出します</summary>
    public static AliceType TypeFromResolved(AliceValue? resolved, TypeSpec spec)
    {
        if (resolved is TypeValue t)
        {
            return t.Type.WithNullable(spec.Nullable);
        }
        throw new AliceException($"型`{spec.DisplayName}`が見つかりませんでした", ErrorCode.COULDNT_FIND_CLASS);
    }

    public static AliceValue TypeValueOf(AliceType type) => new TypeValue(type);

    /// <summary>型指定を文字列に変換します (コンパイル済みコードへの埋め込み用)</summary>
    public static string EncodeType(TypeSpec spec)
    {
        if (spec.IsAny) return "A|" + spec.DisplayName;
        if (spec.Primitive is { } kind) return $"P|{(int)kind}|{(spec.Nullable ? 1 : 0)}|{spec.DisplayName}";
        return $"Q|{(spec.Nullable ? 1 : 0)}|{string.Join('.', spec.QualifiedName!)}|{spec.DisplayName}";
    }

    /// <summary><see cref="EncodeType"/> で変換した文字列から型指定を復元します</summary>
    public static TypeSpec DecodeType(string encoded)
    {
        var parts = encoded.Split('|', 4);
        return parts[0] switch
        {
            "A" => new TypeSpec { IsAny = true, Nullable = true, DisplayName = parts[1] },
            "P" => new TypeSpec { Primitive = (ValueKind)int.Parse(parts[1]), Nullable = parts[2] == "1", DisplayName = parts[3] },
            _ => new TypeSpec { Nullable = parts[1] == "1", QualifiedName = parts[2].Split('.'), DisplayName = parts[3] },
        };
    }

    /// <summary>関数の定義を作ります</summary>
    public static FunctionTemplate Template(string name, int modifiers, string? returnType, string[] parameters, CompiledBody body,
        string file, int position, bool hidden)
    {
        var ps = new ParameterSpec[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            // フラグ|名前|型
            var p = parameters[i].Split('|', 3);
            int flags = int.Parse(p[0]);
            ps[i] = new ParameterSpec
            {
                Name = p[1],
                Type = p[2].Length == 0 ? null : DecodeType(p[2]),
                IsRef = (flags & 1) != 0,
                IsParams = (flags & 2) != 0,
                IsThis = (flags & 4) != 0,
                HasDefault = (flags & 8) != 0,
            };
        }
        return new FunctionTemplate(name, (Modifiers)modifiers, returnType is null ? null : DecodeType(returnType), ps, body, DecodeSpan(file, position))
        {
            Hidden = hidden,
        };
    }

    public static AliceValue Is(AliceValue value, AliceValue type, bool negated)
    {
        bool result = type switch
        {
            TypeValue t => !value.IsNull && t.Type.Matches(value) || (value.IsNull && t.Type.Nullable && !t.Type.IsAny),
            NullValue => value.IsNull,
            _ => value.ValueEquals(type),
        };
        return AliceValue.FromBool(negated ? !result : result);
    }

    public static AliceValue As(AliceValue value, AliceValue type)
    {
        if (type is not TypeValue t)
        {
            throw new AliceException("as演算子の右辺には型を指定する必要があります", ErrorCode.INVALID_OPERAND);
        }
        return Operators.Convert(value, t.Type);
    }

    // =================================================================
    // 宣言
    // =================================================================

    public static AliceValue Normalize(AliceValue v) => v.Kind == ValueKind.Void ? AliceValue.Null : v;

    /// <summary>変数の格納場所を作ります</summary>
    public static Variable CreateSlot(int kind, AliceType? explicitType, AliceValue value, bool typeInference, bool isReadonly)
    {
        if (value.Kind == ValueKind.Void) value = AliceValue.Null;
        AliceType? declaredType = explicitType;
        if (declaredType is null && typeInference && !value.IsNull && value is not ClassInstance)
        {
            // var で宣言した変数は、初期値の型に固定されます (#type_inference)
            declaredType = AliceType.FromKind(value.Kind);
        }
        if (declaredType is not null && declaredType.IsAny) declaredType = null;
        var slot = new Variable(AliceValue.Null, declaredType);
        try
        {
            slot.AssignUnchecked(slot.Check(value));
        }
        catch (AliceException ex) when (ex.Code == (int)ErrorCode.VARIABLE_IS_NULL && kind == (int)DeclarationKind.Typed && value.IsNull)
        {
            throw new AliceException($"`{declaredType}`型の変数はnullをとりえません。null許容型(`{declaredType}?`)を使用することを検討してください", ErrorCode.VARIABLE_IS_NULL);
        }
        slot.Readonly = isReadonly;
        return slot;
    }

    /// <summary>実行時のスコープに名前を宣言します</summary>
    public static void DeclareDynamic(Interpreter interpreter, Scope scope, string name, Variable variable)
        => DeclareSymbol(interpreter, scope, name, variable, allowReplaceFunction: false);

    private static void DeclareSymbol(Interpreter interpreter, Scope scope, string name, Variable variable, bool allowReplaceFunction)
    {
        bool exists = scope.NamespaceTarget is not null
            ? scope.NamespaceTarget.Members.ContainsKey(name) || scope.IsDeclaredInChain(name)
            : scope.IsDeclaredInChain(name);
        if (exists && !allowReplaceFunction && !(interpreter.AllowRedeclaration && (scope.Parent is null || scope.NamespaceTarget is not null) && IsTopLevelDeclared(scope, name)))
        {
            throw AlreadyDefined(name);
        }
        if (scope.NamespaceTarget is not null)
        {
            scope.NamespaceTarget.Set(name, variable);
        }
        else
        {
            scope.Declare(name, variable);
        }
    }

    private static bool IsTopLevelDeclared(Scope scope, string name)
        => scope.TryGetLocal(name, out _) || (scope.NamespaceTarget?.Members.ContainsKey(name) ?? false);

    /// <summary>静的に解決されるローカル変数を宣言する前に、外側のスコープとの重複を確認します</summary>
    public static void CheckDeclarable(NameSite site, Scope scope)
    {
        if (site.IsDeclaredInChain(scope))
        {
            throw AlreadyDefined(site.Name);
        }
    }

    /// <summary>実行時のスコープに関数を定義します (関数宣言の巻き上げ)</summary>
    public static void DefineFunction(Interpreter interpreter, Scope scope, FunctionTemplate template, Variable?[][]? environments)
    {
        var fn = new UserFunction(template, scope, environments);
        if (fn.IsExtensionMethod)
        {
            interpreter.RegisterExtension(fn);
            if (fn.ExtensionOnly) return;
        }
        string name = template.Name;

        bool exists = scope.TryLookup(name, out var existing);
        bool canOverride = false;
        if (exists)
        {
            if (fn.IsOverride && (existing.IsVirtual || !scope.IsDeclaredInChain(name)))
            {
                canOverride = true;
            }
            else if (scope.IsDeclaredInChain(name) || (scope.NamespaceTarget?.Members.ContainsKey(name) ?? false))
            {
                if (!(interpreter.AllowRedeclaration && existing.IsFunction))
                {
                    throw FunctionAlreadyDefined();
                }
                canOverride = true;
            }
        }

        var slot = FunctionSlot(fn);
        DeclareSymbol(interpreter, scope, name, slot, allowReplaceFunction: canOverride);
        if (template.Modifiers.HasFlag(Modifiers.Public) && scope.NamespaceTarget is null && scope.Namespace is not null)
        {
            scope.Namespace.Set(name, slot);
        }
    }

    /// <summary>
    /// 静的に解決されるスコープに関数を定義します。定義した関数の格納場所を返します (extonly の場合は null)。
    /// </summary>
    /// <param name="existing">外側のスコープで静的に解決された、同じ名前の変数</param>
    public static Variable? DefineLocalFunction(Interpreter interpreter, Scope scope, FunctionTemplate template, Variable?[][]? environments, Variable? existing)
    {
        var fn = new UserFunction(template, scope, environments);
        if (fn.IsExtensionMethod)
        {
            interpreter.RegisterExtension(fn);
            if (fn.ExtensionOnly) return null;
        }
        string name = template.Name;
        bool declaredInChain = existing is not null;
        if (existing is null && scope.TryLookup(name, out var found))
        {
            existing = found;
            declaredInChain = scope.IsDeclaredInChain(name);
        }
        if (existing is not null)
        {
            bool canOverride = fn.IsOverride && (existing.IsVirtual || !declaredInChain);
            if (!canOverride && declaredInChain && !(interpreter.AllowRedeclaration && existing.IsFunction))
            {
                throw FunctionAlreadyDefined();
            }
        }
        var slot = FunctionSlot(fn);
        if (template.Modifiers.HasFlag(Modifiers.Public) && scope.Namespace is not null)
        {
            scope.Namespace.Set(name, slot);
        }
        return slot;
    }

    private static Exception FunctionAlreadyDefined()
        => new AliceException("指定された関数はすでに登録されていて、オーバーライド不可能です。関数にoverride属性を付与することを検討してください。", ErrorCode.FUNCTION_IS_ALREADY_DEFINED);

    private static Variable FunctionSlot(UserFunction fn)
        => new(new DelegateValue(fn)) { Readonly = true, IsFunction = true, IsVirtual = fn.IsVirtual };

    /// <summary>ラムダ式・匿名関数</summary>
    public static AliceValue Lambda(FunctionTemplate template, Scope scope, Variable?[][]? environments)
        => new DelegateValue(new UserFunction(template, scope, environments));

    /// <summary>クラスを作ります</summary>
    public static ClassDefinition CreateClass(Interpreter interpreter, Scope scope, string name, AliceValue?[] bases, string[] baseNames)
    {
        var resolved = new List<ClassDefinition>();
        for (int i = 0; i < bases.Length; i++)
        {
            if (bases[i] is not TypeValue { Type.Class: { } baseClass })
            {
                throw new AliceException($" `{name}` の基底クラス `{baseNames[i]}` が見つかりませんでした。", ErrorCode.COULDNT_FIND_CLASS);
            }
            resolved.Add(baseClass);
        }
        string fullName = scope.Namespace is not null ? scope.Namespace.Name + "." + name : name;
        return new ClassDefinition(name, fullName, resolved, scope);
    }

    public static void AddMethod(ClassDefinition cls, FunctionTemplate template, Variable?[][]? environments)
    {
        var fn = new UserFunction(template, cls.Scope, environments, cls);
        if (string.Equals(template.Name, cls.Name, StringComparison.OrdinalIgnoreCase))
        {
            cls.Constructors.Add(fn);
        }
        else
        {
            cls.Methods[template.Name] = fn;
        }
    }

    public static void SetFieldInitializer(ClassDefinition cls, FunctionTemplate template, Variable?[][]? environments, string[] readonlyFields)
    {
        cls.FieldInitializer = new UserFunction(template, cls.Scope, environments, cls);
        cls.ReadonlyFields.AddRange(readonlyFields);
    }

    public static Variable ClassSlot(ClassDefinition cls) => new(new TypeValue(cls.Type)) { Readonly = true };

    public static Variable ReadonlySlot(AliceValue value) => new(value) { Readonly = true };

    /// <summary>フィールドを初期化します (フィールドの初期化関数から呼び出されます)</summary>
    public static void InitField(Frame frame, string name, int kind, AliceType? explicitType, AliceValue value, bool typeInference)
    {
        var instance = (ClassInstance)frame.Arguments!.This!;
        // コンストラクタで代入できるよう、readonly はコンストラクタの実行後に設定します
        instance.Fields[name] = CreateSlot(kind, explicitType, value, typeInference, false);
    }

    /// <summary>クラスのインスタンスを生成します</summary>
    public static ClassInstance Instantiate(Interpreter interpreter, ClassDefinition cls, CallArguments args)
    {
        var instance = new ClassInstance(cls);
        var hierarchy = cls.Hierarchy();
        foreach (var c in hierarchy)
        {
            c.FieldInitializer?.Invoke(interpreter, CallArguments.Empty.WithThis(instance));
        }

        // 最も派生したクラスから順にコンストラクタを探します
        UserFunction? constructor = null;
        for (int i = hierarchy.Count - 1; i >= 0; i--)
        {
            var c = hierarchy[i];
            if (c.Constructors.Count == 0) continue;
            foreach (var f in c.Constructors)
            {
                if (AcceptsArgumentCount(f, args.Count))
                {
                    constructor = f;
                    break;
                }
            }
            if (constructor is null)
            {
                throw new AliceException($"クラス`{cls.Name}`には、{args.Count}個の引数を受け取るコンストラクタがありません", ErrorCode.INVALID_ARGUMENT_FUNCTION);
            }
            break;
        }
        if (constructor is null && args.Count > 0)
        {
            throw new AliceException($"クラス`{cls.Name}`には、{args.Count}個の引数を受け取るコンストラクタがありません", ErrorCode.INVALID_ARGUMENT_FUNCTION);
        }
        constructor?.Invoke(interpreter, args.WithThis(instance));

        foreach (var c in hierarchy)
        {
            foreach (var name in c.ReadonlyFields) instance.Fields[name].Readonly = true;
        }
        return instance;
    }

    private static bool AcceptsArgumentCount(UserFunction f, int count)
    {
        var ps = f.Template.Parameters;
        bool hasParams = ps.Count > 0 && ps[^1].IsParams;
        return count >= f.RequiredParameterCount && (hasParams || count <= ps.Count);
    }

    /// <summary>new 演算子</summary>
    public static AliceValue New(Interpreter interpreter, AliceValue? resolved, string typeName, CallArguments args)
        => resolved switch
        {
            TypeValue { Type.Class: { } cls } => Instantiate(interpreter, cls, args),
            TypeValue { Type.Constructor: { } ctor } => ctor.Invoke(interpreter, args),
            _ => throw new AliceException($"`{typeName}`はクラスではありません", ErrorCode.COULDNT_FIND_CLASS),
        };

    /// <summary>列挙型を作ります。values の要素が null のメンバーには、前のメンバーの次の値が割り当てられます。</summary>
    public static AliceValue CreateEnum(string name, string[] names, AliceValue?[] values, string file, int[] positions)
    {
        var list = new List<KeyValuePair<string, double>>();
        double next = 0;
        for (int i = 0; i < names.Length; i++)
        {
            double value = next;
            if (values[i] is { } v)
            {
                value = v is NumberValue n ? n.Value : throw new AliceException("列挙型のメンバーには数値を指定する必要があります", ErrorCode.TYPE_MISMATCH, DecodeSpan(file, positions[i]));
            }
            if (list.Any(x => string.Equals(x.Key, names[i], StringComparison.OrdinalIgnoreCase)))
            {
                throw new AliceException($"列挙型のメンバー[{names[i]}]はすでに定義されています", ErrorCode.VARIABLE_ALREADY_DEFINED, DecodeSpan(file, positions[i]));
            }
            list.Add(new KeyValuePair<string, double>(names[i], value));
            next = value + 1;
        }
        return new EnumValue(name, list);
    }

    // =================================================================
    // 名前空間
    // =================================================================

    public static Scope NewScope(Scope parent) => new(parent);

    public static Scope NamespaceScope(Interpreter interpreter, Scope parent, string name)
    {
        var ns = interpreter.GetOrCreateNamespace(name);
        return new Scope(parent) { NamespaceTarget = ns, Namespace = ns };
    }

    /// <summary>ファイルスコープの名前空間: 以降の宣言はこの名前空間に属します</summary>
    public static void FileNamespace(Interpreter interpreter, Scope scope, string name)
    {
        var ns = interpreter.GetOrCreateNamespace(name);
        scope.NamespaceTarget = ns;
        scope.Namespace = ns;
    }

    public static void Using(Interpreter interpreter, Scope scope, string name, bool isPublic, bool enabled)
    {
        if (!enabled)
        {
            throw new AliceException("その操作は禁止されています", ErrorCode.FORBIDDEN_OPERATION);
        }
        if (!interpreter.Namespaces.TryGetValue(name, out var ns))
        {
            throw new AliceException($"名前空間`{name}`が見つかりませんでした", ErrorCode.NAMESPACE_NOT_FOUND);
        }
        (isPublic ? scope.Root : scope).AddUsing(ns);
    }

    // =================================================================
    // ループ
    // =================================================================

    public static IEnumerator<AliceValue> Enumerate(Interpreter interpreter, AliceValue value)
        => EnumerateCore(interpreter, value).GetEnumerator();

    private static IEnumerable<AliceValue> EnumerateCore(Interpreter interpreter, AliceValue value)
    {
        switch (value)
        {
            case ArrayValue a:
                // ループ中に配列が変更されても安全なように、開始時点の要素数で回します
                int count = a.Items.Count;
                for (int i = 0; i < count && i < a.Items.Count; i++) yield return a.Items[i];
                break;
            case StringValue s:
                foreach (var r in s.Value.EnumerateRunes()) yield return new StringValue(r.ToString());
                break;
            case BytesValue b:
                foreach (var x in b.Value) yield return NumberValue.Of(x);
                break;
            case EnumValue e:
                foreach (var m in e.Members) yield return new StringValue(m.Key);
                break;
            case DelegateValue d:
                foreach (var f in d.Functions) yield return new DelegateValue(f);
                break;
            case NullValue or VoidValue:
                break;
            case ClassInstance ci when ci.Class.Methods.ContainsKey("GetEnumerator"):
                {
                    var enumerable = ci.Class.Methods["GetEnumerator"].Invoke(interpreter, CallArguments.Empty.WithThis(ci));
                    foreach (var item in EnumerateCore(interpreter, enumerable)) yield return item;
                    break;
                }
            default:
                throw new AliceException($"`{AliceType.Of(value)}`型の値はforeachでループできません", ErrorCode.INVALID_SYNTAX);
        }
    }

    public static Variable ForeachSlot(AliceValue item, AliceType? declaredType)
    {
        var slot = new Variable(AliceValue.Null, declaredType);
        slot.AssignUnchecked(slot.Check(item));
        slot.Readonly = true;
        return slot;
    }

    // =================================================================
    // 式
    // =================================================================

    public static AliceValue Interpolate(string[] parts) => new StringValue(string.Concat(parts));

    public static void ArrayAdd(ArrayValue array, AliceValue value) => array.Items.Add(Normalize(value));

    public static void ArraySpread(Interpreter interpreter, ArrayValue result, AliceValue v)
    {
        if (v is ArrayValue a)
        {
            foreach (var key in a.KeyNames.ToList())
            {
                a.TryGetByKey(key, out var kv);
                result.SetByKey(key, kv);
            }
            var keyedIndices = a.Keys?.Values.ToHashSet() ?? new HashSet<int>();
            for (int i = 0; i < a.Items.Count; i++)
            {
                if (!keyedIndices.Contains(i)) result.Items.Add(a.Items[i]);
            }
        }
        else
        {
            var e = Enumerate(interpreter, v);
            while (e.MoveNext()) result.Items.Add(e.Current);
        }
    }

    public static void ArrayKeyed(ArrayValue array, AliceValue key, AliceValue value)
        => array.SetByKey(key.AsString(), Normalize(value));

    /// <summary>連想配列のキーが未定義の識別子の場合、その名前をキーとして使用します</summary>
    public static AliceValue KeyName(AliceValue key, NameSite site, Interpreter interpreter, Scope scope)
        => key is not StringValue && site.Resolve(interpreter, scope) is null ? new StringValue(site.Name) : key;

    public static AliceValue GetMember(Interpreter interpreter, AliceValue target, string name)
    {
        switch (target)
        {
            case ObjectValue obj when obj.TryGetMember(interpreter, name, out var v):
                return v;
            case EnumValue e when e.TryGetMember(name, out double n):
                return NumberValue.Of(n);
            case ArrayValue a when a.TryGetByKey(name, out var keyed):
                return keyed;
        }
        if (interpreter.TryGetBuiltinMember(target, name, out var builtin))
        {
            return builtin.IsProperty
                ? builtin.Invoke(interpreter, CallArguments.Empty.WithThis(target))
                : new DelegateValue(new BoundMethod(builtin, target));
        }
        if (interpreter.TryGetExtension(target, name, out var ext))
        {
            return new DelegateValue(new BoundMethod(ext, target));
        }
        throw MemberNotFound(target, name);
    }

    public static void SetMember(Interpreter interpreter, AliceValue target, string name, AliceValue value)
    {
        switch (target)
        {
            case ObjectValue obj when obj.TrySetMember(interpreter, name, value):
                return;
            case ArrayValue a:
                a.SetByKey(name, value);
                return;
            case ClassInstance ci when ci.Class.Methods.ContainsKey(name):
                throw new AliceException($"メソッド`{name}`に代入することはできません", ErrorCode.CANT_ASSIGN_TO_READ_ONLY);
            default:
                if (target.IsNull)
                {
                    throw new AliceException($"nullに対してプロパティ`{name}`を設定することはできません", ErrorCode.VARIABLE_IS_NULL);
                }
                throw new AliceException($"`{AliceType.Of(target)}`型のプロパティ`{name}`に代入することはできません", ErrorCode.COULDNT_ASSIGN_THIS_PROPERTY);
        }
    }

    /// <summary>値のメソッドを呼び出します</summary>
    public static AliceValue InvokeMember(Interpreter interpreter, AliceValue target, string name, CallArguments args)
    {
        if (target is ObjectValue obj)
        {
            if (obj.TryInvokeMethod(interpreter, name, args, out var result))
            {
                return result;
            }
            if (obj.TryGetMember(interpreter, name, out var member))
            {
                return Invoke(interpreter, member, args);
            }
        }
        else if (target is ArrayValue arr && arr.TryGetByKey(name, out var keyed) && keyed is DelegateValue kd)
        {
            return kd.Invoke(interpreter, args);
        }

        if (interpreter.TryGetBuiltinMember(target, name, out var builtin))
        {
            return builtin.Invoke(interpreter, args.WithThis(target));
        }
        if (interpreter.TryGetExtension(target, name, out var ext))
        {
            return ext.Invoke(interpreter, args.WithThis(target));
        }
        throw MemberNotFound(target, name);
    }

    private static AliceException MemberNotFound(AliceValue target, string name)
    {
        if (target.IsNull)
        {
            return new AliceException($"nullに対してプロパティまたはメソッド`{name}`を使用することはできません", ErrorCode.VARIABLE_IS_NULL);
        }
        return new AliceException($"`{AliceType.Of(target)}`型には`{name}`という名前のプロパティまたはメソッドが存在しません", ErrorCode.PROPERTY_OR_METHOD_NOT_FOUND);
    }

    /// <summary>ref 引数として渡すメンバーの格納場所</summary>
    public static Variable MemberSlot(AliceValue target, string name, string file, int position)
    {
        if (target is ClassInstance ci && ci.Fields.TryGetValue(name, out var field))
        {
            return field;
        }
        throw RefNotVariable(file, position);
    }

    private static int ToInt(AliceValue value, string what)
    {
        if (value is not NumberValue n)
        {
            throw new AliceException($"{what}には数値を指定する必要があります", ErrorCode.WRONG_TYPE_VARIABLE);
        }
        if (double.IsNaN(n.Value) || n.Value > int.MaxValue || n.Value < int.MinValue)
        {
            throw new AliceException($"{what}が範囲外です", ErrorCode.NUMBER_OUT_OF_RANGE);
        }
        return (int)n.Value;
    }

    private static int NormalizeIndex(int index, int count, bool fromEnd)
        => fromEnd ? count - index : index;

    private static AliceException OutOfRange(int index, int count)
        => new($"インデックス`{index}`は範囲外です (要素数: {count})", ErrorCode.INDEX_OUT_OF_RANGE);

    public static AliceValue GetIndex(AliceValue target, AliceValue index, bool fromEnd)
    {
        switch (target)
        {
            case ArrayValue a:
                {
                    if (index is StringValue key && !fromEnd)
                    {
                        return a.TryGetByKey(key.Value, out var v) ? v : AliceValue.Null;
                    }
                    if (!fromEnd && index is NumberValue nv)
                    {
                        // 頻出する、整数のインデックスの高速パス
                        double d = nv.Value;
                        int fast = (int)d;
                        if (fast == d && (uint)fast < (uint)a.Items.Count) return a.Items[fast];
                    }
                    int i = NormalizeIndex(ToInt(index, "インデックス"), a.Count, fromEnd);
                    if (i < 0 || i >= a.Count) throw OutOfRange(i, a.Count);
                    return a.Items[i];
                }
            case StringValue s:
                {
                    int i = NormalizeIndex(ToInt(index, "インデックス"), s.Value.Length, fromEnd);
                    if (i < 0 || i >= s.Value.Length) throw OutOfRange(i, s.Value.Length);
                    return new StringValue(s.Value[i].ToString());
                }
            case BytesValue b:
                {
                    int i = NormalizeIndex(ToInt(index, "インデックス"), b.Value.Length, fromEnd);
                    if (i < 0 || i >= b.Value.Length) throw OutOfRange(i, b.Value.Length);
                    return NumberValue.Of(b.Value[i]);
                }
            case DelegateValue d:
                {
                    int i = NormalizeIndex(ToInt(index, "インデックス"), d.Functions.Count, fromEnd);
                    if (i < 0 || i >= d.Functions.Count) throw OutOfRange(i, d.Functions.Count);
                    return new DelegateValue(d.Functions[i]);
                }
            case NullValue or VoidValue:
                throw new AliceException("nullに対してインデックスを使用することはできません", ErrorCode.VARIABLE_IS_NULL);
            default:
                throw new AliceException($"`{AliceType.Of(target)}`型の値にはインデックスを使用できません", ErrorCode.VARIABLE_CANT_USE_WITH_ARRAY_SUBSCRIPT);
        }
    }

    public static void SetIndex(AliceValue target, AliceValue index, bool fromEnd, AliceValue value)
    {
        switch (target)
        {
            case ArrayValue a:
                {
                    if (a.ElementType is not null && !a.ElementType.Matches(value))
                    {
                        throw new AliceException($"`{a.ElementType}`型の配列に`{AliceType.Of(value)}`型の値を格納することはできません", ErrorCode.TYPE_MISMATCH);
                    }
                    if (index is StringValue key && !fromEnd)
                    {
                        a.SetByKey(key.Value, value);
                        return;
                    }
                    int i = NormalizeIndex(ToInt(index, "インデックス"), a.Count, fromEnd);
                    if (i < 0) throw OutOfRange(i, a.Count);
                    // Losetta と同様に、範囲外への代入では配列を拡張します
                    while (a.Items.Count <= i) a.Items.Add(AliceValue.Null);
                    a.Items[i] = value;
                    return;
                }
            case BytesValue b:
                {
                    int i = NormalizeIndex(ToInt(index, "インデックス"), b.Value.Length, fromEnd);
                    if (i < 0 || i >= b.Value.Length) throw OutOfRange(i, b.Value.Length);
                    b.Value[i] = (byte)ToInt(value, "バイト値");
                    return;
                }
            case StringValue:
                throw new AliceException("文字列の要素に代入することはできません", ErrorCode.CANT_ASSIGN_TO_READ_ONLY);
            case NullValue or VoidValue:
                throw new AliceException("nullに対してインデックスを使用することはできません", ErrorCode.VARIABLE_IS_NULL);
            default:
                throw new AliceException($"`{AliceType.Of(target)}`型の値にはインデックスを使用できません", ErrorCode.VARIABLE_CANT_USE_WITH_ARRAY_SUBSCRIPT);
        }
    }

    // =================================================================
    // 演算子
    // =================================================================

    public static AliceValue Binary(Interpreter interpreter, int op, AliceValue left, AliceValue right)
    {
        var bop = (BinaryOperator)op;
        if (left is NumberValue ln && right is NumberValue rn)
        {
            switch (bop)
            {
                case BinaryOperator.Add: return NumberValue.Of(ln.Value + rn.Value);
                case BinaryOperator.Subtract: return NumberValue.Of(ln.Value - rn.Value);
                case BinaryOperator.Multiply: return NumberValue.Of(ln.Value * rn.Value);
                case BinaryOperator.Divide: return NumberValue.Of(ln.Value / rn.Value);
                case BinaryOperator.Modulo: return NumberValue.Of(ln.Value % rn.Value);
                case BinaryOperator.Less: return AliceValue.FromBool(ln.Value < rn.Value);
                case BinaryOperator.LessEqual: return AliceValue.FromBool(ln.Value <= rn.Value);
                case BinaryOperator.Greater: return AliceValue.FromBool(ln.Value > rn.Value);
                case BinaryOperator.GreaterEqual: return AliceValue.FromBool(ln.Value >= rn.Value);
                case BinaryOperator.Equal: return AliceValue.FromBool(ln.Value == rn.Value);
                // Operators.Binary (ValueEquals) と同じく double.Equals で比較します (NaN != NaN は false)
                case BinaryOperator.NotEqual: return AliceValue.FromBool(!ln.Value.Equals(rn.Value));
            }
        }
        if (left is ClassInstance ci && TryUserOperator(interpreter, ci, bop, right, out var userResult))
        {
            return userResult;
        }
        return Operators.Binary(bop, left, right);
    }

    public static AliceValue Add(Interpreter interpreter, AliceValue left, AliceValue right)
        => left is NumberValue l && right is NumberValue r ? NumberValue.Of(l.Value + r.Value) : Binary(interpreter, (int)BinaryOperator.Add, left, right);

    public static AliceValue Subtract(Interpreter interpreter, AliceValue left, AliceValue right)
        => left is NumberValue l && right is NumberValue r ? NumberValue.Of(l.Value - r.Value) : Binary(interpreter, (int)BinaryOperator.Subtract, left, right);

    public static AliceValue Multiply(Interpreter interpreter, AliceValue left, AliceValue right)
        => left is NumberValue l && right is NumberValue r ? NumberValue.Of(l.Value * r.Value) : Binary(interpreter, (int)BinaryOperator.Multiply, left, right);

    /// <summary>条件式として使用される二項演算 (比較演算子など) の結果を真理値で返します</summary>
    public static bool BinaryCondition(Interpreter interpreter, int op, AliceValue left, AliceValue right)
    {
        if (left is NumberValue l && right is NumberValue r)
        {
            switch ((BinaryOperator)op)
            {
                case BinaryOperator.Less: return l.Value < r.Value;
                case BinaryOperator.LessEqual: return l.Value <= r.Value;
                case BinaryOperator.Greater: return l.Value > r.Value;
                case BinaryOperator.GreaterEqual: return l.Value >= r.Value;
                case BinaryOperator.Equal: return l.Value == r.Value;
                case BinaryOperator.NotEqual: return !l.Value.Equals(r.Value);
            }
        }
        return Binary(interpreter, op, left, right).AsBool();
    }

    /// <summary>演算子に対応するメソッドの名前 (operator_add など)。演算のたびに文字列を作らないよう、あらかじめ用意します。</summary>
    private static readonly string[] s_operatorMethodNames = Enum.GetValues<BinaryOperator>()
        .Select(op => "operator_" + op.ToString().ToLowerInvariant())
        .ToArray();

    // クラスで operator_add のようなメソッドが定義されていれば、演算子として使用します
    private static bool TryUserOperator(Interpreter interpreter, ClassInstance ci, BinaryOperator op, AliceValue right, out AliceValue result)
    {
        string name = s_operatorMethodNames[(int)op];
        if (ci.Class.Methods.TryGetValue(name, out var method))
        {
            result = method.Invoke(interpreter, new CallArguments(new[] { right }, ci));
            return true;
        }
        if (op is BinaryOperator.Equal or BinaryOperator.NotEqual && ci.Class.Methods.TryGetValue("Equals", out var eq))
        {
            bool equal = eq.Invoke(interpreter, new CallArguments(new[] { right }, ci)).AsBool();
            result = AliceValue.FromBool(op == BinaryOperator.Equal ? equal : !equal);
            return true;
        }
        result = AliceValue.Null;
        return false;
    }

    public static AliceValue Unary(int op, AliceValue operand) => Operators.Unary((UnaryOperator)op, operand);

    /// <summary>インクリメント・デクリメントの新しい値を計算します</summary>
    public static AliceValue Step(AliceValue current, bool increment)
    {
        if (current is not NumberValue n)
        {
            throw new AliceException($"`{AliceType.Of(current)}`型の値をインクリメント・デクリメントすることはできません", ErrorCode.INVALID_OPERAND);
        }
        return NumberValue.Of(n.Value + (increment ? 1 : -1));
    }

    public static AliceValue FromBool(bool value) => value ? AliceValue.True : AliceValue.False;

    public static NumberValue Number(double value) => NumberValue.Of(value);

    public static AliceValue Bytes(string base64) => new BytesValue(Convert.FromBase64String(base64));

    /// <summary>例外を投げます (式の途中で例外を投げるために使用します)</summary>
    public static AliceValue Fail(Exception exception) => throw exception;
}
