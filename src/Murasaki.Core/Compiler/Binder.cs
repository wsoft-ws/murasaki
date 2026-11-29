using Murasaki.Ast;
using Murasaki.Runtime;

namespace Murasaki.Compiler;

/// <summary>
/// コンパイル時の関数 (トップレベル・関数・メソッド・ラムダ式・フィールドの初期化)
/// </summary>
internal sealed class CFunction
{
    public CFunction(CFunction? parent, string name) { Parent = parent; Name = name; }

    public CFunction? Parent { get; }
    public string Name { get; }

    /// <summary>メソッド (インスタンスのフィールドを名前で参照できる関数) かどうか</summary>
    public bool IsMethod { get; init; }
    public bool IsMain { get; init; }

    public FunctionInfo? Info { get; init; }
    public ClassDeclaration? FieldInitClass { get; init; }

    public CScope BodyScope { get; set; } = null!;

    /// <summary>外側の関数から受け取る変数の格納場所 (スコープ) の一覧</summary>
    public List<CScope> CapturedEnvironments { get; } = new();

    public int IndexOfEnvironment(CScope scope) => CapturedEnvironments.IndexOf(scope);

    public void AddCapturedEnvironment(CScope scope)
    {
        if (!CapturedEnvironments.Contains(scope)) CapturedEnvironments.Add(scope);
    }

    public override string ToString() => Name;
}

/// <summary>
/// コンパイル時のスコープ
/// </summary>
internal sealed class CScope
{
    public CScope(CScope? parent, CFunction function)
    {
        Parent = parent;
        Function = function;
    }

    public CScope? Parent { get; }
    public CFunction Function { get; }

    /// <summary>
    /// 宣言を実行時のスコープ (辞書) に格納するかどうか。
    /// トップレベル・名前空間ブロックなど、名前を静的に解決できないスコープで true になります。
    /// </summary>
    public bool IsDynamic { get; set; }

    /// <summary>スコープに入るときに実行時のスコープを作る必要があるかどうか (using 文を含む場合など)</summary>
    public bool NeedsRuntimeScope { get; set; }

    public Dictionary<string, VarSymbol> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<VarSymbol> Order { get; } = new();

    /// <summary>ラムダ式などに捕捉される変数の数 (格納場所の配列の長さ)</summary>
    public int EnvironmentSize { get; set; }

    public VarSymbol Declare(string name)
    {
        if (!Variables.TryGetValue(name, out var sym))
        {
            sym = new VarSymbol(name, this);
            Variables[name] = sym;
            Order.Add(sym);
        }
        return sym;
    }
}

/// <summary>
/// 静的に解決される変数
/// </summary>
internal sealed class VarSymbol
{
    public VarSymbol(string name, CScope scope) { Name = name; Scope = scope; }

    public string Name { get; }
    public CScope Scope { get; }

    /// <summary>別の関数から参照されるかどうか (参照される変数は格納場所の配列に置かれます)</summary>
    public bool Captured { get; set; }
    public int EnvironmentIndex { get; set; } = -1;

    public override string ToString() => Name;
}

/// <summary>
/// 名前の解決結果。手前の段階から順に試し、どれも見つからなければ実行時に動的に解決します。
/// </summary>
internal sealed class Resolution
{
    public Resolution(string name) => Name = name;

    public string Name { get; }

    /// <summary>VarSymbol またはインスタンスのフィールドの検索 (null)</summary>
    public List<VarSymbol?> Steps { get; } = new();

    /// <summary>静的に解決できる変数がない (フィールドの検索のみ、または候補なし) かどうか</summary>
    public bool HasNoSymbols => Steps.All(s => s is null);

    /// <summary>最後にインスタンスのフィールドを検索するかどうか</summary>
    public bool EndsWithFieldLookup => Steps.Count > 0 && Steps[^1] is null;

    /// <summary>#unneed_var によって、この代入で暗黙に宣言される変数</summary>
    public VarSymbol? ImplicitDeclaration { get; set; }
}

/// <summary>
/// コンパイルの第1段階。スコープの構造を解析し、名前を静的に解決できるかどうか、
/// ラムダ式に捕捉される変数はどれかを決定します。
/// </summary>
internal sealed class Binder
{
    public Binder(ScriptSettings settings) => m_settings = settings;

    private readonly ScriptSettings m_settings;

    public Dictionary<object, CScope> Scopes { get; } = new(ReferenceEqualityComparer.Instance);
    public Dictionary<object, Resolution> Resolutions { get; } = new(ReferenceEqualityComparer.Instance);
    public Dictionary<object, CFunction> Functions { get; } = new(ReferenceEqualityComparer.Instance);
    public List<CFunction> AllFunctions { get; } = new();

    public CFunction Main { get; private set; } = null!;

    private CScope m_scope = null!;
    private CFunction m_function = null!;

    public void BindUnit(IReadOnlyList<Statement> statements, object unitKey)
    {
        Main = new CFunction(null, "<main>") { IsMain = true };
        AllFunctions.Add(Main);
        var global = new CScope(null, Main) { IsDynamic = true };
        Main.BodyScope = global;
        Scopes[unitKey] = global;
        m_function = Main;
        m_scope = global;
        WalkStatements(statements, global);

        // 捕捉される変数に格納場所の番号を割り当てます
        foreach (var scope in Scopes.Values.Distinct())
        {
            int n = 0;
            foreach (var sym in scope.Order)
            {
                if (sym.Captured) sym.EnvironmentIndex = n++;
            }
            scope.EnvironmentSize = n;
        }
    }

    // =================================================================
    // スコープ
    // =================================================================

    private CScope Enter(object key, bool dynamic = false)
    {
        var scope = new CScope(m_scope, m_function) { IsDynamic = dynamic };
        Scopes[key] = scope;
        m_scope = scope;
        return scope;
    }

    private void Leave(CScope scope) => m_scope = scope.Parent!;

    private static void Predeclare(Statement s, CScope scope, bool allowFunctions)
    {
        switch (s)
        {
            case VariableDeclaration vd:
                foreach (var d in vd.Declarators) scope.Declare(d.Name);
                break;
            case FunctionDeclaration fd when allowFunctions:
                scope.Declare(fd.Function.Name);
                break;
            case ClassDeclaration cd:
                scope.Declare(cd.Name);
                break;
            case EnumDeclaration ed:
                scope.Declare(ed.Name);
                break;
            case UsingStatement:
                if (!scope.IsDynamic) scope.NeedsRuntimeScope = true;
                break;
            case NamespaceDeclaration { Body: null }:
                // ファイルスコープの名前空間を含むスコープの宣言は、名前空間に格納されます
                if (!scope.IsDynamic)
                {
                    scope.IsDynamic = true;
                    scope.NeedsRuntimeScope = true;
                }
                break;
        }
    }

    private void PredeclareList(IReadOnlyList<Statement> statements, CScope scope)
    {
        // ファイルスコープの名前空間があるかどうかで宣言の格納先が変わるため、先に確認します
        foreach (var s in statements)
        {
            if (s is NamespaceDeclaration { Body: null }) Predeclare(s, scope, true);
        }
        foreach (var s in statements) Predeclare(s, scope, true);
    }

    private void WalkStatements(IReadOnlyList<Statement> statements, CScope scope)
    {
        PredeclareList(statements, scope);
        foreach (var s in statements) WalkStatement(s);
    }

    private void WalkBlock(BlockStatement block)
    {
        var scope = Enter(block);
        WalkStatements(block.Statements, scope);
        Leave(scope);
    }

    /// <summary>if や while の本文 (常に新しいスコープで実行されます)</summary>
    private void WalkBody(Statement body)
    {
        if (body is BlockStatement b)
        {
            WalkBlock(b);
            return;
        }
        var scope = Enter(body);
        Predeclare(body, scope, false);
        WalkStatement(body);
        Leave(scope);
    }

    // =================================================================
    // 名前の解決
    // =================================================================

    private Resolution Resolve(string name, object key)
    {
        var r = new Resolution(name);
        bool pendingField = false;
        for (var s = m_scope; s is not null; s = s.Parent)
        {
            if (s.IsDynamic)
            {
                if (s.Variables.ContainsKey(name)) break;
            }
            else if (s.Variables.TryGetValue(name, out var sym))
            {
                if (pendingField)
                {
                    r.Steps.Add(null);
                    pendingField = false;
                }
                r.Steps.Add(sym);
                MarkCaptured(sym);
            }
            // メソッドの外側に出る場合、外側の変数よりもインスタンスのフィールドを優先します
            if (s.Parent is not null && s.Parent.Function != s.Function && s.Function.IsMethod)
            {
                pendingField = true;
            }
        }
        // 静的に解決できなかった名前は、動的に解決する前にインスタンスのフィールドを検索します
        if (pendingField) r.Steps.Add(null);
        Resolutions[key] = r;
        return r;
    }

    /// <summary>宣言の重複を確認するための、同じ名前の静的な変数の一覧</summary>
    private void ResolveConflicts(string name, object key)
    {
        var r = new Resolution(name);
        for (var s = m_scope; s is not null; s = s.Parent)
        {
            if (s.IsDynamic) continue;
            if (s.Variables.TryGetValue(name, out var sym))
            {
                r.Steps.Add(sym);
                MarkCaptured(sym);
            }
        }
        Resolutions[key] = r;
    }

    private void MarkCaptured(VarSymbol sym)
    {
        if (sym.Scope.Function == m_function) return;
        sym.Captured = true;
        for (var f = m_function; f is not null && f != sym.Scope.Function; f = f.Parent)
        {
            f.AddCapturedEnvironment(sym.Scope);
        }
    }

    private void ResolveType(TypeSpec? spec)
    {
        if (spec?.QualifiedName is { } parts) Resolve(parts[0], spec);
    }

    // =================================================================
    // 文
    // =================================================================

    private void WalkStatement(Statement statement)
    {
        switch (statement)
        {
            case ExpressionStatement es:
                Walk(es.Expression);
                break;
            case VariableDeclaration vd:
                WalkDeclaration(vd);
                break;
            case BlockStatement b:
                WalkBlock(b);
                break;
            case IfStatement ifs:
                foreach (var branch in ifs.Branches)
                {
                    Walk(branch.Condition);
                    WalkBody(branch.Body);
                }
                if (ifs.Else is not null) WalkBody(ifs.Else);
                break;
            case WhileStatement ws:
                Walk(ws.Condition);
                WalkBody(ws.Body);
                break;
            case DoWhileStatement dw:
                WalkBody(dw.Body);
                Walk(dw.Condition);
                break;
            case ForStatement fs:
                {
                    var scope = Enter(fs);
                    if (fs.InitDeclaration is not null)
                    {
                        Predeclare(fs.InitDeclaration, scope, false);
                        WalkDeclaration(fs.InitDeclaration);
                    }
                    foreach (var e in fs.InitExpressions) Walk(e);
                    if (fs.Condition is not null) Walk(fs.Condition);
                    WalkBody(fs.Body);
                    foreach (var e in fs.Update) Walk(e);
                    Leave(scope);
                    break;
                }
            case ForeachStatement fe:
                {
                    Walk(fe.Iterable);
                    ResolveType(fe.Type);
                    var scope = Enter(fe);
                    scope.Declare(fe.Variable);
                    if (fe.Body is BlockStatement body)
                    {
                        WalkStatements(body.Statements, scope);
                    }
                    else
                    {
                        Predeclare(fe.Body, scope, false);
                        WalkStatement(fe.Body);
                    }
                    Leave(scope);
                    break;
                }
            case SwitchStatement ss:
                {
                    Walk(ss.Value);
                    foreach (var section in ss.Sections)
                    {
                        foreach (var label in section.Labels)
                        {
                            if (label is not null) Walk(label);
                        }
                    }
                    var scope = Enter(ss);
                    foreach (var section in ss.Sections) PredeclareList(section.Body, scope);
                    foreach (var section in ss.Sections)
                    {
                        foreach (var s in section.Body) WalkStatement(s);
                    }
                    Leave(scope);
                    break;
                }
            case TryStatement ts:
                WalkBlock(ts.Body);
                foreach (var clause in ts.Catches)
                {
                    var scope = Enter(clause);
                    if (clause.Variable is not null) scope.Declare(clause.Variable);
                    PredeclareList(clause.Body.Statements, scope);
                    if (clause.Filter is not null) Walk(clause.Filter);
                    foreach (var s in clause.Body.Statements) WalkStatement(s);
                    Leave(scope);
                }
                if (ts.Finally is not null) WalkBlock(ts.Finally);
                break;
            case ReturnStatement rs:
                if (rs.Value is not null) Walk(rs.Value);
                break;
            case ThrowStatement th:
                Walk(th.Value);
                if (th.ErrorCode is not null) Walk(th.ErrorCode);
                break;
            case FunctionDeclaration fd:
                if (!m_scope.IsDynamic) ResolveConflicts(fd.Function.Name, fd);
                WalkFunction(fd.Function, isMethod: false);
                break;
            case ClassDeclaration cd:
                WalkClass(cd);
                break;
            case EnumDeclaration ed:
                foreach (var m in ed.Members)
                {
                    if (m.Value is not null) Walk(m.Value);
                }
                if (!m_scope.IsDynamic) ResolveConflicts(ed.Name, ed);
                break;
            case NamespaceDeclaration nd:
                if (nd.Body is not null)
                {
                    var scope = Enter(nd, dynamic: true);
                    WalkStatements(nd.Body.Statements, scope);
                    Leave(scope);
                }
                break;
            case CommandStatement cs:
                Resolve(cs.Name, cs);
                WalkArguments(cs.Arguments);
                break;
        }
    }

    private void WalkDeclaration(VariableDeclaration vd)
    {
        ResolveType(vd.Type);
        foreach (var d in vd.Declarators)
        {
            if (d.Initializer is not null) Walk(d.Initializer);
            if (!m_scope.IsDynamic) ResolveConflicts(d.Name, d);
        }
    }

    private void WalkClass(ClassDeclaration cd)
    {
        foreach (var b in cd.BaseClasses) Resolve(b[0], b);
        foreach (var method in cd.Methods) WalkFunction(method, isMethod: true);
        if (cd.Fields.Count > 0)
        {
            var fn = new CFunction(m_function, cd.Name + ".<fields>") { IsMethod = true, FieldInitClass = cd };
            Functions[cd] = fn;
            AllFunctions.Add(fn);
            var savedFunction = m_function;
            var savedScope = m_scope;
            m_function = fn;
            var scope = new CScope(m_scope, fn);
            fn.BodyScope = scope;
            m_scope = scope;
            foreach (var decl in cd.Fields)
            {
                ResolveType(decl.Type);
                foreach (var d in decl.Declarators)
                {
                    if (d.Initializer is not null) Walk(d.Initializer);
                }
            }
            m_function = savedFunction;
            m_scope = savedScope;
        }
        if (!m_scope.IsDynamic) ResolveConflicts(cd.Name, cd);
    }

    private void WalkFunction(FunctionInfo info, bool isMethod)
    {
        var fn = new CFunction(m_function, string.IsNullOrEmpty(info.Name) ? "lambda" : info.Name) { IsMethod = isMethod, Info = info };
        Functions[info] = fn;
        AllFunctions.Add(fn);
        var savedFunction = m_function;
        var savedScope = m_scope;
        m_function = fn;
        var scope = new CScope(m_scope, fn);
        fn.BodyScope = scope;
        Scopes[info] = scope;
        m_scope = scope;

        foreach (var p in info.Parameters) scope.Declare(p.Name);
        if (info.Body is not null) PredeclareList(info.Body.Statements, scope);
        foreach (var p in info.Parameters)
        {
            if (p.Default is not null) Walk(p.Default);
        }
        foreach (var r in info.Requires) Walk(r);
        if (info.ExpressionBody is not null)
        {
            Walk(info.ExpressionBody);
        }
        else if (info.Body is not null)
        {
            foreach (var s in info.Body.Statements) WalkStatement(s);
        }
        foreach (var e in info.Ensures) Walk(e);

        m_function = savedFunction;
        m_scope = savedScope;
    }

    // =================================================================
    // 式
    // =================================================================

    private void WalkArguments(IReadOnlyList<Argument> arguments)
    {
        foreach (var a in arguments) Walk(a.Value);
    }

    private void Walk(Expression expression)
    {
        switch (expression)
        {
            case IdentifierExpression id:
                Resolve(id.Name, id);
                break;
            case BinaryExpression bin:
                Walk(bin.Left);
                Walk(bin.Right);
                break;
            case CallExpression call:
                Walk(call.Callee);
                WalkArguments(call.Arguments);
                break;
            case MemberExpression m:
                Walk(m.Target);
                break;
            case AssignmentExpression assign:
                if (assign.Operator is null && assign.Target is IdentifierExpression target)
                {
                    Walk(assign.Value);
                    var r = Resolve(target.Name, target);
                    if (r.Steps.All(step => step is null) && m_settings.UnneedVarKeyword && !m_scope.IsDynamic)
                    {
                        // #unneed_var: 未定義の変数への代入は、現在のスコープでの宣言になります
                        var sym = m_scope.Declare(target.Name);
                        r.Steps.Add(sym);
                        r.ImplicitDeclaration = sym;
                    }
                }
                else
                {
                    Walk(assign.Target);
                    Walk(assign.Value);
                }
                break;
            case UnaryExpression u:
                Walk(u.Operand);
                break;
            case IndexExpression ix:
                Walk(ix.Target);
                Walk(ix.Index);
                break;
            case InterpolatedStringExpression interp:
                foreach (var part in interp.Parts)
                {
                    if (part is Expression e) Walk(e);
                }
                break;
            case ConditionalExpression cond:
                Walk(cond.Condition);
                Walk(cond.WhenTrue);
                Walk(cond.WhenFalse);
                break;
            case ArrayExpression arr:
                foreach (var e in arr.Elements)
                {
                    if (e.Key is not null) Walk(e.Key);
                    Walk(e.Value);
                }
                break;
            case FunctionExpression fe:
                WalkFunction(fe.Function, isMethod: false);
                break;
            case NewExpression ne:
                Resolve(ne.TypeName[0], ne);
                WalkArguments(ne.Arguments);
                break;
            case TypeExpression te:
                ResolveType(te.Type);
                break;
            case IsExpression ie:
                Walk(ie.Value);
                Walk(ie.Type);
                break;
            case AsExpression ae:
                Walk(ae.Value);
                Walk(ae.Type);
                break;
            case EnumExpression ee:
                foreach (var m in ee.Members)
                {
                    if (m.Value is not null) Walk(m.Value);
                }
                break;
        }
    }
}
