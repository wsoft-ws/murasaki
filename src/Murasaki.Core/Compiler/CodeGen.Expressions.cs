using System.Reflection.Emit;
using Murasaki.Ast;
using Murasaki.Runtime;

namespace Murasaki.Compiler;

internal sealed partial class CodeGen
{
    // =================================================================
    // 条件式
    // =================================================================

    /// <summary>式を評価し、真理値 (int32) を積みます</summary>
    private void EmitCondition(Expression expression)
    {
        switch (expression)
        {
            case BinaryExpression { Operator: BinaryOperator.LogicalAnd } and:
                {
                    var no = IL.DefineLabel();
                    var end = IL.DefineLabel();
                    EmitCondition(and.Left);
                    IL.Emit(OpCodes.Brfalse, no);
                    EmitCondition(and.Right);
                    IL.Emit(OpCodes.Br, end);
                    IL.MarkLabel(no);
                    IL.Emit(OpCodes.Ldc_I4_0);
                    IL.MarkLabel(end);
                    return;
                }
            case BinaryExpression { Operator: BinaryOperator.LogicalOr } or:
                {
                    var yes = IL.DefineLabel();
                    var end = IL.DefineLabel();
                    EmitCondition(or.Left);
                    IL.Emit(OpCodes.Brtrue, yes);
                    EmitCondition(or.Right);
                    IL.Emit(OpCodes.Br, end);
                    IL.MarkLabel(yes);
                    IL.Emit(OpCodes.Ldc_I4_1);
                    IL.MarkLabel(end);
                    return;
                }
            case BinaryExpression bin when bin.Operator is BinaryOperator.Less or BinaryOperator.LessEqual
                or BinaryOperator.Greater or BinaryOperator.GreaterEqual or BinaryOperator.Equal or BinaryOperator.NotEqual:
                LdInterp();
                LdInt((int)bin.Operator);
                EmitExpression(bin.Left);
                EmitExpression(bin.Right);
                MarkPosition(bin);
                Call(nameof(RuntimeOps.BinaryCondition));
                return;
            case UnaryExpression { Operator: UnaryOperator.Not } not:
                EmitCondition(not.Operand);
                IL.Emit(OpCodes.Ldc_I4_0);
                IL.Emit(OpCodes.Ceq);
                return;
            case LiteralExpression { Value: BooleanValue b }:
                LdBool(b.Value);
                return;
            default:
                EmitExpression(expression);
                IL.Emit(OpCodes.Callvirt, s_asBool);
                return;
        }
    }

    // =================================================================
    // 式
    // =================================================================

    /// <summary>式を評価し、AliceValue を積みます</summary>
    private void EmitExpression(Expression expression)
    {
        switch (expression)
        {
            case LiteralExpression lit:
                EmitConstant(lit.Value);
                break;
            case IdentifierExpression id:
                EmitLoadName(ResolutionOf(id), id);
                break;
            case BinaryExpression bin:
                EmitBinary(bin);
                break;
            case CallExpression call:
                EmitCall(call);
                break;
            case MemberExpression m:
                {
                    var end = IL.DefineLabel();
                    var target = Temp(typeof(AliceValue));
                    EmitExpression(m.Target);
                    IL.Emit(OpCodes.Stloc, target);
                    if (m.NullConditional) EmitNullShortCircuit(target, end);
                    MarkPosition(m);
                    LdInterp();
                    IL.Emit(OpCodes.Ldloc, target);
                    Release(target);
                    IL.Emit(OpCodes.Ldstr, m.Name);
                    Call(nameof(RuntimeOps.GetMember));
                    IL.MarkLabel(end);
                    break;
                }
            case AssignmentExpression assign:
                EmitAssignment(assign);
                break;
            case UnaryExpression u:
                EmitUnary(u);
                break;
            case IndexExpression ix:
                EmitExpression(ix.Target);
                EmitExpression(ix.Index);
                LdBool(ix.FromEnd);
                MarkPosition(ix);
                Call(nameof(RuntimeOps.GetIndex));
                break;
            case InterpolatedStringExpression interp:
                LdInt(interp.Parts.Count);
                IL.Emit(OpCodes.Newarr, typeof(string));
                for (int i = 0; i < interp.Parts.Count; i++)
                {
                    IL.Emit(OpCodes.Dup);
                    LdInt(i);
                    if (interp.Parts[i] is string s)
                    {
                        IL.Emit(OpCodes.Ldstr, s);
                    }
                    else
                    {
                        EmitExpression((Expression)interp.Parts[i]);
                        IL.Emit(OpCodes.Callvirt, s_asString);
                    }
                    IL.Emit(OpCodes.Stelem_Ref);
                }
                Call(nameof(RuntimeOps.Interpolate));
                break;
            case ConditionalExpression cond:
                {
                    var otherwise = IL.DefineLabel();
                    var end = IL.DefineLabel();
                    EmitCondition(cond.Condition);
                    IL.Emit(OpCodes.Brfalse, otherwise);
                    EmitExpression(cond.WhenTrue);
                    IL.Emit(OpCodes.Br, end);
                    IL.MarkLabel(otherwise);
                    EmitExpression(cond.WhenFalse);
                    IL.MarkLabel(end);
                    break;
                }
            case ArrayExpression arr:
                EmitArray(arr);
                break;
            case FunctionExpression fe:
                {
                    var target = m_binder.Functions[fe.Function];
                    IL.Emit(OpCodes.Ldsfld, TemplateField(target));
                    LdDyn();
                    EmitEnvironments(target);
                    Call(nameof(RuntimeOps.Lambda));
                    break;
                }
            case NewExpression ne:
                {
                    var resolved = Temp(typeof(AliceValue));
                    EmitQualified(ResolutionOf(ne), ne.TypeName);
                    IL.Emit(OpCodes.Stloc, resolved);
                    LdInterp();
                    IL.Emit(OpCodes.Ldloc, resolved);
                    Release(resolved);
                    IL.Emit(OpCodes.Ldstr, string.Join('.', ne.TypeName));
                    EmitArguments(ne.Arguments, ne);
                    MarkPosition(ne);
                    Call(nameof(RuntimeOps.New));
                    break;
                }
            case ThisExpression:
                LdDyn();
                Call(nameof(RuntimeOps.This));
                break;
            case ReturnValueExpression rv:
                if (m_ctx.InEnsures)
                {
                    IL.Emit(OpCodes.Ldloc, m_ctx.Result);
                }
                else
                {
                    LdFile();
                    LdPosition(rv);
                    Call(nameof(RuntimeOps.ReturnOutsideEnsures));
                    EmitFailValue();
                }
                break;
            case TypeExpression te:
                EmitResolveType(te.Type);
                Call(nameof(RuntimeOps.TypeValueOf));
                break;
            case IsExpression ie:
                EmitExpression(ie.Value);
                EmitExpression(ie.Type);
                LdBool(ie.Negated);
                Call(nameof(RuntimeOps.Is));
                break;
            case AsExpression ae:
                EmitExpression(ae.Value);
                EmitExpression(ae.Type);
                Call(nameof(RuntimeOps.As));
                break;
            case EnumExpression ee:
                EmitEnum(string.Empty, ee.Members);
                break;
            default:
                IL.Emit(OpCodes.Ldstr, "この式は評価できません");
                LdInt((int)ErrorCode.COULDNT_PARSE);
                IL.Emit(OpCodes.Ldnull);
                IL.Emit(OpCodes.Ldnull);
                IL.Emit(OpCodes.Newobj, typeof(AliceException).GetConstructor(new[] { typeof(string), typeof(int), typeof(SourceSpan?), typeof(Exception) })!);
                EmitFailValue();
                break;
        }
    }

    /// <summary>target が null の場合、null を積んで end に分岐します</summary>
    private void EmitNullShortCircuit(LocalBuilder target, Label end)
    {
        var notNull = IL.DefineLabel();
        IL.Emit(OpCodes.Ldloc, target);
        IL.Emit(OpCodes.Callvirt, s_isNull);
        IL.Emit(OpCodes.Brfalse, notNull);
        LdNull();
        IL.Emit(OpCodes.Br, end);
        IL.MarkLabel(notNull);
    }

    private void EmitBinary(BinaryExpression bin)
    {
        switch (bin.Operator)
        {
            case BinaryOperator.LogicalAnd:
            case BinaryOperator.LogicalOr:
                EmitCondition(bin);
                Call(nameof(RuntimeOps.FromBool));
                return;
            case BinaryOperator.NullCoalescing:
                {
                    var end = IL.DefineLabel();
                    EmitExpression(bin.Left);
                    IL.Emit(OpCodes.Dup);
                    IL.Emit(OpCodes.Callvirt, s_isNull);
                    IL.Emit(OpCodes.Brfalse, end);
                    IL.Emit(OpCodes.Pop);
                    EmitExpression(bin.Right);
                    IL.MarkLabel(end);
                    return;
                }
            case BinaryOperator.Add:
            case BinaryOperator.Subtract:
            case BinaryOperator.Multiply:
                LdInterp();
                EmitExpression(bin.Left);
                EmitExpression(bin.Right);
                MarkPosition(bin);
                Call(bin.Operator switch
                {
                    BinaryOperator.Add => nameof(RuntimeOps.Add),
                    BinaryOperator.Subtract => nameof(RuntimeOps.Subtract),
                    _ => nameof(RuntimeOps.Multiply),
                });
                return;
            default:
                LdInterp();
                LdInt((int)bin.Operator);
                EmitExpression(bin.Left);
                EmitExpression(bin.Right);
                MarkPosition(bin);
                Call(nameof(RuntimeOps.Binary));
                return;
        }
    }

    private void EmitUnary(UnaryExpression u)
    {
        if (u.Operator is not (UnaryOperator.PreIncrement or UnaryOperator.PreDecrement or UnaryOperator.PostIncrement or UnaryOperator.PostDecrement))
        {
            LdInt((int)u.Operator);
            EmitExpression(u.Operand);
            MarkPosition(u);
            Call(nameof(RuntimeOps.Unary));
            return;
        }
        bool increment = u.Operator is UnaryOperator.PreIncrement or UnaryOperator.PostIncrement;
        bool prefix = u.Operator is UnaryOperator.PreIncrement or UnaryOperator.PreDecrement;
        var current = Temp(typeof(AliceValue));
        var updated = Temp(typeof(AliceValue));
        EmitUpdate(u.Operand, u,
            () =>
            {
                IL.Emit(OpCodes.Stloc, current);
                IL.Emit(OpCodes.Ldloc, current);
                LdBool(increment);
                MarkPosition(u);
                Call(nameof(RuntimeOps.Step));
                IL.Emit(OpCodes.Stloc, updated);
                IL.Emit(OpCodes.Ldloc, updated);
            });
        // EmitUpdate は代入した値 (updated) を積みます
        IL.Emit(OpCodes.Pop);
        IL.Emit(OpCodes.Ldloc, prefix ? updated : current);
        Release(current);
        Release(updated);
    }

    /// <summary>
    /// 左辺値の現在の値を読み、compute で新しい値を計算して代入します。
    /// compute は現在の値をスタックから受け取り、新しい値を積みます。代入した値が積まれます。
    /// </summary>
    private void EmitUpdate(Expression target, Node node, Action compute, Label? skip = null)
    {
        var result = Temp(typeof(AliceValue));
        switch (target)
        {
            case IdentifierExpression id:
                {
                    var slot = Temp(typeof(Variable));
                    EmitLoadVariable(ResolutionOf(id), id);
                    IL.Emit(OpCodes.Stloc, slot);
                    IL.Emit(OpCodes.Ldloc, slot);
                    IL.Emit(OpCodes.Callvirt, s_getValue);
                    compute();
                    IL.Emit(OpCodes.Stloc, result);
                    MarkPosition(node);
                    IL.Emit(OpCodes.Ldloc, slot);
                    IL.Emit(OpCodes.Ldloc, result);
                    IL.Emit(OpCodes.Callvirt, s_assign);
                    Release(slot);
                    break;
                }
            case MemberExpression m:
                {
                    var obj = Temp(typeof(AliceValue));
                    EmitExpression(m.Target);
                    IL.Emit(OpCodes.Stloc, obj);
                    MarkPosition(m);
                    LdInterp();
                    IL.Emit(OpCodes.Ldloc, obj);
                    IL.Emit(OpCodes.Ldstr, m.Name);
                    Call(nameof(RuntimeOps.GetMember));
                    compute();
                    IL.Emit(OpCodes.Stloc, result);
                    MarkPosition(node);
                    LdInterp();
                    IL.Emit(OpCodes.Ldloc, obj);
                    IL.Emit(OpCodes.Ldstr, m.Name);
                    IL.Emit(OpCodes.Ldloc, result);
                    Call(nameof(RuntimeOps.SetMember));
                    Release(obj);
                    break;
                }
            case IndexExpression ix:
                {
                    var container = Temp(typeof(AliceValue));
                    var index = Temp(typeof(AliceValue));
                    EmitExpression(ix.Target);
                    IL.Emit(OpCodes.Stloc, container);
                    EmitExpression(ix.Index);
                    IL.Emit(OpCodes.Stloc, index);
                    IL.Emit(OpCodes.Ldloc, container);
                    IL.Emit(OpCodes.Ldloc, index);
                    LdBool(ix.FromEnd);
                    MarkPosition(ix);
                    Call(nameof(RuntimeOps.GetIndex));
                    compute();
                    IL.Emit(OpCodes.Stloc, result);
                    MarkPosition(node);
                    IL.Emit(OpCodes.Ldloc, container);
                    IL.Emit(OpCodes.Ldloc, index);
                    LdBool(ix.FromEnd);
                    IL.Emit(OpCodes.Ldloc, result);
                    Call(nameof(RuntimeOps.SetIndex));
                    Release(container);
                    Release(index);
                    break;
                }
            default:
                LdFile();
                LdPosition(node);
                Call(nameof(RuntimeOps.NotAssignable));
                EmitFailValue();
                IL.Emit(OpCodes.Stloc, result);
                break;
        }
        IL.Emit(OpCodes.Ldloc, result);
        Release(result);
    }

    private void EmitAssignment(AssignmentExpression assign)
    {
        if (assign.Operator is { } op)
        {
            // 複合代入
            var current = Temp(typeof(AliceValue));
            var right = Temp(typeof(AliceValue));
            EmitUpdate(assign.Target, assign, () =>
            {
                IL.Emit(OpCodes.Stloc, current);
                if (op == BinaryOperator.NullCoalescing)
                {
                    var isNull = IL.DefineLabel();
                    var end = IL.DefineLabel();
                    IL.Emit(OpCodes.Ldloc, current);
                    IL.Emit(OpCodes.Callvirt, s_isNull);
                    IL.Emit(OpCodes.Brtrue, isNull);
                    IL.Emit(OpCodes.Ldloc, current);
                    IL.Emit(OpCodes.Br, end);
                    IL.MarkLabel(isNull);
                    EmitExpression(assign.Value);
                    Call(nameof(RuntimeOps.Normalize));
                    IL.MarkLabel(end);
                    return;
                }
                EmitExpression(assign.Value);
                IL.Emit(OpCodes.Stloc, right);
                LdInterp();
                LdInt((int)op);
                IL.Emit(OpCodes.Ldloc, current);
                IL.Emit(OpCodes.Ldloc, right);
                MarkPosition(assign);
                Call(nameof(RuntimeOps.Binary));
            });
            Release(current);
            Release(right);
            return;
        }

        var value = Temp(typeof(AliceValue));
        switch (assign.Target)
        {
            case IdentifierExpression id:
                {
                    var r = ResolutionOf(id);
                    EmitExpression(assign.Value);
                    Call(nameof(RuntimeOps.Normalize));
                    IL.Emit(OpCodes.Stloc, value);
                    var end = IL.DefineLabel();
                    var found = IL.DefineLabel();
                    MarkPosition(assign);
                    EmitSteps(r, found);
                    if (r.ImplicitDeclaration is { } sym)
                    {
                        // #unneed_var: 見つからなければ現在のスコープに宣言します
                        EmitSite(r.Name);
                        LdInterp();
                        LdDyn();
                        Call(nameof(RuntimeOps.TryLoadVariable));
                        IL.Emit(OpCodes.Dup);
                        IL.Emit(OpCodes.Brtrue, found);
                        IL.Emit(OpCodes.Pop);
                        EmitSite(r.Name);
                        LdDyn();
                        Call(nameof(RuntimeOps.CheckDeclarable));
                        var slot = Temp(typeof(Variable));
                        IL.Emit(OpCodes.Ldloc, value);
                        IL.Emit(OpCodes.Newobj, s_newVariable);
                        IL.Emit(OpCodes.Stloc, slot);
                        StoreSymbol(sym, slot);
                        Release(slot);
                        IL.Emit(OpCodes.Br, end);
                    }
                    else
                    {
                        EmitSite(r.Name);
                        LdInterp();
                        LdDyn();
                        IL.Emit(OpCodes.Ldloc, value);
                        LdBool(m_settings.UnneedVarKeyword);
                        Call(nameof(RuntimeOps.AssignName));
                        IL.Emit(OpCodes.Br, end);
                    }
                    IL.MarkLabel(found);
                    IL.Emit(OpCodes.Ldloc, value);
                    IL.Emit(OpCodes.Callvirt, s_assign);
                    IL.MarkLabel(end);
                    break;
                }
            case MemberExpression m:
                {
                    var obj = Temp(typeof(AliceValue));
                    EmitExpression(m.Target);
                    IL.Emit(OpCodes.Stloc, obj);
                    EmitExpression(assign.Value);
                    Call(nameof(RuntimeOps.Normalize));
                    IL.Emit(OpCodes.Stloc, value);
                    MarkPosition(assign);
                    LdInterp();
                    IL.Emit(OpCodes.Ldloc, obj);
                    IL.Emit(OpCodes.Ldstr, m.Name);
                    IL.Emit(OpCodes.Ldloc, value);
                    Call(nameof(RuntimeOps.SetMember));
                    Release(obj);
                    break;
                }
            case IndexExpression ix:
                {
                    var container = Temp(typeof(AliceValue));
                    var index = Temp(typeof(AliceValue));
                    EmitExpression(ix.Target);
                    IL.Emit(OpCodes.Stloc, container);
                    EmitExpression(ix.Index);
                    IL.Emit(OpCodes.Stloc, index);
                    EmitExpression(assign.Value);
                    Call(nameof(RuntimeOps.Normalize));
                    IL.Emit(OpCodes.Stloc, value);
                    MarkPosition(assign);
                    IL.Emit(OpCodes.Ldloc, container);
                    IL.Emit(OpCodes.Ldloc, index);
                    LdBool(ix.FromEnd);
                    IL.Emit(OpCodes.Ldloc, value);
                    Call(nameof(RuntimeOps.SetIndex));
                    Release(container);
                    Release(index);
                    break;
                }
            default:
                LdFile();
                LdPosition(assign);
                Call(nameof(RuntimeOps.NotAssignable));
                IL.Emit(OpCodes.Throw);
                break;
        }
        IL.Emit(OpCodes.Ldloc, value);
        Release(value);
    }

    private void EmitArray(ArrayExpression arr)
    {
        IL.Emit(OpCodes.Newobj, s_newArray);
        foreach (var e in arr.Elements)
        {
            IL.Emit(OpCodes.Dup);
            switch (e.Kind)
            {
                case ArrayElementKind.Plain:
                    EmitExpression(e.Value);
                    Call(nameof(RuntimeOps.ArrayAdd));
                    break;
                case ArrayElementKind.Spread:
                    {
                        var array = Temp(typeof(ArrayValue));
                        IL.Emit(OpCodes.Stloc, array);
                        LdInterp();
                        IL.Emit(OpCodes.Ldloc, array);
                        Release(array);
                        EmitExpression(e.Value);
                        Call(nameof(RuntimeOps.ArraySpread));
                        break;
                    }
                case ArrayElementKind.Keyed:
                    EmitExpression(e.Key!);
                    if (e.Key is IdentifierExpression keyId && ResolutionOf(keyId).HasNoSymbols)
                    {
                        EmitSite(keyId.Name);
                        LdInterp();
                        LdDyn();
                        Call(nameof(RuntimeOps.KeyName));
                    }
                    EmitExpression(e.Value);
                    Call(nameof(RuntimeOps.ArrayKeyed));
                    break;
            }
        }
    }

    // =================================================================
    // 関数呼び出し
    // =================================================================

    private void EmitCall(CallExpression call)
    {
        switch (call.Callee)
        {
            case MemberExpression m:
                {
                    var end = IL.DefineLabel();
                    var target = Temp(typeof(AliceValue));
                    EmitExpression(m.Target);
                    IL.Emit(OpCodes.Stloc, target);
                    if (m.NullConditional) EmitNullShortCircuit(target, end);
                    LdInterp();
                    IL.Emit(OpCodes.Ldloc, target);
                    Release(target);
                    IL.Emit(OpCodes.Ldstr, m.Name);
                    EmitArguments(call.Arguments, call);
                    MarkPosition(call);
                    Call(nameof(RuntimeOps.InvokeMember));
                    IL.MarkLabel(end);
                    break;
                }
            case IdentifierExpression id:
                LdInterp();
                EmitLoadName(ResolutionOf(id), call, nameof(RuntimeOps.LoadCallee));
                EmitArguments(call.Arguments, call);
                MarkPosition(call);
                Call(nameof(RuntimeOps.Invoke));
                break;
            default:
                LdInterp();
                EmitExpression(call.Callee);
                EmitArguments(call.Arguments, call);
                MarkPosition(call);
                Call(nameof(RuntimeOps.Invoke));
                break;
        }
    }

    /// <summary>呼び出しの引数 (CallArguments) を積みます</summary>
    private void EmitArguments(IReadOnlyList<Argument> arguments, Node callSite)
    {
        if (arguments.All(a => a.Kind == ArgumentKind.Positional))
        {
            LdInt(arguments.Count);
            IL.Emit(OpCodes.Newarr, typeof(AliceValue));
            for (int i = 0; i < arguments.Count; i++)
            {
                IL.Emit(OpCodes.Dup);
                LdInt(i);
                EmitExpression(arguments[i].Value);
                IL.Emit(OpCodes.Stelem_Ref);
            }
            LdDyn();
            LdFile();
            LdPosition(callSite);
            Call(nameof(RuntimeOps.Arguments));
            return;
        }

        Call(nameof(RuntimeOps.NewArguments));
        foreach (var arg in arguments)
        {
            switch (arg.Kind)
            {
                case ArgumentKind.Positional:
                    EmitExpression(arg.Value);
                    IL.Emit(OpCodes.Callvirt, s_builderAdd);
                    break;
                case ArgumentKind.Spread:
                    EmitExpression(arg.Value);
                    IL.Emit(OpCodes.Callvirt, s_builderSpread);
                    break;
                case ArgumentKind.Named:
                    IL.Emit(OpCodes.Ldstr, arg.Name!);
                    EmitExpression(arg.Value);
                    IL.Emit(OpCodes.Callvirt, s_builderNamed);
                    break;
                case ArgumentKind.Ref:
                    EmitRefSlot(arg.Value);
                    IL.Emit(OpCodes.Callvirt, s_builderRef);
                    break;
            }
        }
        LdDyn();
        LdFile();
        LdPosition(callSite);
        IL.Emit(OpCodes.Ldnull);
        IL.Emit(OpCodes.Callvirt, s_builderBuild);
    }

    /// <summary>ref 引数として渡す変数の格納場所を積みます</summary>
    private void EmitRefSlot(Expression expression)
    {
        switch (expression)
        {
            case IdentifierExpression id:
                EmitLoadVariable(ResolutionOf(id), id);
                break;
            case MemberExpression m:
                EmitExpression(m.Target);
                IL.Emit(OpCodes.Ldstr, m.Name);
                LdFile();
                LdPosition(expression);
                Call(nameof(RuntimeOps.MemberSlot));
                break;
            default:
                LdFile();
                LdPosition(expression);
                Call(nameof(RuntimeOps.RefNotVariable));
                IL.Emit(OpCodes.Throw);
                IL.Emit(OpCodes.Ldnull);
                break;
        }
    }
}
