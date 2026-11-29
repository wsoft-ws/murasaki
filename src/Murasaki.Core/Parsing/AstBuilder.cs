using System.Globalization;
using System.Text;
using Antlr4.Runtime;
using Antlr4.Runtime.Tree;
using Murasaki.Ast;
using Murasaki.Runtime;
using static Murasaki.Parsing.Generated.AliceScriptParser;

namespace Murasaki.Parsing;

/// <summary>
/// ANTLR4 の構文木から murasaki の抽象構文木を構築します
/// </summary>
internal sealed class AstBuilder
{
    private readonly string m_file;

    public AstBuilder(string file, int lineOffset, int columnOffset)
    {
        m_file = file;
    }

    private SourceSpan SpanOf(ParserRuleContext ctx) => new(m_file, ctx.Start.Line, ctx.Start.Column + 1);

    private SourceSpan SpanOf(IToken token) => new(m_file, token.Line, token.Column + 1);

    private AliceSyntaxException Error(ParserRuleContext ctx, string message, ErrorCode code = ErrorCode.INVALID_SYNTAX)
        => new(message, SpanOf(ctx), code);

    // =================================================================
    // プログラム・文
    // =================================================================

    public IReadOnlyList<Statement> BuildProgram(ProgramContext ctx)
        => ctx.statement().Select(BuildStatement).ToList();

    private BlockStatement BuildBlock(BlockContext ctx)
        => new() { Span = SpanOf(ctx), Statements = ctx.statement().Select(BuildStatement).ToList() };

    private Statement BuildStatement(StatementContext ctx)
    {
        var span = SpanOf(ctx);
        switch (ctx)
        {
            case BlockStatementContext c:
                return BuildBlock(c.block());
            case EmptyStatementContext:
                return new EmptyStatement { Span = span };
            case FunctionStatementContext c:
                return new FunctionDeclaration { Span = span, Function = BuildFunction(c.functionDeclaration()) };
            case ClassStatementContext c:
                return BuildClass(c.classDeclaration());
            case EnumStatementContext c:
                return BuildEnum(c.enumDeclaration());
            case NamespaceStatementContext c:
                {
                    var ns = c.namespaceDeclaration();
                    return new NamespaceDeclaration
                    {
                        Span = span,
                        Name = BuildQualifiedName(ns.qualifiedName()),
                        Body = ns.block() is { } b ? BuildBlock(b) : null,
                    };
                }
            case VariableStatementContext c:
                return BuildVariableDeclaration(c.variableDeclaration());
            case UsingStatementContext c:
                return new UsingStatement { Span = span, Name = BuildQualifiedName(c.qualifiedName()), IsPublic = c.PUBLIC() is not null };
            case IfStatementContext c:
                {
                    var stmts = c.statement();
                    var branches = new List<ConditionalBranch>
                    {
                        new() { Span = span, Condition = BuildExpression(c.expression()), Body = BuildStatement(stmts[0]) },
                    };
                    foreach (var elif in c.elifClause())
                    {
                        branches.Add(new ConditionalBranch
                        {
                            Span = SpanOf(elif),
                            Condition = BuildExpression(elif.expression()),
                            Body = BuildStatement(elif.statement()),
                        });
                    }
                    return new IfStatement
                    {
                        Span = span,
                        Branches = branches,
                        Else = c.ELSE() is not null ? BuildStatement(stmts[1]) : null,
                    };
                }
            case WhileStatementContext c:
                return new WhileStatement { Span = span, Condition = BuildExpression(c.expression()), Body = BuildStatement(c.statement()) };
            case DoWhileStatementContext c:
                return new DoWhileStatement { Span = span, Body = BuildStatement(c.statement()), Condition = BuildExpression(c.expression()) };
            case ForeachStatementContext c:
                return new ForeachStatement
                {
                    Span = span,
                    Kind = c.VAR() is not null ? DeclarationKind.Var
                         : c.CONST() is not null ? DeclarationKind.Const
                         : c.typeName() is not null ? DeclarationKind.Typed
                         : null,
                    Type = c.typeName() is { } t ? BuildTypeName(t) : null,
                    Variable = c.identifier().GetText(),
                    Iterable = BuildExpression(c.expression()),
                    Body = BuildStatement(c.statement()),
                };
            case ForStatementContext c:
                {
                    var init = c.forInit();
                    return new ForStatement
                    {
                        Span = span,
                        InitDeclaration = init?.variableDeclaration() is { } vd ? BuildVariableDeclaration(vd) : null,
                        InitExpressions = init?.expressionList() is { } el ? BuildExpressionList(el) : Array.Empty<Expression>(),
                        Condition = c.expression() is { } cond ? BuildExpression(cond) : null,
                        Update = c.forUpdate() is { } fu ? BuildExpressionList(fu.expressionList()) : Array.Empty<Expression>(),
                        Body = BuildStatement(c.statement()),
                    };
                }
            case SwitchStatementContext c:
                return new SwitchStatement
                {
                    Span = span,
                    Value = BuildExpression(c.expression()),
                    Sections = c.switchSection().Select(s => new SwitchSection
                    {
                        Span = SpanOf(s),
                        Labels = s.switchLabel().Select(l => l.DEFAULT() is not null ? null : BuildExpression(l.expression())).ToList(),
                        Body = s.statement().Select(BuildStatement).ToList(),
                    }).ToList(),
                };
            case TryStatementContext c:
                {
                    var catches = c.catchClause().Select(cc => new CatchClause
                    {
                        Span = SpanOf(cc),
                        Variable = cc.identifier()?.GetText(),
                        Filter = cc.expression() is { } f ? BuildExpression(f) : null,
                        Body = BuildBlock(cc.block()),
                    }).ToList();
                    var fin = c.finallyClause() is { } fc ? BuildBlock(fc.block()) : null;
                    if (catches.Count == 0 && fin is null)
                    {
                        throw Error(c, "tryブロックには1つ以上catchまたはfinallyブロックが必要です。", ErrorCode.TRY_BLOCK_MISSING_HANDLERS);
                    }
                    return new TryStatement { Span = span, Body = BuildBlock(c.block()), Catches = catches, Finally = fin };
                }
            case ReturnStatementContext c:
                return new ReturnStatement { Span = span, Value = c.expression() is { } rv ? BuildExpression(rv) : null };
            case BreakStatementContext:
                return new BreakStatement { Span = span };
            case ContinueStatementContext:
                return new ContinueStatement { Span = span };
            case ThrowWithCodeStatementContext c:
                return new ThrowStatement { Span = span, Value = BuildExpression(c.expression(0)), ErrorCode = BuildExpression(c.expression(1)) };
            case ThrowStatementContext c:
                return new ThrowStatement { Span = span, Value = BuildExpression(c.expression()) };
            case ExpressionStatementContext c:
                return new ExpressionStatement { Span = span, Expression = BuildExpression(c.expression()) };
            case CommandStatementContext c:
                return new CommandStatement
                {
                    Span = span,
                    Name = c.identifier().GetText(),
                    Arguments = c.argument().Select(BuildArgument).ToList(),
                };
            default:
                throw Error(ctx, "この文は解析できません");
        }
    }

    private IReadOnlyList<Expression> BuildExpressionList(ExpressionListContext ctx)
        => ctx.expression().Select(BuildExpression).ToList();

    private static IReadOnlyList<string> BuildQualifiedName(QualifiedNameContext ctx)
    {
        var parts = new List<string> { ctx.identifier().GetText() };
        parts.AddRange(ctx.memberName().Select(m => m.GetText()));
        return parts;
    }

    private static Modifiers ModifierOf(string text) => text switch
    {
        "public" => Modifiers.Public,
        "private" => Modifiers.Private,
        "protected" => Modifiers.Protected,
        "readonly" => Modifiers.Readonly,
        "const" => Modifiers.Const,
        "virtual" => Modifiers.Virtual,
        "override" => Modifiers.Override,
        "command" => Modifiers.Command,
        "extonly" => Modifiers.ExtOnly,
        _ => Modifiers.None,
    };

    private VariableDeclaration BuildVariableDeclaration(VariableDeclarationContext ctx)
    {
        var modifiers = Modifiers.None;
        foreach (var m in ctx.declarationModifier()) modifiers |= ModifierOf(m.GetText());

        DeclarationKind kind;
        if (ctx.VAR() is not null)
        {
            kind = DeclarationKind.Var;
        }
        else if (ctx.CONST() is not null)
        {
            kind = DeclarationKind.Const;
            modifiers |= Modifiers.Const | Modifiers.Readonly;
        }
        else
        {
            kind = DeclarationKind.Typed;
        }

        return new VariableDeclaration
        {
            Span = SpanOf(ctx),
            Modifiers = modifiers,
            Kind = kind,
            Type = ctx.typeName() is { } t ? BuildTypeName(t) : null,
            Declarators = ctx.variableDeclarator().Select(d => new VariableDeclarator
            {
                Span = SpanOf(d),
                Name = d.identifier().GetText(),
                Initializer = d.expression() is { } e ? BuildExpression(e) : null,
            }).ToList(),
        };
    }

    private FunctionInfo BuildFunction(FunctionDeclarationContext ctx)
    {
        var modifiers = Modifiers.None;
        foreach (var m in ctx.functionModifier()) modifiers |= ModifierOf(m.GetText());

        var requires = new List<Expression>();
        var ensures = new List<Expression>();
        foreach (var contract in ctx.contractClause())
        {
            if (contract.REQUIRES() is not null) requires.Add(BuildExpression(contract.expression()));
            else ensures.Add(BuildExpression(contract.expression()));
        }

        return new FunctionInfo
        {
            Span = SpanOf(ctx),
            Name = ctx.identifier().GetText(),
            Modifiers = modifiers,
            ReturnType = ctx.functionHead().typeName() is { } t ? BuildTypeName(t) : null,
            Parameters = BuildParameters(ctx.parameterList()),
            Requires = requires,
            Ensures = ensures,
            Body = BuildBlock(ctx.block()),
        };
    }

    private IReadOnlyList<Parameter> BuildParameters(ParameterListContext? ctx)
    {
        if (ctx is null) return Array.Empty<Parameter>();
        var result = new List<Parameter>();
        bool seenParams = false;
        int thisCount = 0;
        foreach (var p in ctx.parameter())
        {
            if (seenParams)
            {
                throw Error(p, "paramsキーワードより後にパラメータを追加することはできません", ErrorCode.COULDNT_ADD_PARAMETERS_AFTER_PARMS_KEYWORD);
            }
            var mods = p.parameterModifier().Select(m => m.GetText()).ToHashSet();
            bool isRef = mods.Contains("ref");
            bool isParams = mods.Contains("params");
            bool isThis = mods.Contains("this");
            if (isRef && isParams)
            {
                throw Error(p, "paramsパラメータを参照渡しに設定することはできません。", ErrorCode.INCOMPLETE_FUNCTION_DEFINITION);
            }
            if (isRef && isThis)
            {
                throw Error(p, "拡張メソッドのレシーバにrefキーワードを使用することはできません", ErrorCode.INVALID_KEYWORD_CONBINATION);
            }
            if (isThis && ++thisCount > 1)
            {
                throw Error(p, "this修飾子は一つのメソッドに一つのみ設定可能です", ErrorCode.INVALID_ARGUMENT_FUNCTION);
            }
            seenParams |= isParams;
            result.Add(new Parameter
            {
                Span = SpanOf(p),
                Name = p.identifier().GetText(),
                Type = p.typeReference() is { } tr ? BuildTypeReference(tr) : null,
                IsRef = isRef,
                IsParams = isParams,
                IsThis = isThis,
                Default = p.expression() is { } d ? BuildExpression(d) : null,
            });
        }
        return result;
    }

    private ClassDeclaration BuildClass(ClassDeclarationContext ctx)
    {
        var modifiers = Modifiers.None;
        foreach (var m in ctx.declarationModifier()) modifiers |= ModifierOf(m.GetText());

        var fields = new List<VariableDeclaration>();
        var methods = new List<FunctionInfo>();
        foreach (var member in ctx.classMember())
        {
            switch (member)
            {
                case ClassMethodContext m:
                    methods.Add(BuildFunction(m.functionDeclaration()));
                    break;
                case ClassFieldContext f:
                    fields.Add(BuildVariableDeclaration(f.variableDeclaration()));
                    break;
                case ClassImplicitFieldContext f:
                    fields.Add(new VariableDeclaration
                    {
                        Span = SpanOf(f),
                        Kind = DeclarationKind.Var,
                        Declarators = new[]
                        {
                            new VariableDeclarator
                            {
                                Span = SpanOf(f),
                                Name = f.identifier().GetText(),
                                Initializer = f.expression() is { } e ? BuildExpression(e) : null,
                            },
                        },
                    });
                    break;
            }
        }

        return new ClassDeclaration
        {
            Span = SpanOf(ctx),
            Name = ctx.identifier().GetText(),
            Modifiers = modifiers,
            BaseClasses = ctx.qualifiedName().Select(BuildQualifiedName).ToList(),
            Fields = fields,
            Methods = methods,
        };
    }

    private EnumDeclaration BuildEnum(EnumDeclarationContext ctx)
    {
        var modifiers = Modifiers.None;
        foreach (var m in ctx.declarationModifier()) modifiers |= ModifierOf(m.GetText());
        return new EnumDeclaration
        {
            Span = SpanOf(ctx),
            Name = ctx.identifier().GetText(),
            Modifiers = modifiers,
            Members = BuildEnumMembers(ctx.enumBody()),
        };
    }

    private IReadOnlyList<EnumMember> BuildEnumMembers(EnumBodyContext ctx)
        => ctx.enumMember().Select(m => new EnumMember
        {
            Span = SpanOf(m),
            Name = m.identifier().GetText(),
            Value = m.expression() is { } e ? BuildExpression(e) : null,
        }).ToList();

    // =================================================================
    // 型
    // =================================================================

    private TypeSpec BuildTypeName(TypeNameContext ctx)
    {
        var prim = BuildPrimitiveType(ctx.primitiveType());
        bool nullable = ctx.QUESTION() is not null;
        return new TypeSpec
        {
            Span = prim.Span,
            Primitive = prim.Primitive,
            IsAny = prim.IsAny,
            Nullable = nullable || prim.IsAny || prim.Primitive == ValueKind.Void,
            DisplayName = prim.DisplayName + (nullable ? "?" : string.Empty),
        };
    }

    private TypeSpec BuildPrimitiveType(PrimitiveTypeContext ctx)
    {
        string text = ctx.GetText();
        ValueKind? kind = text switch
        {
            "string" => ValueKind.String,
            "number" => ValueKind.Number,
            "array" => ValueKind.Array,
            "bytes" => ValueKind.Bytes,
            "object" => ValueKind.Object,
            "bool" => ValueKind.Boolean,
            "void" => ValueKind.Void,
            "enum" => ValueKind.Enum,
            "delegate" => ValueKind.Delegate,
            _ => null,
        };
        return new TypeSpec { Span = SpanOf(ctx), Primitive = kind, IsAny = text == "variable", DisplayName = text };
    }

    private TypeSpec BuildTypeReference(TypeReferenceContext ctx)
    {
        if (ctx.typeName() is { } tn)
        {
            return BuildTypeName(tn);
        }
        var name = BuildQualifiedName(ctx.qualifiedName());
        bool nullable = ctx.QUESTION() is not null;
        return new TypeSpec
        {
            Span = SpanOf(ctx),
            QualifiedName = name,
            Nullable = nullable,
            DisplayName = string.Join('.', name) + (nullable ? "?" : string.Empty),
        };
    }

    // =================================================================
    // 式
    // =================================================================

    public Expression BuildExpression(ExpressionContext ctx)
    {
        var span = SpanOf(ctx);
        switch (ctx)
        {
            case PrimaryExpressionContext c:
                return BuildPrimary(c.primary());
            case MemberAccessExpressionContext c:
                return new MemberExpression { Span = SpanOf(c.memberName()), Target = BuildExpression(c.expression()), Name = c.memberName().GetText() };
            case NullConditionalMemberExpressionContext c:
                return new MemberExpression { Span = SpanOf(c.memberName()), Target = BuildExpression(c.expression()), Name = c.memberName().GetText(), NullConditional = true };
            case CallExpressionContext c:
                return new CallExpression
                {
                    Span = span,
                    Callee = BuildExpression(c.expression()),
                    Arguments = BuildArguments(c.argumentList()),
                };
            case IndexExpressionContext c:
                return new IndexExpression
                {
                    Span = span,
                    Target = BuildExpression(c.expression(0)),
                    Index = BuildExpression(c.expression(1)),
                    FromEnd = c.CARET() is not null,
                };
            case PostfixExpressionContext c:
                return new UnaryExpression
                {
                    Span = span,
                    Operator = c.op.Type == INC ? UnaryOperator.PostIncrement : UnaryOperator.PostDecrement,
                    Operand = BuildExpression(c.expression()),
                };
            case PowerExpressionContext c:
                return Binary(span, BinaryOperator.Power, c.expression(0), c.expression(1));
            case UnaryExpressionContext c:
                {
                    var operand = BuildExpression(c.expression());
                    // 数値リテラルの符号はここで畳み込みます
                    if (c.op.Type == MINUS && operand is LiteralExpression { Value: NumberValue n })
                    {
                        return new LiteralExpression { Span = span, Value = new NumberValue(-n.Value) };
                    }
                    return new UnaryExpression
                    {
                        Span = span,
                        Operator = c.op.Type switch
                        {
                            INC => UnaryOperator.PreIncrement,
                            DEC => UnaryOperator.PreDecrement,
                            PLUS => UnaryOperator.Plus,
                            MINUS => UnaryOperator.Minus,
                            BANG => UnaryOperator.Not,
                            _ => UnaryOperator.BitNot,
                        },
                        Operand = operand,
                    };
                }
            case MultiplicativeExpressionContext c:
                return Binary(span, c.op.Type switch { STAR => BinaryOperator.Multiply, SLASH => BinaryOperator.Divide, _ => BinaryOperator.Modulo }, c.expression(0), c.expression(1));
            case AdditiveExpressionContext c:
                return Binary(span, c.op.Type == PLUS ? BinaryOperator.Add : BinaryOperator.Subtract, c.expression(0), c.expression(1));
            case ShiftExpressionContext c:
                return Binary(span, c.op.Type == SHL ? BinaryOperator.ShiftLeft : BinaryOperator.ShiftRight, c.expression(0), c.expression(1));
            case RelationalExpressionContext c:
                return Binary(span, c.op.Type switch
                {
                    LT => BinaryOperator.Less,
                    GT => BinaryOperator.Greater,
                    LE => BinaryOperator.LessEqual,
                    _ => BinaryOperator.GreaterEqual,
                }, c.expression(0), c.expression(1));
            case IsExpressionContext c:
                return new IsExpression { Span = span, Value = BuildExpression(c.expression()), Type = BuildTypeTest(c.typeTest()), Negated = c.NOT() is not null };
            case AsExpressionContext c:
                return new AsExpression { Span = span, Value = BuildExpression(c.expression()), Type = BuildTypeTest(c.typeTest()) };
            case EqualityExpressionContext c:
                return Binary(span, c.op.Type is EQ or STRICT_EQ ? BinaryOperator.Equal : BinaryOperator.NotEqual, c.expression(0), c.expression(1));
            case BitAndExpressionContext c:
                return Binary(span, BinaryOperator.BitAnd, c.expression(0), c.expression(1));
            case BitXorExpressionContext c:
                return Binary(span, BinaryOperator.BitXor, c.expression(0), c.expression(1));
            case BitOrExpressionContext c:
                return Binary(span, BinaryOperator.BitOr, c.expression(0), c.expression(1));
            case LogicalAndExpressionContext c:
                return Binary(span, BinaryOperator.LogicalAnd, c.expression(0), c.expression(1));
            case LogicalOrExpressionContext c:
                return Binary(span, BinaryOperator.LogicalOr, c.expression(0), c.expression(1));
            case NullCoalescingExpressionContext c:
                return Binary(span, BinaryOperator.NullCoalescing, c.expression(0), c.expression(1));
            case ConditionalExpressionContext c:
                return new ConditionalExpression
                {
                    Span = span,
                    Condition = BuildExpression(c.expression(0)),
                    WhenTrue = BuildExpression(c.expression(1)),
                    WhenFalse = BuildExpression(c.expression(2)),
                };
            case AssignmentExpressionContext c:
                {
                    var target = BuildExpression(c.expression(0));
                    if (target is not (IdentifierExpression or MemberExpression or IndexExpression))
                    {
                        throw Error(c, "代入式の左辺には変数、プロパティまたは配列の要素を指定する必要があります", ErrorCode.INVALID_OPERAND);
                    }
                    BinaryOperator? op = c.assignmentOperator().Start.Type switch
                    {
                        ASSIGN => null,
                        ADD_ASSIGN => BinaryOperator.Add,
                        SUB_ASSIGN => BinaryOperator.Subtract,
                        MUL_ASSIGN => BinaryOperator.Multiply,
                        DIV_ASSIGN => BinaryOperator.Divide,
                        MOD_ASSIGN => BinaryOperator.Modulo,
                        AND_ASSIGN => BinaryOperator.BitAnd,
                        OR_ASSIGN => BinaryOperator.BitOr,
                        XOR_ASSIGN => BinaryOperator.BitXor,
                        POW_ASSIGN => BinaryOperator.Power,
                        SHL_ASSIGN => BinaryOperator.ShiftLeft,
                        SHR_ASSIGN => BinaryOperator.ShiftRight,
                        _ => BinaryOperator.NullCoalescing,
                    };
                    return new AssignmentExpression { Span = span, Operator = op, Target = target, Value = BuildExpression(c.expression(1)) };
                }
            case LambdaContext c:
                return BuildLambda(c.lambdaExpression());
            default:
                throw Error(ctx, "この式は解析できません");
        }
    }

    private Expression BuildTypeTest(TypeTestContext ctx)
    {
        if (ctx.NULL() is not null)
        {
            return new LiteralExpression { Span = SpanOf(ctx), Value = AliceValue.Null };
        }
        return new TypeExpression { Span = SpanOf(ctx), Type = BuildTypeReference(ctx.typeReference()) };
    }

    private BinaryExpression Binary(SourceSpan span, BinaryOperator op, ExpressionContext left, ExpressionContext right)
        => new() { Span = span, Operator = op, Left = BuildExpression(left), Right = BuildExpression(right) };

    private Expression BuildLambda(LambdaExpressionContext ctx)
    {
        var lp = ctx.lambdaParameters();
        IReadOnlyList<Parameter> parameters;
        if (lp.identifier() is { } single)
        {
            string name = single.GetText();
            parameters = name == "_"
                ? Array.Empty<Parameter>()
                : new[] { new Parameter { Span = SpanOf(single), Name = name } };
        }
        else
        {
            parameters = BuildParameters(lp.parameterList());
            // (_) => ... は引数なしのラムダ式を表します
            if (parameters.Count == 1 && parameters[0].Name == "_" && parameters[0].Type is null)
            {
                parameters = Array.Empty<Parameter>();
            }
        }

        var info = new FunctionInfo
        {
            Span = SpanOf(ctx),
            Parameters = parameters,
            Body = ctx.block() is { } b ? BuildBlock(b) : null,
            ExpressionBody = ctx.expression() is { } e ? BuildExpression(e) : null,
            IsLambda = true,
        };
        return new FunctionExpression { Span = info.Span, Function = info };
    }

    private Expression BuildPrimary(PrimaryContext ctx)
    {
        var span = SpanOf(ctx);
        switch (ctx)
        {
            case LiteralPrimaryContext c:
                return BuildLiteral(c.literal());
            case IdentifierPrimaryContext c:
                return new IdentifierExpression { Span = span, Name = c.identifier().GetText() };
            case ThisPrimaryContext:
                return new ThisExpression { Span = span };
            case ReturnValuePrimaryContext:
                return new ReturnValueExpression { Span = span };
            case TypePrimaryContext c:
                return new TypeExpression { Span = span, Type = BuildPrimitiveType(c.primitiveType()) };
            case ParenthesizedPrimaryContext c:
                return BuildExpression(c.expression());
            case ArrayPrimaryContext c:
                return new ArrayExpression
                {
                    Span = span,
                    Elements = c.arrayElement().Select(e => e switch
                    {
                        KeyedElementContext k => new ArrayElement { Span = SpanOf(k), Kind = ArrayElementKind.Keyed, Key = BuildExpression(k.expression(0)), Value = BuildExpression(k.expression(1)) },
                        SpreadElementContext s => new ArrayElement { Span = SpanOf(s), Kind = ArrayElementKind.Spread, Value = BuildExpression(s.expression()) },
                        PlainElementContext p => new ArrayElement { Span = SpanOf(p), Kind = ArrayElementKind.Plain, Value = BuildExpression(p.expression()) },
                        _ => throw Error(e, "配列の要素を解析できません"),
                    }).ToList(),
                };
            case NewPrimaryContext c:
                return new NewExpression
                {
                    Span = span,
                    TypeName = BuildQualifiedName(c.qualifiedName()),
                    Arguments = BuildArguments(c.argumentList()),
                };
            case DelegatePrimaryContext c:
                {
                    var info = new FunctionInfo
                    {
                        Span = span,
                        Parameters = BuildParameters(c.parameterList()),
                        Body = BuildBlock(c.block()),
                        IsLambda = false,
                    };
                    return new FunctionExpression { Span = span, Function = info };
                }
            case EnumPrimaryContext c:
                return new EnumExpression { Span = span, Members = BuildEnumMembers(c.enumBody()) };
            default:
                throw Error(ctx, "この式は解析できません");
        }
    }

    private IReadOnlyList<Argument> BuildArguments(ArgumentListContext? ctx)
        => ctx is null ? Array.Empty<Argument>() : ctx.argument().Select(BuildArgument).ToList();

    private Argument BuildArgument(ArgumentContext ctx) => ctx switch
    {
        NamedArgumentContext n => new Argument { Span = SpanOf(n), Kind = ArgumentKind.Named, Name = n.identifier().GetText(), Value = BuildExpression(n.expression()) },
        RefArgumentContext r => new Argument { Span = SpanOf(r), Kind = ArgumentKind.Ref, Value = BuildExpression(r.expression()) },
        SpreadArgumentContext s => new Argument { Span = SpanOf(s), Kind = ArgumentKind.Spread, Value = BuildExpression(s.expression()) },
        PositionalArgumentContext p => new Argument { Span = SpanOf(p), Kind = ArgumentKind.Positional, Value = BuildExpression(p.expression()) },
        _ => throw Error(ctx, "引数を解析できません"),
    };

    // =================================================================
    // リテラル
    // =================================================================

    private Expression BuildLiteral(LiteralContext ctx)
    {
        var token = ctx.Start;
        var span = SpanOf(token);
        string text = token.Text;
        switch (token.Type)
        {
            case NUMBER:
                return new LiteralExpression { Span = span, Value = NumberValue.Of(ParseDecimal(text, span)) };
            case HEX_NUMBER:
                return new LiteralExpression { Span = span, Value = NumberValue.Of(ParseRadix(text, 16, span)) };
            case OCT_NUMBER:
                return new LiteralExpression { Span = span, Value = NumberValue.Of(ParseRadix(text, 8, span)) };
            case BIN_NUMBER:
                return new LiteralExpression { Span = span, Value = NumberValue.Of(ParseRadix(text, 2, span)) };
            case STRING:
                return new LiteralExpression { Span = span, Value = new StringValue(Unescape(text[1..^1], span, false)) };
            case VERBATIM_STRING:
                return new LiteralExpression { Span = span, Value = new StringValue(text[2..^1].Replace("\"\"", "\"")) };
            case UTF8_STRING:
                return new LiteralExpression { Span = span, Value = new BytesValue(Encoding.UTF8.GetBytes(Unescape(text[3..^1], span, false))) };
            case INTERP_STRING:
                return BuildInterpolatedString(text, token, span);
            case TRUE:
                return new LiteralExpression { Span = span, Value = AliceValue.True };
            case FALSE:
                return new LiteralExpression { Span = span, Value = AliceValue.False };
            case NULL:
                return new LiteralExpression { Span = span, Value = AliceValue.Null };
            default:
                throw Error(ctx, "リテラルを解析できません");
        }
    }

    private static void CheckUnderscores(string digits, SourceSpan span)
    {
        if (digits.StartsWith('_') || digits.EndsWith('_') || digits.Contains("_.") || digits.Contains("._"))
        {
            throw new AliceSyntaxException("数値リテラルの先頭・末尾または小数点の前後にアンダースコア(_)を含めることはできません", span, ErrorCode.INVALID_NUMERIC_REPRESENTATION);
        }
    }

    private static double ParseDecimal(string text, SourceSpan span)
    {
        CheckUnderscores(text, span);
        string cleaned = text.Replace("_", string.Empty);
        if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            throw new AliceSyntaxException("無効な数値表現です", span, ErrorCode.INVALID_NUMERIC_REPRESENTATION);
        }
        return value;
    }

    private static double ParseRadix(string text, int radix, SourceSpan span)
    {
        string digits = text.Substring(2);
        CheckUnderscores(digits, span);
        digits = digits.Replace("_", string.Empty);
        try
        {
            return Convert.ToInt64(digits, radix);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new AliceSyntaxException("無効な数値表現です", span, ErrorCode.INVALID_NUMERIC_REPRESENTATION);
        }
    }

    /// <summary>エスケープシーケンスを処理します</summary>
    internal static string Unescape(string s, SourceSpan span, bool interpolated)
    {
        if (s.IndexOf('\\') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != '\\' || i + 1 >= s.Length)
            {
                sb.Append(c);
                continue;
            }
            char e = s[++i];
            switch (e)
            {
                case '0': sb.Append('\0'); break;
                case 'a': sb.Append('\a'); break;
                case 'b': sb.Append('\b'); break;
                case 'e': sb.Append('\u001b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'v': sb.Append('\v'); break;
                case '\\': sb.Append('\\'); break;
                case '"': sb.Append('"'); break;
                case '\'': sb.Append('\''); break;
                case '{' when interpolated: sb.Append('{'); break;
                case '}' when interpolated: sb.Append('}'); break;
                case 'u':
                    sb.Append(ReadHex(s, ref i, 4, 4, span, false));
                    break;
                case 'x':
                    sb.Append(ReadHex(s, ref i, 1, 4, span, false));
                    break;
                case 'U':
                    sb.Append(ReadHex(s, ref i, 8, 8, span, true));
                    break;
                default:
                    throw new AliceSyntaxException($"`\\{e}`は認識できないエスケープ文字です", span, ErrorCode.UNKNOWN_ESCAPE_CHAR);
            }
        }
        return sb.ToString();
    }

    private static string ReadHex(string s, ref int i, int min, int max, SourceSpan span, bool utf32)
    {
        int start = i + 1;
        int len = 0;
        while (len < max && start + len < s.Length && Uri.IsHexDigit(s[start + len])) len++;
        if (len < min)
        {
            throw new AliceSyntaxException("Unicodeエスケープシーケンスが不正です", span, ErrorCode.UNKNOWN_ESCAPE_CHAR);
        }
        int code = Convert.ToInt32(s.Substring(start, len), 16);
        i = start + len - 1;
        return utf32 ? char.ConvertFromUtf32(code) : ((char)code).ToString();
    }

    /// <summary>$"...{式}..." 形式の文字列補間を解析します</summary>
    private Expression BuildInterpolatedString(string text, IToken token, SourceSpan span)
    {
        string body = text[2..^1];
        int bodyColumn = token.Column + 2; // '$' と引用符の分
        var parts = new List<object>();
        var literal = new StringBuilder();

        void FlushLiteral()
        {
            if (literal.Length > 0)
            {
                parts.Add(Unescape(literal.ToString(), span, true));
                literal.Clear();
            }
        }

        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c == '\\' && i + 1 < body.Length)
            {
                literal.Append(c).Append(body[++i]);
                continue;
            }
            if (c == '{' && i + 1 < body.Length && body[i + 1] == '{')
            {
                literal.Append("\\{");
                i++;
                continue;
            }
            if (c == '}' && i + 1 < body.Length && body[i + 1] == '}')
            {
                literal.Append("\\}");
                i++;
                continue;
            }
            if (c == '}')
            {
                throw new AliceSyntaxException("終端の波括弧は不要です", span, ErrorCode.UNNEED_TO_BRACKETS);
            }
            if (c != '{')
            {
                literal.Append(c);
                continue;
            }

            // 対応する閉じ波括弧を探します (入れ子の括弧・文字列を考慮)
            int depth = 1;
            int j = i + 1;
            char quote = '\0';
            for (; j < body.Length; j++)
            {
                char d = body[j];
                if (quote != '\0')
                {
                    if (d == '\\') { j++; continue; }
                    if (d == quote) quote = '\0';
                    continue;
                }
                if (d == '"' || d == '\'') { quote = d; continue; }
                if (d == '{') depth++;
                else if (d == '}' && --depth == 0) break;
            }
            if (depth != 0)
            {
                throw new AliceSyntaxException("波括弧が不足しています", span, ErrorCode.NEED_BRACKETS);
            }

            FlushLiteral();
            string code = body.Substring(i + 1, j - i - 1);
            if (string.IsNullOrWhiteSpace(code))
            {
                throw new AliceSyntaxException("文字列補間の式が空です", span, ErrorCode.INVALID_SYNTAX);
            }
            parts.Add(ScriptParser.ParseExpression(code, m_file, token.Line, bodyColumn + i + 1));
            i = j;
        }
        FlushLiteral();

        if (parts.Count == 1 && parts[0] is string only)
        {
            return new LiteralExpression { Span = span, Value = new StringValue(only) };
        }
        return new InterpolatedStringExpression { Span = span, Parts = parts };
    }
}
