using Murasaki.Runtime;

namespace Murasaki.Ast;

/// <summary>
/// ソースコード上の位置
/// </summary>
public readonly record struct SourceSpan(string File, int Line, int Column)
{
    public static readonly SourceSpan None = new(string.Empty, 0, 0);

    public override string ToString()
        => string.IsNullOrEmpty(File) ? $"{Line}行{Column}列" : $"{File}:{Line}行{Column}列";
}

/// <summary>
/// 抽象構文木のノード
/// </summary>
public abstract class Node
{
    public SourceSpan Span { get; init; }
}

public abstract class Statement : Node { }

public abstract class Expression : Node { }

// =====================================================================
// 型
// =====================================================================

/// <summary>
/// ソースコード上の型指定 (number, string?, MyClass など)
/// </summary>
public sealed class TypeSpec : Node
{
    /// <summary>組み込み型の場合はその種類、クラス型の場合は null</summary>
    public ValueKind? Primitive { get; init; }
    /// <summary>"variable" (任意の型) の場合 true</summary>
    public bool IsAny { get; init; }
    /// <summary>クラス型の場合の修飾名</summary>
    public IReadOnlyList<string>? QualifiedName { get; init; }
    public bool Nullable { get; init; }
    public string DisplayName { get; init; } = string.Empty;
}

// =====================================================================
// 文
// =====================================================================

public sealed class BlockStatement : Statement
{
    public required IReadOnlyList<Statement> Statements { get; init; }
}

public sealed class EmptyStatement : Statement { }

public sealed class ExpressionStatement : Statement
{
    public required Expression Expression { get; init; }
}

/// <summary>
/// 丸括弧なしの関数呼び出し (例: print "Hello";)
/// </summary>
public sealed class CommandStatement : Statement
{
    public required string Name { get; init; }
    public required IReadOnlyList<Argument> Arguments { get; init; }
}

[Flags]
public enum Modifiers
{
    None = 0,
    Public = 1,
    Private = 2,
    Protected = 4,
    Readonly = 8,
    Const = 16,
    Virtual = 32,
    Override = 64,
    Command = 128,
    ExtOnly = 256,
}

public enum DeclarationKind
{
    /// <summary>var</summary>
    Var,
    /// <summary>const</summary>
    Const,
    /// <summary>number x などの型指定</summary>
    Typed,
}

public sealed class VariableDeclarator : Node
{
    public required string Name { get; init; }
    public Expression? Initializer { get; init; }
}

public sealed class VariableDeclaration : Statement
{
    public Modifiers Modifiers { get; init; }
    public DeclarationKind Kind { get; init; }
    public TypeSpec? Type { get; init; }
    public required IReadOnlyList<VariableDeclarator> Declarators { get; init; }
}

public sealed class Parameter : Node
{
    public required string Name { get; init; }
    public TypeSpec? Type { get; init; }
    public bool IsRef { get; init; }
    public bool IsParams { get; init; }
    public bool IsThis { get; init; }
    public Expression? Default { get; init; }
}

/// <summary>
/// 関数・メソッド・ラムダ式・デリゲートの定義情報
/// </summary>
public sealed class FunctionInfo : Node
{
    public string Name { get; init; } = string.Empty;
    public Modifiers Modifiers { get; init; }
    public TypeSpec? ReturnType { get; init; }
    public required IReadOnlyList<Parameter> Parameters { get; init; }
    public IReadOnlyList<Expression> Requires { get; init; } = Array.Empty<Expression>();
    public IReadOnlyList<Expression> Ensures { get; init; } = Array.Empty<Expression>();
    /// <summary>本文 (ブロック形式)</summary>
    public BlockStatement? Body { get; init; }
    /// <summary>本文 (式形式のラムダ)</summary>
    public Expression? ExpressionBody { get; init; }
    public bool IsLambda { get; init; }
}

public sealed class FunctionDeclaration : Statement
{
    public required FunctionInfo Function { get; init; }
}

public sealed class ClassDeclaration : Statement
{
    public required string Name { get; init; }
    public Modifiers Modifiers { get; init; }
    public required IReadOnlyList<IReadOnlyList<string>> BaseClasses { get; init; }
    public required IReadOnlyList<VariableDeclaration> Fields { get; init; }
    public required IReadOnlyList<FunctionInfo> Methods { get; init; }
}

public sealed class EnumMember : Node
{
    public required string Name { get; init; }
    public Expression? Value { get; init; }
}

public sealed class EnumDeclaration : Statement
{
    public required string Name { get; init; }
    public Modifiers Modifiers { get; init; }
    public required IReadOnlyList<EnumMember> Members { get; init; }
}

public sealed class NamespaceDeclaration : Statement
{
    public required IReadOnlyList<string> Name { get; init; }
    /// <summary>ブロック形式の場合はその本文、ファイルスコープ形式の場合は null</summary>
    public BlockStatement? Body { get; init; }
}

public sealed class UsingStatement : Statement
{
    public required IReadOnlyList<string> Name { get; init; }
    public bool IsPublic { get; init; }
}

public sealed class ConditionalBranch : Node
{
    public required Expression Condition { get; init; }
    public required Statement Body { get; init; }
}

public sealed class IfStatement : Statement
{
    /// <summary>if 節と elif 節</summary>
    public required IReadOnlyList<ConditionalBranch> Branches { get; init; }
    public Statement? Else { get; init; }
}

public sealed class WhileStatement : Statement
{
    public required Expression Condition { get; init; }
    public required Statement Body { get; init; }
}

public sealed class DoWhileStatement : Statement
{
    public required Statement Body { get; init; }
    public required Expression Condition { get; init; }
}

public sealed class ForStatement : Statement
{
    public VariableDeclaration? InitDeclaration { get; init; }
    public IReadOnlyList<Expression> InitExpressions { get; init; } = Array.Empty<Expression>();
    public Expression? Condition { get; init; }
    public IReadOnlyList<Expression> Update { get; init; } = Array.Empty<Expression>();
    public required Statement Body { get; init; }
}

public sealed class ForeachStatement : Statement
{
    public DeclarationKind? Kind { get; init; }
    public TypeSpec? Type { get; init; }
    public required string Variable { get; init; }
    public required Expression Iterable { get; init; }
    public required Statement Body { get; init; }
}

public sealed class SwitchSection : Node
{
    /// <summary>case の値の一覧。default の場合は null を含みます。</summary>
    public required IReadOnlyList<Expression?> Labels { get; init; }
    public required IReadOnlyList<Statement> Body { get; init; }
}

public sealed class SwitchStatement : Statement
{
    public required Expression Value { get; init; }
    public required IReadOnlyList<SwitchSection> Sections { get; init; }
}

public sealed class CatchClause : Node
{
    public string? Variable { get; init; }
    public Expression? Filter { get; init; }
    public required BlockStatement Body { get; init; }
}

public sealed class TryStatement : Statement
{
    public required BlockStatement Body { get; init; }
    public required IReadOnlyList<CatchClause> Catches { get; init; }
    public BlockStatement? Finally { get; init; }
}

public sealed class ReturnStatement : Statement
{
    public Expression? Value { get; init; }
}

public sealed class BreakStatement : Statement { }

public sealed class ContinueStatement : Statement { }

public sealed class ThrowStatement : Statement
{
    public required Expression Value { get; init; }
    public Expression? ErrorCode { get; init; }
}

// =====================================================================
// 式
// =====================================================================

public sealed class LiteralExpression : Expression
{
    public required AliceValue Value { get; init; }
}

public sealed class InterpolatedStringExpression : Expression
{
    /// <summary>文字列 (string) または式 (Expression) の並び</summary>
    public required IReadOnlyList<object> Parts { get; init; }
}

public sealed class IdentifierExpression : Expression
{
    public required string Name { get; init; }
}

public sealed class ThisExpression : Expression { }

/// <summary>
/// 事後条件 (ensures) 中で関数の戻り値を表す return 式
/// </summary>
public sealed class ReturnValueExpression : Expression { }

public sealed class TypeExpression : Expression
{
    public required TypeSpec Type { get; init; }
}

public sealed class MemberExpression : Expression
{
    public required Expression Target { get; init; }
    public required string Name { get; init; }
    public bool NullConditional { get; init; }
}

public enum ArgumentKind { Positional, Named, Ref, Spread }

public sealed class Argument : Node
{
    public ArgumentKind Kind { get; init; }
    public string? Name { get; init; }
    public required Expression Value { get; init; }
}

public sealed class CallExpression : Expression
{
    public required Expression Callee { get; init; }
    public required IReadOnlyList<Argument> Arguments { get; init; }
}

public sealed class IndexExpression : Expression
{
    public required Expression Target { get; init; }
    public required Expression Index { get; init; }
    /// <summary>a[^1] のような逆引きの場合 true</summary>
    public bool FromEnd { get; init; }
}

public enum UnaryOperator { Plus, Minus, Not, BitNot, PreIncrement, PreDecrement, PostIncrement, PostDecrement }

public sealed class UnaryExpression : Expression
{
    public UnaryOperator Operator { get; init; }
    public required Expression Operand { get; init; }
}

public enum BinaryOperator
{
    Add, Subtract, Multiply, Divide, Modulo, Power,
    ShiftLeft, ShiftRight,
    Less, Greater, LessEqual, GreaterEqual,
    Equal, NotEqual,
    BitAnd, BitOr, BitXor,
    LogicalAnd, LogicalOr, NullCoalescing,
}

public sealed class BinaryExpression : Expression
{
    public BinaryOperator Operator { get; init; }
    public required Expression Left { get; init; }
    public required Expression Right { get; init; }
}

public sealed class IsExpression : Expression
{
    public required Expression Value { get; init; }
    public required Expression Type { get; init; }
    public bool Negated { get; init; }
}

public sealed class AsExpression : Expression
{
    public required Expression Value { get; init; }
    public required Expression Type { get; init; }
}

public sealed class ConditionalExpression : Expression
{
    public required Expression Condition { get; init; }
    public required Expression WhenTrue { get; init; }
    public required Expression WhenFalse { get; init; }
}

public sealed class AssignmentExpression : Expression
{
    /// <summary>複合代入の場合はその演算子、単純代入の場合は null</summary>
    public BinaryOperator? Operator { get; init; }
    public required Expression Target { get; init; }
    public required Expression Value { get; init; }
}

public enum ArrayElementKind { Plain, Keyed, Spread }

public sealed class ArrayElement : Node
{
    public ArrayElementKind Kind { get; init; }
    public Expression? Key { get; init; }
    public required Expression Value { get; init; }
}

public sealed class ArrayExpression : Expression
{
    public required IReadOnlyList<ArrayElement> Elements { get; init; }
}

public sealed class NewExpression : Expression
{
    public required IReadOnlyList<string> TypeName { get; init; }
    public required IReadOnlyList<Argument> Arguments { get; init; }
}

public sealed class FunctionExpression : Expression
{
    public required FunctionInfo Function { get; init; }
}

public sealed class EnumExpression : Expression
{
    public required IReadOnlyList<EnumMember> Members { get; init; }
}
