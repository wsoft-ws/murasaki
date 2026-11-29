using System.Runtime.CompilerServices;
using System.Text;
using Murasaki.Ast;

namespace Murasaki.Runtime;

/// <summary>
/// 文の実行結果
/// </summary>
internal enum Completion
{
    Normal,
    Break,
    Continue,
    Return,
}

/// <summary>
/// 名前空間への参照 (Alice.IO.file_exists のような修飾名の解決に使用)
/// </summary>
public sealed class NamespaceValue : ObjectValue
{
    public NamespaceValue(string fullName, AliceNamespace? ns)
    {
        FullName = fullName;
        Namespace = ns;
    }

    public string FullName { get; }
    public AliceNamespace? Namespace { get; }
    public override string TypeName => "namespace " + FullName;

    public override bool TryGetMember(Interpreter interpreter, string name, out AliceValue value)
    {
        if (Namespace is not null && Namespace.Members.TryGetValue(name, out var v))
        {
            value = v.Value;
            return true;
        }
        string child = FullName + "." + name;
        if (interpreter.HasNamespacePrefix(child))
        {
            interpreter.Namespaces.TryGetValue(child, out var ns);
            value = new NamespaceValue(child, ns);
            return true;
        }
        value = AliceValue.Null;
        return false;
    }

    public override bool TrySetMember(Interpreter interpreter, string name, AliceValue value)
    {
        if (Namespace is not null && Namespace.Members.TryGetValue(name, out var v))
        {
            v.Assign(value);
            return true;
        }
        return false;
    }

    public override string AsString() => FullName;
}

/// <summary>
/// 抽象構文木を直接たどって AliceScript を実行する評価器
/// </summary>
public sealed class Evaluator
{
    public Evaluator(Interpreter interpreter) => m_interp = interpreter;

    private readonly Interpreter m_interp;
    private AliceValue m_returnValue = AliceValue.Void;
    private readonly List<StackFrame> m_callStack = new();

    /// <summary>関数呼び出しの深さの上限</summary>
    public int MaxCallDepth { get; set; } = 2000;

    public IReadOnlyList<StackFrame> CallStack => m_callStack;

    // =================================================================
    // プログラム
    // =================================================================

    /// <summary>文の並びを実行し、最後に評価した式の値 (または return の値) を返します</summary>
    public AliceValue ExecuteProgram(IReadOnlyList<Statement> statements, Scope scope)
    {
        m_lastValue = AliceValue.Void;
        var completion = ExecuteStatements(statements, scope);
        if (completion == Completion.Return)
        {
            var v = m_returnValue;
            m_returnValue = AliceValue.Void;
            return v;
        }
        return m_lastValue;
    }

    private AliceValue m_lastValue = AliceValue.Void;

    private Completion ExecuteStatements(IReadOnlyList<Statement> statements, Scope scope)
    {
        // 関数宣言は先に定義しておきます (巻き上げ)
        for (int i = 0; i < statements.Count; i++)
        {
            if (statements[i] is FunctionDeclaration fd)
            {
                WithSpan(fd.Span, () => DefineFunction(fd.Function, scope));
            }
        }
        for (int i = 0; i < statements.Count; i++)
        {
            var c = Execute(statements[i], scope);
            if (c != Completion.Normal) return c;
        }
        return Completion.Normal;
    }

    private static void WithSpan(SourceSpan span, Action action)
    {
        try
        {
            action();
        }
        catch (AliceException ex) when (ex.Span is null)
        {
            ex.Span = span;
            throw;
        }
    }

    private Completion ExecuteBlock(BlockStatement block, Scope parent)
        => ExecuteStatements(block.Statements, new Scope(parent));

    /// <summary>if や while の本文を実行します (本文は常に新しいスコープで実行されます)</summary>
    private Completion ExecuteBody(Statement body, Scope parent)
        => body is BlockStatement b ? ExecuteBlock(b, parent) : Execute(body, new Scope(parent));

    // =================================================================
    // 文
    // =================================================================

    private Completion Execute(Statement statement, Scope scope)
    {
        try
        {
            return ExecuteCore(statement, scope);
        }
        catch (AliceException ex) when (ex.Span is null)
        {
            ex.Span = statement.Span;
            if (ex.ScriptStackTrace.Count == 0) ex.ScriptStackTrace = m_callStack.ToArray();
            throw;
        }
    }

    private Completion ExecuteCore(Statement statement, Scope scope)
    {
        switch (statement)
        {
            case ExpressionStatement es:
                {
                    // 丸括弧のないコマンド呼び出し (例: exit;)
                    if (es.Expression is IdentifierExpression id && scope.TryLookup(id.Name, out var v)
                        && v.Value is DelegateValue d && IsCommand(d))
                    {
                        m_lastValue = InvokeValue(d, new CallArguments(Array.Empty<AliceValue>()) { CallSite = es.Span, CallerScope = scope }, es.Span);
                        return Completion.Normal;
                    }
                    m_lastValue = Evaluate(es.Expression, scope);
                    return Completion.Normal;
                }
            case VariableDeclaration vd:
                DeclareVariables(vd, scope);
                m_lastValue = AliceValue.Void;
                return Completion.Normal;
            case BlockStatement b:
                return ExecuteBlock(b, scope);
            case IfStatement ifs:
                foreach (var branch in ifs.Branches)
                {
                    if (Evaluate(branch.Condition, scope).AsBool())
                    {
                        return ExecuteBody(branch.Body, scope);
                    }
                }
                return ifs.Else is not null ? ExecuteBody(ifs.Else, scope) : Completion.Normal;
            case WhileStatement ws:
                while (Evaluate(ws.Condition, scope).AsBool())
                {
                    var c = ExecuteBody(ws.Body, scope);
                    if (c == Completion.Break) break;
                    if (c == Completion.Return) return c;
                }
                return Completion.Normal;
            case DoWhileStatement dw:
                do
                {
                    var c = ExecuteBody(dw.Body, scope);
                    if (c == Completion.Break) break;
                    if (c == Completion.Return) return c;
                }
                while (Evaluate(dw.Condition, scope).AsBool());
                return Completion.Normal;
            case ForStatement fs:
                return ExecuteFor(fs, scope);
            case ForeachStatement fe:
                return ExecuteForeach(fe, scope);
            case SwitchStatement ss:
                return ExecuteSwitch(ss, scope);
            case TryStatement ts:
                return ExecuteTry(ts, scope);
            case ReturnStatement rs:
                m_returnValue = rs.Value is null ? AliceValue.Void : Evaluate(rs.Value, scope);
                return Completion.Return;
            case BreakStatement:
                return Completion.Break;
            case ContinueStatement:
                return Completion.Continue;
            case ThrowStatement th:
                throw CreateThrow(th, scope);
            case FunctionDeclaration:
                // ExecuteStatements で定義済み
                return Completion.Normal;
            case ClassDeclaration cd:
                DefineClass(cd, scope);
                return Completion.Normal;
            case EnumDeclaration ed:
                DefineEnum(ed, scope);
                return Completion.Normal;
            case NamespaceDeclaration nd:
                return ExecuteNamespace(nd, scope);
            case UsingStatement us:
                ExecuteUsing(us, scope);
                return Completion.Normal;
            case CommandStatement cs:
                ExecuteCommand(cs, scope);
                return Completion.Normal;
            case EmptyStatement:
                return Completion.Normal;
            default:
                throw new AliceException("この文は実行できません", ErrorCode.COULDNT_EXECUTE_BLOCK);
        }
    }

    private static bool IsCommand(DelegateValue d)
        => d.Functions.Count == 1 && d.Functions[0] switch
        {
            BuiltinFunction bf => bf.IsCommand,
            UserFunction uf => uf.IsCommand,
            BoundMethod bm => bm.Method is UserFunction { IsCommand: true },
            _ => false,
        };

    private void ExecuteCommand(CommandStatement cs, Scope scope)
    {
        if (!scope.TryLookup(cs.Name, out var v) || v.Value is not DelegateValue d)
        {
            throw new AliceException($"関数[{cs.Name}]は定義されていません", ErrorCode.COULDNT_FIND_FUNCTION);
        }
        if (!IsCommand(d))
        {
            throw new AliceException($"関数[{cs.Name}]は丸括弧なしで呼び出すことはできません。関数にcommand属性を付与することを検討してください。", ErrorCode.INVALID_SYNTAX);
        }
        m_lastValue = InvokeValue(d, EvaluateArguments(cs.Arguments, scope, cs.Span), cs.Span);
    }

    private Completion ExecuteFor(ForStatement fs, Scope scope)
    {
        var loopScope = new Scope(scope);
        if (fs.InitDeclaration is not null)
        {
            DeclareVariables(fs.InitDeclaration, loopScope);
        }
        foreach (var e in fs.InitExpressions)
        {
            Evaluate(e, loopScope);
        }
        while (fs.Condition is null || Evaluate(fs.Condition, loopScope).AsBool())
        {
            var c = ExecuteBody(fs.Body, loopScope);
            if (c == Completion.Break) break;
            if (c == Completion.Return) return c;
            foreach (var u in fs.Update)
            {
                Evaluate(u, loopScope);
            }
        }
        return Completion.Normal;
    }

    private IEnumerable<AliceValue> Enumerate(AliceValue value)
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
                    var enumerable = ci.Class.Methods["GetEnumerator"].Invoke(m_interp, CallArguments.Empty.WithThis(ci));
                    foreach (var item in Enumerate(enumerable)) yield return item;
                    break;
                }
            default:
                throw new AliceException($"`{AliceType.Of(value)}`型の値はforeachでループできません", ErrorCode.INVALID_SYNTAX);
        }
    }

    private Completion ExecuteForeach(ForeachStatement fe, Scope scope)
    {
        var iterable = Evaluate(fe.Iterable, scope);
        AliceType? declaredType = fe.Type is not null ? ResolveType(fe.Type, scope) : null;
        foreach (var item in Enumerate(iterable))
        {
            var iterScope = new Scope(scope);
            var slot = new Variable(AliceValue.Null, declaredType);
            slot.AssignUnchecked(slot.Check(item));
            slot.Readonly = true;
            iterScope.Declare(fe.Variable, slot);
            var c = fe.Body is BlockStatement b ? ExecuteStatements(b.Statements, iterScope) : Execute(fe.Body, iterScope);
            if (c == Completion.Break) break;
            if (c == Completion.Return) return c;
        }
        return Completion.Normal;
    }

    private Completion ExecuteSwitch(SwitchStatement ss, Scope scope)
    {
        var value = Evaluate(ss.Value, scope);
        int start = -1;
        int defaultIndex = -1;
        for (int i = 0; i < ss.Sections.Count && start < 0; i++)
        {
            foreach (var label in ss.Sections[i].Labels)
            {
                if (label is null)
                {
                    defaultIndex = i;
                    continue;
                }
                if (value.ValueEquals(Evaluate(label, scope)))
                {
                    start = i;
                    break;
                }
            }
        }
        if (start < 0) start = defaultIndex;
        if (start < 0) return Completion.Normal;

        var settings = scope.Settings;
        var sectionScope = new Scope(scope);
        for (int i = start; i < ss.Sections.Count; i++)
        {
            var section = ss.Sections[i];
            var c = ExecuteStatements(section.Body, sectionScope);
            if (c == Completion.Break) return Completion.Normal;
            if (c != Completion.Normal) return c;
            if (settings.FallThrough) continue;
            if (settings.CheckBreakWhenEndCaseBlock)
            {
                bool isDefault = section.Labels.Any(l => l is null);
                throw new AliceException(isDefault ? "defaultブロックはbreakまたはreturnで抜ける必要があります" : "caseブロックはbreakまたはreturnで抜ける必要があります",
                    ErrorCode.CASE_BLOCK_MISSING_BREAK, section.Span);
            }
            return Completion.Normal;
        }
        return Completion.Normal;
    }

    private Completion ExecuteTry(TryStatement ts, Scope scope)
    {
        int stackDepth = m_callStack.Count;
        try
        {
            return ExecuteBlock(ts.Body, scope);
        }
        catch (Exception raw) when (ts.Catches.Count > 0 && raw is not AliceExitException && raw is not OutOfMemoryException)
        {
            // 呼び出し履歴を try の時点まで戻します
            if (m_callStack.Count > stackDepth) m_callStack.RemoveRange(stackDepth, m_callStack.Count - stackDepth);
            var ex = raw as AliceException ?? Interpreter.WrapException(raw);
            var exceptionValue = ex.Thrown as ExceptionObject ?? new ExceptionObject(ex.Message, ex.Code, ex.Describe());
            foreach (var clause in ts.Catches)
            {
                var catchScope = new Scope(scope);
                if (clause.Variable is not null)
                {
                    catchScope.Declare(clause.Variable, new Variable(exceptionValue));
                }
                if (clause.Filter is not null && !Evaluate(clause.Filter, catchScope).AsBool())
                {
                    continue;
                }
                return ExecuteStatements(clause.Body.Statements, catchScope);
            }
            if (ReferenceEquals(ex, raw)) throw;
            throw ex;
        }
        finally
        {
            if (ts.Finally is not null)
            {
                ExecuteBlock(ts.Finally, scope);
            }
        }
    }

    private AliceException CreateThrow(ThrowStatement th, Scope scope)
    {
        var value = Evaluate(th.Value, scope);
        int? code = th.ErrorCode is not null ? ToInt(Evaluate(th.ErrorCode, scope), "エラーコード") : null;
        switch (value)
        {
            case ExceptionObject eo:
                return new AliceException(eo.Message, code ?? eo.ErrorCode, th.Span) { Thrown = eo, ScriptStackTrace = m_callStack.ToArray() };
            case NumberValue n when code is null:
                return new AliceException(string.Empty, (int)n.Value, th.Span) { ScriptStackTrace = m_callStack.ToArray() };
            default:
                return new AliceException(value.AsString(), code ?? (int)ErrorCode.USER_DEFINED, th.Span) { ScriptStackTrace = m_callStack.ToArray() };
        }
    }

    private Completion ExecuteNamespace(NamespaceDeclaration nd, Scope scope)
    {
        string name = string.Join('.', nd.Name);
        var ns = m_interp.GetOrCreateNamespace(name);
        if (nd.Body is null)
        {
            // ファイルスコープの名前空間: 以降の宣言はこの名前空間に属します
            scope.NamespaceTarget = ns;
            scope.Namespace = ns;
            return Completion.Normal;
        }
        var nsScope = new Scope(scope) { NamespaceTarget = ns, Namespace = ns };
        return ExecuteStatements(nd.Body.Statements, nsScope);
    }

    private void ExecuteUsing(UsingStatement us, Scope scope)
    {
        if (!scope.Settings.EnableUsing)
        {
            throw new AliceException("その操作は禁止されています", ErrorCode.FORBIDDEN_OPERATION);
        }
        string name = string.Join('.', us.Name);
        if (!m_interp.Namespaces.TryGetValue(name, out var ns))
        {
            throw new AliceException($"名前空間`{name}`が見つかりませんでした", ErrorCode.NAMESPACE_NOT_FOUND);
        }
        (us.IsPublic ? scope.Root : scope).AddUsing(ns);
    }

    // =================================================================
    // 宣言
    // =================================================================

    private void DeclareSymbol(Scope scope, string name, Variable variable, bool allowReplaceFunction = false)
    {
        bool exists = scope.NamespaceTarget is not null
            ? scope.NamespaceTarget.Members.ContainsKey(name) || scope.IsDeclaredInChain(name)
            : scope.IsDeclaredInChain(name);
        if (exists && !allowReplaceFunction && !(m_interp.AllowRedeclaration && (scope.Parent is null || scope.NamespaceTarget is not null) && IsTopLevelDeclared(scope, name)))
        {
            throw new AliceException($"変数[{name}]はすでに定義されています", ErrorCode.VARIABLE_ALREADY_DEFINED);
        }
        if (scope.NamespaceTarget is not null)
        {
            scope.NamespaceTarget.Members[name] = variable;
        }
        else
        {
            scope.Declare(name, variable);
        }
    }

    private static bool IsTopLevelDeclared(Scope scope, string name)
        => scope.TryGetLocal(name, out _) || (scope.NamespaceTarget?.Members.ContainsKey(name) ?? false);

    private void DeclareVariables(VariableDeclaration vd, Scope scope)
    {
        bool isReadonly = vd.Modifiers.HasFlag(Modifiers.Readonly) || vd.Kind == DeclarationKind.Const;
        AliceType? explicitType = vd.Type is not null ? ResolveType(vd.Type, scope) : null;
        foreach (var d in vd.Declarators)
        {
            var value = d.Initializer is null ? AliceValue.Null : Evaluate(d.Initializer, scope);
            if (value.Kind == ValueKind.Void) value = AliceValue.Null;
            var slot = CreateSlot(vd.Kind, explicitType, value, scope.Settings, isReadonly);
            DeclareSymbol(scope, d.Name, slot);
        }
    }

    private static Variable CreateSlot(DeclarationKind kind, AliceType? explicitType, AliceValue value, ScriptSettings settings, bool isReadonly)
    {
        AliceType? declaredType = explicitType;
        if (declaredType is null && settings.TypeInference && !value.IsNull && value is not ClassInstance)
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
        catch (AliceException ex) when (ex.Code == (int)ErrorCode.VARIABLE_IS_NULL && kind == DeclarationKind.Typed && value.IsNull)
        {
            throw new AliceException($"`{declaredType}`型の変数はnullをとりえません。null許容型(`{declaredType}?`)を使用することを検討してください", ErrorCode.VARIABLE_IS_NULL);
        }
        slot.Readonly = isReadonly;
        return slot;
    }

    internal UserFunction DefineFunction(FunctionInfo info, Scope scope)
    {
        var fn = new UserFunction(info, scope);
        if (fn.IsExtensionMethod)
        {
            m_interp.RegisterExtension(fn);
            if (fn.ExtensionOnly) return fn;
        }

        bool exists = scope.TryLookup(info.Name, out var existing);
        bool canOverride = false;
        if (exists)
        {
            if (fn.IsOverride && (existing.IsVirtual || !scope.IsDeclaredInChain(info.Name)))
            {
                canOverride = true;
            }
            else if (scope.IsDeclaredInChain(info.Name) || (scope.NamespaceTarget?.Members.ContainsKey(info.Name) ?? false))
            {
                if (!(m_interp.AllowRedeclaration && existing.IsFunction))
                {
                    throw new AliceException("指定された関数はすでに登録されていて、オーバーライド不可能です。関数にoverride属性を付与することを検討してください。", ErrorCode.FUNCTION_IS_ALREADY_DEFINED);
                }
                canOverride = true;
            }
        }

        var slot = new Variable(new DelegateValue(fn)) { Readonly = true, IsFunction = true, IsVirtual = fn.IsVirtual };
        DeclareSymbol(scope, info.Name, slot, allowReplaceFunction: canOverride);
        if (info.Modifiers.HasFlag(Modifiers.Public) && scope.NamespaceTarget is null && scope.Namespace is not null)
        {
            scope.Namespace.Members[info.Name] = slot;
        }
        return fn;
    }

    private void DefineClass(ClassDeclaration cd, Scope scope)
    {
        var bases = new List<ClassDefinition>();
        foreach (var baseName in cd.BaseClasses)
        {
            var resolved = ResolveQualified(baseName, scope);
            if (resolved is not TypeValue { Type.Class: { } baseClass })
            {
                throw new AliceException($" `{cd.Name}` の基底クラス `{string.Join('.', baseName)}` が見つかりませんでした。", ErrorCode.COULDNT_FIND_CLASS);
            }
            bases.Add(baseClass);
        }
        string fullName = scope.Namespace is not null ? scope.Namespace.Name + "." + cd.Name : cd.Name;
        var cls = new ClassDefinition(cd.Name, fullName, bases, scope);
        cls.Fields.AddRange(cd.Fields);
        foreach (var method in cd.Methods)
        {
            var fn = new UserFunction(method, scope, cls);
            if (string.Equals(method.Name, cd.Name, StringComparison.OrdinalIgnoreCase))
            {
                cls.Constructors.Add(fn);
            }
            else
            {
                cls.Methods[method.Name] = fn;
            }
        }
        DeclareSymbol(scope, cd.Name, new Variable(new TypeValue(cls.Type)) { Readonly = true });
    }

    private void DefineEnum(EnumDeclaration ed, Scope scope)
        => DeclareSymbol(scope, ed.Name, new Variable(CreateEnum(ed.Name, ed.Members, scope)) { Readonly = true });

    private EnumValue CreateEnum(string name, IReadOnlyList<EnumMember> members, Scope scope)
    {
        var list = new List<KeyValuePair<string, double>>();
        double next = 0;
        foreach (var m in members)
        {
            double value = next;
            if (m.Value is not null)
            {
                var v = Evaluate(m.Value, scope);
                value = v is NumberValue n ? n.Value : throw new AliceException("列挙型のメンバーには数値を指定する必要があります", ErrorCode.TYPE_MISMATCH, m.Span);
            }
            if (list.Any(x => string.Equals(x.Key, m.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new AliceException($"列挙型のメンバー[{m.Name}]はすでに定義されています", ErrorCode.VARIABLE_ALREADY_DEFINED, m.Span);
            }
            list.Add(new KeyValuePair<string, double>(m.Name, value));
            next = value + 1;
        }
        return new EnumValue(name, list);
    }

    /// <summary>ソースコード上の型指定を実行時の型に解決します</summary>
    internal AliceType ResolveType(TypeSpec spec, Scope scope)
    {
        if (spec.IsAny) return AliceType.Any;
        if (spec.Primitive is { } kind)
        {
            return AliceType.FromKind(kind).WithNullable(spec.Nullable);
        }
        var resolved = ResolveQualified(spec.QualifiedName!, scope);
        if (resolved is TypeValue t)
        {
            return t.Type.WithNullable(spec.Nullable);
        }
        throw new AliceException($"型`{spec.DisplayName}`が見つかりませんでした", ErrorCode.COULDNT_FIND_CLASS, spec.Span);
    }

    /// <summary>a.b.c のような修飾名を解決します。見つからない場合は null を返します。</summary>
    private AliceValue? ResolveQualified(IReadOnlyList<string> parts, Scope scope)
    {
        AliceValue current;
        if (scope.TryLookup(parts[0], out var v) || m_interp.TryLookupGlobal(parts[0], out v))
        {
            current = v.Value;
        }
        else if (m_interp.HasNamespacePrefix(parts[0]))
        {
            m_interp.Namespaces.TryGetValue(parts[0], out var ns);
            current = new NamespaceValue(parts[0], ns);
        }
        else
        {
            return null;
        }
        for (int i = 1; i < parts.Count; i++)
        {
            switch (current)
            {
                case ObjectValue obj when obj.TryGetMember(m_interp, parts[i], out var member):
                    current = member;
                    break;
                default:
                    return null;
            }
        }
        return current;
    }

    // =================================================================
    // 関数呼び出し
    // =================================================================

    internal AliceValue CallUserFunction(UserFunction fn, CallArguments args)
    {
        if (m_callStack.Count >= MaxCallDepth)
        {
            throw new AliceException($"関数の呼び出しが深すぎます (上限: {MaxCallDepth})", ErrorCode.TOO_MANY_REPETITIONS);
        }
        try
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
        }
        catch (InsufficientExecutionStackException)
        {
            throw new AliceException("関数の呼び出しが深すぎます (スタックが不足しています)", ErrorCode.TOO_MANY_REPETITIONS);
        }

        var info = fn.Info;
        Scope parent = fn.Closure;
        bool isInstanceCall = fn.OwnerClass is not null && args.This is ClassInstance;
        if (isInstanceCall)
        {
            parent = new Scope(fn.Closure) { Instance = (ClassInstance)args.This!, IsInstanceBoundary = true, Class = fn.OwnerClass };
        }
        var callScope = new Scope(parent) { Function = fn };

        m_callStack.Add(new StackFrame(fn.Name, args.CallSite));
        try
        {
            BindParameters(fn, args, callScope, isInstanceCall);

            foreach (var req in info.Requires)
            {
                if (!Evaluate(req, callScope).AsBool())
                {
                    throw new AliceException("この呼び出しは、関数が表明した事前条件を満たしませんでした", ErrorCode.ASSERTION_ERROR, req.Span);
                }
            }

            AliceValue result;
            if (info.ExpressionBody is not null)
            {
                result = Evaluate(info.ExpressionBody, callScope);
            }
            else
            {
                var saved = m_lastValue;
                var completion = ExecuteStatements(info.Body!.Statements, callScope);
                m_lastValue = saved;
                if (completion == Completion.Return)
                {
                    result = m_returnValue;
                    m_returnValue = AliceValue.Void;
                }
                else
                {
                    result = AliceValue.Void;
                }
            }

            if (info.Ensures.Count > 0)
            {
                var ensureScope = new Scope(callScope) { ReturnValue = result };
                foreach (var ens in info.Ensures)
                {
                    if (!Evaluate(ens, ensureScope).AsBool())
                    {
                        throw new AliceException("この関数は、関数が表明した事後条件を満たしませんでした", ErrorCode.ASSERTION_ERROR, ens.Span);
                    }
                }
            }

            if (info.ReturnType is not null)
            {
                var type = ResolveType(info.ReturnType, fn.Closure);
                bool ok = type.Kind == ValueKind.Void ? result.Kind == ValueKind.Void : type.Matches(result);
                if (!ok)
                {
                    throw new AliceException($"関数は宣言とは異なり{AliceType.Of(result)}型を返しました", ErrorCode.TYPE_MISMATCH, info.Span);
                }
            }
            return result;
        }
        finally
        {
            m_callStack.RemoveAt(m_callStack.Count - 1);
        }
    }

    private void BindParameters(UserFunction fn, CallArguments args, Scope callScope, bool isInstanceCall)
    {
        var parameters = fn.Info.Parameters;
        IReadOnlyList<AliceValue> positional = args.Values;
        IReadOnlyDictionary<int, Variable>? refs = args.Refs;

        // 拡張メソッドとして呼び出された場合、レシーバーを this 引数の位置に挿入します
        if (!isInstanceCall && fn.ThisIndex >= 0 && args.This is not null)
        {
            var list = positional.ToList();
            int at = Math.Min(fn.ThisIndex, list.Count);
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

        for (int i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            AliceType? type = p.Type is not null ? ResolveType(p.Type, fn.Closure) : null;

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
                callScope.Declare(p.Name, new Variable(rest));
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
            else if (p.Default is not null)
            {
                value = Evaluate(p.Default, callScope);
            }
            else
            {
                throw new AliceException($"関数 `{fn.Name}` で引数 `{p.Name}` が指定されていません。", ErrorCode.INCOMPLETE_ARGUMENTS);
            }

            if (p.IsRef && refSlot is null)
            {
                throw new AliceException($"引数 `{p.Name}` は `ref` キーワードと共に渡さなければなりません。", ErrorCode.ARGUMENT_MUST_BE_PASSED_WITH_KEYWORD);
            }
            if (!p.IsRef && refSlot is not null)
            {
                throw new AliceException($"引数 `{p.Name}` は `ref` キーワードと共に使用することができません。", ErrorCode.ARGUMENT_CANT_USE_WITH_KEYWORD);
            }
            if (value.Kind == ValueKind.Void) value = AliceValue.Null;
            if (type is not null && !type.Matches(value))
            {
                throw new AliceException($"この引数にその型を使用することはできません (引数 `{p.Name}` には `{type}` 型が必要ですが、`{AliceType.Of(value)}` 型の値が渡されました)", ErrorCode.WRONG_TYPE_VARIABLE);
            }
            callScope.Declare(p.Name, refSlot ?? new Variable(value, type is { IsAny: false } ? type : null));
        }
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

    private CallArguments EvaluateArguments(IReadOnlyList<Argument> arguments, Scope scope, SourceSpan span, AliceValue? thisValue = null)
    {
        if (arguments.Count == 0)
        {
            return new CallArguments(Array.Empty<AliceValue>(), thisValue) { CallSite = span, CallerScope = scope };
        }
        var values = new List<AliceValue>(arguments.Count);
        List<KeyValuePair<string, AliceValue>>? named = null;
        Dictionary<int, Variable>? refs = null;
        foreach (var arg in arguments)
        {
            switch (arg.Kind)
            {
                case ArgumentKind.Positional:
                    if (named is not null)
                    {
                        throw new AliceException("名前付き引数の後に位置引数を指定することはできません", ErrorCode.INVALID_ARGUMENT_FUNCTION, arg.Span);
                    }
                    values.Add(Evaluate(arg.Value, scope));
                    break;
                case ArgumentKind.Spread:
                    {
                        var v = Evaluate(arg.Value, scope);
                        if (v is ArrayValue a) values.AddRange(a.Items);
                        else values.Add(v);
                        break;
                    }
                case ArgumentKind.Named:
                    named ??= new List<KeyValuePair<string, AliceValue>>();
                    named.Add(new KeyValuePair<string, AliceValue>(arg.Name!, Evaluate(arg.Value, scope)));
                    break;
                case ArgumentKind.Ref:
                    {
                        var slot = ResolveRefSlot(arg.Value, scope);
                        refs ??= new Dictionary<int, Variable>();
                        refs[values.Count] = slot;
                        values.Add(slot.Value);
                        break;
                    }
            }
        }
        return new CallArguments(values, thisValue)
        {
            Named = (IReadOnlyList<KeyValuePair<string, AliceValue>>?)named ?? Array.Empty<KeyValuePair<string, AliceValue>>(),
            Refs = refs,
            CallSite = span,
            CallerScope = scope,
        };
    }

    private Variable ResolveRefSlot(Expression expr, Scope scope)
    {
        switch (expr)
        {
            case IdentifierExpression id:
                if (scope.TryLookup(id.Name, out var v)) return v;
                throw new AliceException($"変数[{id.Name}]は定義されていません", ErrorCode.COULDNT_FIND_VARIABLE, expr.Span);
            case MemberExpression m when Evaluate(m.Target, scope) is ClassInstance ci && ci.Fields.TryGetValue(m.Name, out var field):
                return field;
            default:
                throw new AliceException("refキーワードと共に渡すことができるのは変数のみです", ErrorCode.INVALID_ARGUMENT, expr.Span);
        }
    }

    private AliceValue InvokeValue(AliceValue callee, CallArguments args, SourceSpan span)
    {
        switch (callee)
        {
            case DelegateValue d:
                return d.Invoke(m_interp, args);
            case TypeValue { Type.Class: { } cls }:
                return Instantiate(cls, args);
            default:
                throw new AliceException($"`{AliceType.Of(callee)}`型の値は関数として呼び出すことはできません", ErrorCode.COULDNT_FIND_FUNCTION, span);
        }
    }

    /// <summary>クラスのインスタンスを生成します</summary>
    internal ClassInstance Instantiate(ClassDefinition cls, CallArguments args)
    {
        var instance = new ClassInstance(cls);
        foreach (var c in cls.Hierarchy())
        {
            var fieldScope = new Scope(c.Scope) { Instance = instance, IsInstanceBoundary = true, Class = c };
            foreach (var decl in c.Fields)
            {
                AliceType? explicitType = decl.Type is not null ? ResolveType(decl.Type, c.Scope) : null;
                foreach (var d in decl.Declarators)
                {
                    var value = d.Initializer is null ? AliceValue.Null : Evaluate(d.Initializer, fieldScope);
                    if (value.Kind == ValueKind.Void) value = AliceValue.Null;
                    // コンストラクタで代入できるよう、readonly はコンストラクタの実行後に設定します
                    var slot = CreateSlot(decl.Kind, explicitType, value, c.Scope.Settings, false);
                    instance.Fields[d.Name] = slot;
                }
            }
        }

        // 最も派生したクラスから順にコンストラクタを探します
        UserFunction? constructor = null;
        foreach (var c in cls.Hierarchy().Reverse())
        {
            if (c.Constructors.Count == 0) continue;
            constructor = c.Constructors.FirstOrDefault(f => AcceptsArgumentCount(f, args.Count))
                ?? throw new AliceException($"クラス`{cls.Name}`には、{args.Count}個の引数を受け取るコンストラクタがありません", ErrorCode.INVALID_ARGUMENT_FUNCTION);
            break;
        }
        if (constructor is null && args.Count > 0)
        {
            throw new AliceException($"クラス`{cls.Name}`には、{args.Count}個の引数を受け取るコンストラクタがありません", ErrorCode.INVALID_ARGUMENT_FUNCTION);
        }
        constructor?.Invoke(m_interp, args.WithThis(instance));

        foreach (var c in cls.Hierarchy())
        {
            foreach (var decl in c.Fields)
            {
                if (!decl.Modifiers.HasFlag(Modifiers.Readonly) && decl.Kind != DeclarationKind.Const) continue;
                foreach (var d in decl.Declarators) instance.Fields[d.Name].Readonly = true;
            }
        }
        return instance;
    }

    private static bool AcceptsArgumentCount(UserFunction f, int count)
    {
        var ps = f.Info.Parameters;
        bool hasParams = ps.Count > 0 && ps[^1].IsParams;
        return count >= f.RequiredParameterCount && (hasParams || count <= ps.Count);
    }

    /// <summary>値のメソッドを呼び出します</summary>
    internal AliceValue InvokeMember(AliceValue target, string name, CallArguments args, SourceSpan span)
    {
        if (target is ObjectValue obj)
        {
            if (obj.TryInvokeMethod(m_interp, name, args, out var result))
            {
                return result;
            }
            if (obj.TryGetMember(m_interp, name, out var member))
            {
                return InvokeValue(member, args, span);
            }
        }
        else if (target is ArrayValue arr && arr.TryGetByKey(name, out var keyed) && keyed is DelegateValue kd)
        {
            return kd.Invoke(m_interp, args);
        }

        if (m_interp.TryGetBuiltinMember(target, name, out var builtin))
        {
            return builtin.Invoke(m_interp, args.WithThis(target));
        }
        if (m_interp.TryGetExtension(target, name, out var ext))
        {
            return ext.Invoke(m_interp, args.WithThis(target));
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

    /// <summary>値のプロパティを取得します</summary>
    internal AliceValue GetMember(AliceValue target, string name, Scope scope)
    {
        switch (target)
        {
            case ObjectValue obj when obj.TryGetMember(m_interp, name, out var v):
                return v;
            case EnumValue e when e.TryGetMember(name, out double n):
                return NumberValue.Of(n);
            case ArrayValue a when a.TryGetByKey(name, out var keyed):
                return keyed;
        }
        if (m_interp.TryGetBuiltinMember(target, name, out var builtin))
        {
            return builtin.IsProperty
                ? builtin.Invoke(m_interp, CallArguments.Empty.WithThis(target))
                : new DelegateValue(new BoundMethod(builtin, target));
        }
        if (m_interp.TryGetExtension(target, name, out var ext))
        {
            return new DelegateValue(new BoundMethod(ext, target));
        }
        throw MemberNotFound(target, name);
    }

    // =================================================================
    // 式
    // =================================================================

    public AliceValue Evaluate(Expression expression, Scope scope)
    {
        switch (expression)
        {
            case LiteralExpression lit:
                return lit.Value;
            case IdentifierExpression id:
                return LookupIdentifier(id.Name, scope, id.Span);
            case BinaryExpression bin:
                return EvaluateBinary(bin, scope);
            case CallExpression call:
                return EvaluateCall(call, scope);
            case MemberExpression m:
                {
                    var target = Evaluate(m.Target, scope);
                    if (m.NullConditional && target.IsNull) return AliceValue.Null;
                    return WithSpan(m.Span, () => GetMember(target, m.Name, scope));
                }
            case AssignmentExpression assign:
                return EvaluateAssignment(assign, scope);
            case UnaryExpression u:
                return EvaluateUnary(u, scope);
            case IndexExpression ix:
                {
                    var target = Evaluate(ix.Target, scope);
                    var index = Evaluate(ix.Index, scope);
                    return WithSpan(ix.Span, () => GetIndex(target, index, ix.FromEnd));
                }
            case InterpolatedStringExpression interp:
                {
                    var sb = new StringBuilder();
                    foreach (var part in interp.Parts)
                    {
                        sb.Append(part is string s ? s : Evaluate((Expression)part, scope).AsString());
                    }
                    return new StringValue(sb.ToString());
                }
            case ConditionalExpression cond:
                return Evaluate(cond.Condition, scope).AsBool() ? Evaluate(cond.WhenTrue, scope) : Evaluate(cond.WhenFalse, scope);
            case ArrayExpression arr:
                return EvaluateArray(arr, scope);
            case FunctionExpression fe:
                return new DelegateValue(new UserFunction(fe.Function, scope));
            case NewExpression ne:
                return EvaluateNew(ne, scope);
            case ThisExpression th:
                return scope.Instance ?? throw new AliceException("thisはクラスのメソッドの中でのみ使用できます", ErrorCode.INVALID_SYNTAX, th.Span);
            case ReturnValueExpression rv:
                for (var s = scope; s is not null; s = s.Parent)
                {
                    if (s.ReturnValue is not null) return s.ReturnValue;
                }
                throw new AliceException("return式はensures句の中でのみ使用できます", ErrorCode.INVALID_SYNTAX, rv.Span);
            case TypeExpression te:
                return new TypeValue(ResolveType(te.Type, scope));
            case IsExpression ie:
                {
                    var value = Evaluate(ie.Value, scope);
                    var type = Evaluate(ie.Type, scope);
                    bool result = type switch
                    {
                        TypeValue t => !value.IsNull && t.Type.Matches(value) || (value.IsNull && t.Type.Nullable && !t.Type.IsAny),
                        NullValue => value.IsNull,
                        _ => value.ValueEquals(type),
                    };
                    return AliceValue.FromBool(ie.Negated ? !result : result);
                }
            case AsExpression ae:
                {
                    var value = Evaluate(ae.Value, scope);
                    if (Evaluate(ae.Type, scope) is not TypeValue t)
                    {
                        throw new AliceException("as演算子の右辺には型を指定する必要があります", ErrorCode.INVALID_OPERAND, ae.Span);
                    }
                    return Operators.Convert(value, t.Type);
                }
            case EnumExpression ee:
                return CreateEnum(string.Empty, ee.Members, scope);
            default:
                throw new AliceException("この式は評価できません", ErrorCode.COULDNT_PARSE, expression.Span);
        }
    }

    private static T WithSpan<T>(SourceSpan span, Func<T> func)
    {
        try
        {
            return func();
        }
        catch (AliceException ex) when (ex.Span is null)
        {
            ex.Span = span;
            throw;
        }
    }

    private AliceValue LookupIdentifier(string name, Scope scope, SourceSpan span = default)
    {
        if (scope.TryLookup(name, out var v))
        {
            return v.Value;
        }
        if (m_interp.TryLookupGlobal(name, out var g))
        {
            return g.Value;
        }
        if (m_interp.HasNamespacePrefix(name))
        {
            m_interp.Namespaces.TryGetValue(name, out var ns);
            return new NamespaceValue(name, ns);
        }
        throw new AliceException($"変数または関数[{name}]は定義されていません", ErrorCode.COULDNT_FIND_VARIABLE, span.Line > 0 ? span : null);
    }

    private AliceValue EvaluateBinary(BinaryExpression bin, Scope scope)
    {
        switch (bin.Operator)
        {
            case BinaryOperator.LogicalAnd:
                return AliceValue.FromBool(Evaluate(bin.Left, scope).AsBool() && Evaluate(bin.Right, scope).AsBool());
            case BinaryOperator.LogicalOr:
                return AliceValue.FromBool(Evaluate(bin.Left, scope).AsBool() || Evaluate(bin.Right, scope).AsBool());
            case BinaryOperator.NullCoalescing:
                {
                    var left = Evaluate(bin.Left, scope);
                    return left.IsNull ? Evaluate(bin.Right, scope) : left;
                }
            default:
                {
                    var left = Evaluate(bin.Left, scope);
                    var right = Evaluate(bin.Right, scope);
                    if (left is NumberValue ln && right is NumberValue rn)
                    {
                        // 頻出する数値演算の高速パス
                        switch (bin.Operator)
                        {
                            case BinaryOperator.Add: return NumberValue.Of(ln.Value + rn.Value);
                            case BinaryOperator.Subtract: return NumberValue.Of(ln.Value - rn.Value);
                            case BinaryOperator.Multiply: return NumberValue.Of(ln.Value * rn.Value);
                            case BinaryOperator.Less: return AliceValue.FromBool(ln.Value < rn.Value);
                            case BinaryOperator.LessEqual: return AliceValue.FromBool(ln.Value <= rn.Value);
                            case BinaryOperator.Greater: return AliceValue.FromBool(ln.Value > rn.Value);
                            case BinaryOperator.GreaterEqual: return AliceValue.FromBool(ln.Value >= rn.Value);
                            case BinaryOperator.Equal: return AliceValue.FromBool(ln.Value == rn.Value);
                        }
                    }
                    if (left is ClassInstance ci && TryUserOperator(ci, bin.Operator, right, out var userResult))
                    {
                        return userResult;
                    }
                    return WithSpan(bin.Span, () => Operators.Binary(bin.Operator, left, right));
                }
        }
    }

    // クラスで operator_add のようなメソッドが定義されていれば、演算子として使用します
    private bool TryUserOperator(ClassInstance ci, BinaryOperator op, AliceValue right, out AliceValue result)
    {
        string name = "operator_" + op.ToString().ToLowerInvariant();
        if (ci.Class.Methods.TryGetValue(name, out var method))
        {
            result = method.Invoke(m_interp, new CallArguments(new[] { right }, ci));
            return true;
        }
        if (op is BinaryOperator.Equal or BinaryOperator.NotEqual && ci.Class.Methods.TryGetValue("Equals", out var eq))
        {
            bool equal = eq.Invoke(m_interp, new CallArguments(new[] { right }, ci)).AsBool();
            result = AliceValue.FromBool(op == BinaryOperator.Equal ? equal : !equal);
            return true;
        }
        result = AliceValue.Null;
        return false;
    }

    private AliceValue EvaluateCall(CallExpression call, Scope scope)
    {
        try
        {
            switch (call.Callee)
            {
                case MemberExpression m:
                    {
                        var target = Evaluate(m.Target, scope);
                        if (m.NullConditional && target.IsNull) return AliceValue.Null;
                        var args = EvaluateArguments(call.Arguments, scope, call.Span);
                        return InvokeMember(target, m.Name, args, call.Span);
                    }
                case IdentifierExpression id:
                    {
                        AliceValue callee;
                        if (scope.TryLookup(id.Name, out var v))
                        {
                            callee = v.Value;
                        }
                        else if (m_interp.TryLookupGlobal(id.Name, out var g))
                        {
                            callee = g.Value;
                        }
                        else
                        {
                            throw new AliceException($"関数[{id.Name}]は定義されていません", ErrorCode.COULDNT_FIND_FUNCTION);
                        }
                        var args = EvaluateArguments(call.Arguments, scope, call.Span);
                        return InvokeValue(callee, args, call.Span);
                    }
                default:
                    {
                        var callee = Evaluate(call.Callee, scope);
                        var args = EvaluateArguments(call.Arguments, scope, call.Span);
                        return InvokeValue(callee, args, call.Span);
                    }
            }
        }
        catch (AliceException ex) when (ex.Span is null)
        {
            ex.Span = call.Span;
            if (ex.ScriptStackTrace.Count == 0) ex.ScriptStackTrace = m_callStack.ToArray();
            throw;
        }
        catch (Exception ex) when (ex is not AliceException and not AliceExitException and not OutOfMemoryException)
        {
            var wrapped = Interpreter.WrapException(ex);
            wrapped.Span = call.Span;
            wrapped.ScriptStackTrace = m_callStack.ToArray();
            throw wrapped;
        }
    }

    private AliceValue EvaluateNew(NewExpression ne, Scope scope)
    {
        var resolved = ResolveQualified(ne.TypeName, scope);
        var args = EvaluateArguments(ne.Arguments, scope, ne.Span);
        return resolved switch
        {
            TypeValue { Type.Class: { } cls } => Instantiate(cls, args),
            TypeValue { Type.Constructor: { } ctor } => ctor.Invoke(m_interp, args),
            _ => throw new AliceException($"`{string.Join('.', ne.TypeName)}`はクラスではありません", ErrorCode.COULDNT_FIND_CLASS, ne.Span),
        };
    }

    private AliceValue EvaluateArray(ArrayExpression arr, Scope scope)
    {
        var result = new ArrayValue();
        foreach (var e in arr.Elements)
        {
            switch (e.Kind)
            {
                case ArrayElementKind.Plain:
                    result.Items.Add(Normalize(Evaluate(e.Value, scope)));
                    break;
                case ArrayElementKind.Spread:
                    {
                        var v = Evaluate(e.Value, scope);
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
                            result.Items.AddRange(Enumerate(v));
                        }
                        break;
                    }
                case ArrayElementKind.Keyed:
                    {
                        var key = Evaluate(e.Key!, scope);
                        if (key is not StringValue && e.Key is IdentifierExpression keyId && !scope.TryLookup(keyId.Name, out _))
                        {
                            key = new StringValue(keyId.Name);
                        }
                        result.SetByKey(key.AsString(), Normalize(Evaluate(e.Value, scope)));
                        break;
                    }
            }
        }
        return result;
    }

    private static AliceValue Normalize(AliceValue v) => v.Kind == ValueKind.Void ? AliceValue.Null : v;

    private AliceValue EvaluateUnary(UnaryExpression u, Scope scope)
    {
        switch (u.Operator)
        {
            case UnaryOperator.PreIncrement:
            case UnaryOperator.PreDecrement:
            case UnaryOperator.PostIncrement:
            case UnaryOperator.PostDecrement:
                {
                    var lvalue = ResolveLValue(u.Operand, scope);
                    var current = lvalue.Get();
                    if (current is not NumberValue n)
                    {
                        throw new AliceException($"`{AliceType.Of(current)}`型の値をインクリメント・デクリメントすることはできません", ErrorCode.INVALID_OPERAND, u.Span);
                    }
                    bool inc = u.Operator is UnaryOperator.PreIncrement or UnaryOperator.PostIncrement;
                    var updated = NumberValue.Of(n.Value + (inc ? 1 : -1));
                    WithSpan(u.Span, () => { lvalue.Set(updated); return updated; });
                    return u.Operator is UnaryOperator.PreIncrement or UnaryOperator.PreDecrement ? updated : n;
                }
            default:
                {
                    var operand = Evaluate(u.Operand, scope);
                    return WithSpan(u.Span, () => Operators.Unary(u.Operator, operand));
                }
        }
    }

    private AliceValue EvaluateAssignment(AssignmentExpression assign, Scope scope)
    {
        // 未定義の変数への単純代入
        if (assign.Operator is null && assign.Target is IdentifierExpression id && !scope.TryLookup(id.Name, out _))
        {
            var value = Normalize(Evaluate(assign.Value, scope));
            if (!scope.Settings.UnneedVarKeyword)
            {
                throw new AliceException($"変数[{id.Name}]は定義されていません", ErrorCode.COULDNT_FIND_VARIABLE, assign.Span);
            }
            DeclareSymbol(scope, id.Name, new Variable(value));
            return value;
        }

        var lvalue = ResolveLValue(assign.Target, scope);
        AliceValue result;
        if (assign.Operator is null)
        {
            result = Normalize(Evaluate(assign.Value, scope));
        }
        else if (assign.Operator == BinaryOperator.NullCoalescing)
        {
            var current = lvalue.Get();
            if (!current.IsNull) return current;
            result = Normalize(Evaluate(assign.Value, scope));
        }
        else
        {
            var current = lvalue.Get();
            var right = Evaluate(assign.Value, scope);
            var op = assign.Operator.Value;
            result = current is ClassInstance ci && TryUserOperator(ci, op, right, out var userResult)
                ? userResult
                : WithSpan(assign.Span, () => Operators.Binary(op, current, right));
        }
        WithSpan(assign.Span, () => { lvalue.Set(result); return result; });
        return result;
    }

    // =================================================================
    // 代入先 (左辺値)
    // =================================================================

    private readonly struct LValue
    {
        public LValue(Func<AliceValue> get, Action<AliceValue> set)
        {
            Get = get;
            Set = set;
        }

        public Func<AliceValue> Get { get; }
        public Action<AliceValue> Set { get; }
    }

    private LValue ResolveLValue(Expression target, Scope scope)
    {
        switch (target)
        {
            case IdentifierExpression id:
                {
                    if (!scope.TryLookup(id.Name, out var v) && !m_interp.TryLookupGlobal(id.Name, out v))
                    {
                        throw new AliceException($"変数[{id.Name}]は定義されていません", ErrorCode.COULDNT_FIND_VARIABLE, id.Span);
                    }
                    var slot = v;
                    return new LValue(() => slot.Value, value => slot.Assign(value));
                }
            case MemberExpression m:
                {
                    var obj = Evaluate(m.Target, scope);
                    string name = m.Name;
                    return new LValue(
                        () => GetMember(obj, name, scope),
                        value => SetMember(obj, name, value));
                }
            case IndexExpression ix:
                {
                    var container = Evaluate(ix.Target, scope);
                    var index = Evaluate(ix.Index, scope);
                    bool fromEnd = ix.FromEnd;
                    return new LValue(
                        () => GetIndex(container, index, fromEnd),
                        value => SetIndex(container, index, fromEnd, value));
                }
            default:
                throw new AliceException("代入式の左辺には変数、プロパティまたは配列の要素を指定する必要があります", ErrorCode.INVALID_OPERAND, target.Span);
        }
    }

    private void SetMember(AliceValue target, string name, AliceValue value)
    {
        switch (target)
        {
            case ObjectValue obj when obj.TrySetMember(m_interp, name, value):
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

    internal static AliceValue GetIndex(AliceValue target, AliceValue index, bool fromEnd)
    {
        switch (target)
        {
            case ArrayValue a:
                {
                    if (index is StringValue key && !fromEnd)
                    {
                        return a.TryGetByKey(key.Value, out var v) ? v : AliceValue.Null;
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

    private static void SetIndex(AliceValue target, AliceValue index, bool fromEnd, AliceValue value)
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
}
