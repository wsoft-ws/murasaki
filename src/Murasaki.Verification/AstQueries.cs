using Murasaki.Ast;

namespace Murasaki.Verification;

/// <summary>
/// 抽象構文木に対する構文的な問い合わせ (代入される変数の一覧など)
/// </summary>
internal static class AstQueries
{
    /// <summary>ノードの子ノードを列挙します</summary>
    public static IEnumerable<Node> Children(Node node)
    {
        switch (node)
        {
            case BlockStatement b:
                foreach (var s in b.Statements) yield return s;
                break;
            case ExpressionStatement es:
                yield return es.Expression;
                break;
            case CommandStatement cmd:
                foreach (var a in cmd.Arguments) yield return a;
                break;
            case VariableDeclaration vd:
                foreach (var d in vd.Declarators) yield return d;
                break;
            case VariableDeclarator d:
                if (d.Initializer is not null) yield return d.Initializer;
                break;
            case FunctionDeclaration fd:
                yield return fd.Function;
                break;
            case FunctionInfo fi:
                foreach (var p in fi.Parameters)
                {
                    if (p.Default is not null) yield return p.Default;
                }
                foreach (var r in fi.Requires) yield return r;
                if (fi.Body is not null) yield return fi.Body;
                if (fi.ExpressionBody is not null) yield return fi.ExpressionBody;
                foreach (var e in fi.Ensures) yield return e;
                break;
            case ClassDeclaration cd:
                foreach (var f in cd.Fields) yield return f;
                foreach (var m in cd.Methods) yield return m;
                break;
            case EnumDeclaration ed:
                foreach (var m in ed.Members) yield return m;
                break;
            case EnumMember em:
                if (em.Value is not null) yield return em.Value;
                break;
            case NamespaceDeclaration nd:
                if (nd.Body is not null) yield return nd.Body;
                break;
            case IfStatement ifs:
                foreach (var br in ifs.Branches)
                {
                    yield return br.Condition;
                    yield return br.Body;
                }
                if (ifs.Else is not null) yield return ifs.Else;
                break;
            case WhileStatement ws:
                yield return ws.Condition;
                yield return ws.Body;
                break;
            case DoWhileStatement dw:
                yield return dw.Body;
                yield return dw.Condition;
                break;
            case ForStatement fs:
                if (fs.InitDeclaration is not null) yield return fs.InitDeclaration;
                foreach (var e in fs.InitExpressions) yield return e;
                if (fs.Condition is not null) yield return fs.Condition;
                foreach (var e in fs.Update) yield return e;
                yield return fs.Body;
                break;
            case ForeachStatement fe:
                yield return fe.Iterable;
                yield return fe.Body;
                break;
            case SwitchStatement sw:
                yield return sw.Value;
                foreach (var sec in sw.Sections)
                {
                    foreach (var l in sec.Labels)
                    {
                        if (l is not null) yield return l;
                    }
                    foreach (var s in sec.Body) yield return s;
                }
                break;
            case TryStatement ts:
                yield return ts.Body;
                foreach (var c in ts.Catches) yield return c;
                if (ts.Finally is not null) yield return ts.Finally;
                break;
            case CatchClause cc:
                if (cc.Filter is not null) yield return cc.Filter;
                yield return cc.Body;
                break;
            case ReturnStatement rs:
                if (rs.Value is not null) yield return rs.Value;
                break;
            case ThrowStatement th:
                yield return th.Value;
                if (th.ErrorCode is not null) yield return th.ErrorCode;
                break;
            case InterpolatedStringExpression interp:
                foreach (var part in interp.Parts)
                {
                    if (part is Expression pe) yield return pe;
                }
                break;
            case MemberExpression me:
                yield return me.Target;
                break;
            case CallExpression call:
                yield return call.Callee;
                foreach (var a in call.Arguments) yield return a;
                break;
            case Argument arg:
                yield return arg.Value;
                break;
            case IndexExpression ix:
                yield return ix.Target;
                yield return ix.Index;
                break;
            case UnaryExpression u:
                yield return u.Operand;
                break;
            case BinaryExpression b:
                yield return b.Left;
                yield return b.Right;
                break;
            case IsExpression ie:
                yield return ie.Value;
                yield return ie.Type;
                break;
            case AsExpression ae:
                yield return ae.Value;
                yield return ae.Type;
                break;
            case ConditionalExpression ce:
                yield return ce.Condition;
                yield return ce.WhenTrue;
                yield return ce.WhenFalse;
                break;
            case AssignmentExpression asg:
                yield return asg.Target;
                yield return asg.Value;
                break;
            case ArrayExpression arr:
                foreach (var el in arr.Elements)
                {
                    if (el.Key is not null) yield return el.Key;
                    yield return el.Value;
                }
                break;
            case NewExpression ne:
                foreach (var a in ne.Arguments) yield return a;
                break;
            case FunctionExpression fe:
                yield return fe.Function;
                break;
            case EnumExpression en:
                foreach (var m in en.Members) yield return m;
                break;
        }
    }

    /// <summary>ノード以下のすべてのノードを列挙します (自身を含みます)</summary>
    public static IEnumerable<Node> Descendants(Node node, bool enterFunctions = true)
    {
        var stack = new Stack<Node>();
        stack.Push(node);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            foreach (var child in Children(n))
            {
                if (!enterFunctions && child is FunctionInfo) continue;
                stack.Push(child);
            }
        }
    }

    public static IEnumerable<Node> Descendants(IEnumerable<Node> nodes, bool enterFunctions = true)
        => nodes.SelectMany(n => Descendants(n, enterFunctions));

    /// <summary>
    /// ノード以下で値が書き換えられる可能性のある変数の名前 (代入・インクリメント・ref 引数・宣言) を返します
    /// </summary>
    public static HashSet<string> AssignedNames(IEnumerable<Node> nodes, bool enterFunctions = true)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in Descendants(nodes, enterFunctions))
        {
            switch (n)
            {
                case AssignmentExpression { Target: IdentifierExpression id }:
                    names.Add(id.Name);
                    break;
                case UnaryExpression { Operand: IdentifierExpression id } u when IsStep(u.Operator):
                    names.Add(id.Name);
                    break;
                case Argument { Kind: ArgumentKind.Ref, Value: IdentifierExpression id }:
                    names.Add(id.Name);
                    break;
                case VariableDeclarator d:
                    names.Add(d.Name);
                    break;
                case ForeachStatement fe:
                    names.Add(fe.Variable);
                    break;
                case CatchClause { Variable: { } v }:
                    names.Add(v);
                    break;
            }
        }
        return names;
    }

    public static HashSet<string> AssignedNames(Node node, bool enterFunctions = true)
        => AssignedNames(new[] { node }, enterFunctions);

    /// <summary>
    /// 変数として束縛・代入される可能性のある名前 (代入される名前に加えて、引数・クラスのメソッドとフィールドの名前)
    /// </summary>
    public static HashSet<string> BoundNames(IEnumerable<Node> nodes)
    {
        var names = AssignedNames(nodes);
        foreach (var n in Descendants(nodes))
        {
            switch (n)
            {
                case Parameter p:
                    names.Add(p.Name);
                    break;
                case FunctionInfo fi:
                    foreach (var p in fi.Parameters) names.Add(p.Name);
                    break;
                case ClassDeclaration cd:
                    names.Add(cd.Name);
                    foreach (var m in cd.Methods)
                    {
                        if (!string.IsNullOrEmpty(m.Name)) names.Add(m.Name);
                    }
                    break;
            }
        }
        // トップレベル以外で宣言された関数の名前
        foreach (var fd in Descendants(nodes).OfType<FunctionInfo>().SelectMany(fi => Children(fi)).SelectMany(c => Descendants(c)).OfType<FunctionDeclaration>())
        {
            if (!string.IsNullOrEmpty(fd.Function.Name)) names.Add(fd.Function.Name);
        }
        return names;
    }

    /// <summary>関数の中に入れ子になった関数 (ラムダ式・ローカル関数) の中で書き換えられる変数の名前を返します</summary>
    public static HashSet<string> AssignedInNestedFunctions(FunctionInfo info)
    {
        var nested = Children(info).SelectMany(c => Descendants(c)).OfType<FunctionInfo>().ToList();
        return AssignedNames(nested);
    }

    public static bool IsStep(UnaryOperator op)
        => op is UnaryOperator.PreIncrement or UnaryOperator.PreDecrement or UnaryOperator.PostIncrement or UnaryOperator.PostDecrement;

    /// <summary>式が副作用 (関数呼び出し・代入など) を持たないかどうか</summary>
    public static bool IsSideEffectFree(Expression expression)
        => Descendants(expression).All(n => n switch
        {
            CallExpression or AssignmentExpression or NewExpression or FunctionExpression => false,
            UnaryExpression u => !IsStep(u.Operator),
            _ => true,
        });
}
