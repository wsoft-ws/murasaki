using System.Reflection.Emit;
using Murasaki.Ast;
using Murasaki.Runtime;

namespace Murasaki.Compiler;

internal sealed partial class CodeGen
{
    // =================================================================
    // 文
    // =================================================================

    /// <summary>文の並びを生成します (関数宣言は先に定義します)</summary>
    private void EmitStatements(IReadOnlyList<Statement> statements, CScope scope)
    {
        foreach (var s in statements)
        {
            if (s is FunctionDeclaration fd)
            {
                MarkPosition(fd);
                EmitFunctionDefinition(fd);
            }
        }
        foreach (var s in statements)
        {
            EmitStatement(s);
        }
    }

    private void EmitBlock(BlockStatement block)
    {
        var scope = m_binder.Scopes[block];
        var outer = EnterScope(scope);
        EmitStatements(block.Statements, scope);
        ExitScope(outer);
    }

    /// <summary>if や while の本文 (常に新しいスコープで実行されます)</summary>
    private void EmitBody(Statement body)
    {
        if (body is BlockStatement b)
        {
            EmitBlock(b);
            return;
        }
        var scope = m_binder.Scopes[body];
        var outer = EnterScope(scope);
        EmitStatement(body);
        ExitScope(outer);
    }

    private void SetLast(bool fromStack)
    {
        if (m_ctx.Last is null)
        {
            if (fromStack) IL.Emit(OpCodes.Pop);
            return;
        }
        if (!fromStack) LdVoid();
        IL.Emit(OpCodes.Stloc, m_ctx.Last);
    }

    private void EmitStatement(Statement statement)
    {
        if (statement is not BlockStatement and not EmptyStatement and not FunctionDeclaration)
        {
            MarkPosition(statement);
        }
        switch (statement)
        {
            case ExpressionStatement es:
                if (es.Expression is IdentifierExpression id)
                {
                    // 丸括弧のないコマンド呼び出し (例: exit;)
                    LdInterp();
                    EmitLoadName(ResolutionOf(id), id);
                    LdDyn();
                    LdFile();
                    LdPosition(es);
                    Call(nameof(RuntimeOps.IdentifierStatement));
                }
                else
                {
                    EmitExpression(es.Expression);
                }
                SetLast(fromStack: true);
                break;
            case VariableDeclaration vd:
                EmitVariableDeclaration(vd);
                SetLast(fromStack: false);
                break;
            case BlockStatement b:
                EmitBlock(b);
                break;
            case IfStatement ifs:
                {
                    var end = IL.DefineLabel();
                    foreach (var branch in ifs.Branches)
                    {
                        var next = IL.DefineLabel();
                        EmitCondition(branch.Condition);
                        IL.Emit(OpCodes.Brfalse, next);
                        EmitBody(branch.Body);
                        IL.Emit(OpCodes.Br, end);
                        IL.MarkLabel(next);
                    }
                    if (ifs.Else is not null) EmitBody(ifs.Else);
                    IL.MarkLabel(end);
                    break;
                }
            case WhileStatement ws:
                {
                    var top = IL.DefineLabel();
                    var end = IL.DefineLabel();
                    IL.MarkLabel(top);
                    MarkPosition(ws);
                    EmitCondition(ws.Condition);
                    IL.Emit(OpCodes.Brfalse, end);
                    EmitLoopBody(ws.Body, end, top);
                    IL.Emit(OpCodes.Br, top);
                    IL.MarkLabel(end);
                    break;
                }
            case DoWhileStatement dw:
                {
                    var top = IL.DefineLabel();
                    var condition = IL.DefineLabel();
                    var end = IL.DefineLabel();
                    IL.MarkLabel(top);
                    EmitLoopBody(dw.Body, end, condition);
                    IL.MarkLabel(condition);
                    MarkPosition(dw);
                    EmitCondition(dw.Condition);
                    IL.Emit(OpCodes.Brtrue, top);
                    IL.MarkLabel(end);
                    break;
                }
            case ForStatement fs:
                EmitFor(fs);
                break;
            case ForeachStatement fe:
                EmitForeach(fe);
                break;
            case SwitchStatement ss:
                EmitSwitch(ss);
                break;
            case TryStatement ts:
                EmitTry(ts);
                break;
            case ReturnStatement rs:
                if (rs.Value is null) LdVoid(); else EmitExpression(rs.Value);
                IL.Emit(OpCodes.Stloc, m_ctx.Result);
                EmitJump(JumpKind.Loop, isReturn: true, isContinue: false);
                break;
            case BreakStatement:
                EmitJump(JumpKind.Loop, isReturn: false, isContinue: false);
                break;
            case ContinueStatement:
                EmitJump(JumpKind.Loop, isReturn: false, isContinue: true);
                break;
            case ThrowStatement th:
                LdInterp();
                EmitExpression(th.Value);
                if (th.ErrorCode is null) IL.Emit(OpCodes.Ldnull); else EmitExpression(th.ErrorCode);
                LdFile();
                LdPosition(th);
                Call(nameof(RuntimeOps.Throw));
                IL.Emit(OpCodes.Throw);
                break;
            case FunctionDeclaration:
                // EmitStatements で定義済み
                break;
            case ClassDeclaration cd:
                EmitClass(cd);
                break;
            case EnumDeclaration ed:
                {
                    EmitEnum(ed.Name, ed.Members);
                    MarkPosition(ed);
                    Call(nameof(RuntimeOps.ReadonlySlot));
                    var slot = Temp(typeof(Variable));
                    IL.Emit(OpCodes.Stloc, slot);
                    EmitDeclare(ed, ed.Name, slot);
                    Release(slot);
                    break;
                }
            case NamespaceDeclaration nd:
                EmitNamespace(nd);
                break;
            case UsingStatement us:
                LdInterp();
                LdDyn();
                IL.Emit(OpCodes.Ldstr, string.Join('.', us.Name));
                LdBool(us.IsPublic);
                LdBool(m_settings.EnableUsing);
                Call(nameof(RuntimeOps.Using));
                break;
            case CommandStatement cs:
                {
                    // 丸括弧なしの関数呼び出し (例: print "Hello";)
                    var callee = Temp(typeof(AliceValue));
                    EmitLoadVariable(ResolutionOf(cs), cs, orNull: true);
                    IL.Emit(OpCodes.Ldstr, cs.Name);
                    Call(nameof(RuntimeOps.CommandTarget));
                    IL.Emit(OpCodes.Stloc, callee);
                    LdInterp();
                    IL.Emit(OpCodes.Ldloc, callee);
                    Release(callee);
                    EmitArguments(cs.Arguments, cs);
                    MarkPosition(cs);
                    Call(nameof(RuntimeOps.Invoke));
                    SetLast(fromStack: true);
                    break;
                }
            case EmptyStatement:
                break;
            default:
                LdFile();
                LdPosition(statement);
                Call(nameof(RuntimeOps.CannotExecute));
                IL.Emit(OpCodes.Throw);
                break;
        }
    }

    /// <summary>break・continue・return</summary>
    private void EmitJump(JumpKind _, bool isReturn, bool isContinue)
    {
        var jumps = m_ctx.Jumps;
        for (int i = jumps.Count - 1; i >= 0; i--)
        {
            var j = jumps[i];
            if (j.Kind == JumpKind.Finally)
            {
                // finally ブロックの中では、break・continue・return は finally ブロックの終わりまでを実行したことになります
                IL.Emit(OpCodes.Br, j.Break);
                return;
            }
            if (isReturn) continue;
            if (j.Kind == JumpKind.Loop)
            {
                IL.Emit(OpCodes.Leave, isContinue ? j.Continue : j.Break);
                return;
            }
            if (j.Kind == JumpKind.Switch && !isContinue)
            {
                IL.Emit(OpCodes.Leave, j.Break);
                return;
            }
        }
        // ループの外の break・continue は関数の実行を終了します
        IL.Emit(OpCodes.Leave, isReturn ? m_ctx.Ret : m_ctx.EndNormal);
    }

    private void EmitLoopBody(Statement body, Label breakLabel, Label continueLabel)
    {
        m_ctx.Jumps.Add(new JumpTarget { Kind = JumpKind.Loop, Break = breakLabel, Continue = continueLabel });
        EmitBody(body);
        m_ctx.Jumps.RemoveAt(m_ctx.Jumps.Count - 1);
    }

    private void EmitVariableDeclaration(VariableDeclaration vd)
    {
        bool isReadonly = vd.Modifiers.HasFlag(Modifiers.Readonly) || vd.Kind == DeclarationKind.Const;
        var type = Temp(typeof(AliceType));
        if (vd.Type is not null)
        {
            EmitResolveType(vd.Type);
        }
        else
        {
            IL.Emit(OpCodes.Ldnull);
        }
        IL.Emit(OpCodes.Stloc, type);
        var slot = Temp(typeof(Variable));
        foreach (var d in vd.Declarators)
        {
            LdInt((int)vd.Kind);
            IL.Emit(OpCodes.Ldloc, type);
            if (d.Initializer is null) LdNull(); else EmitExpression(d.Initializer);
            LdBool(m_settings.TypeInference);
            LdBool(isReadonly);
            MarkPosition(vd);
            Call(nameof(RuntimeOps.CreateSlot));
            IL.Emit(OpCodes.Stloc, slot);
            EmitDeclare(d, d.Name, slot);
        }
        Release(slot);
        Release(type);
    }

    private void EmitFor(ForStatement fs)
    {
        var scope = m_binder.Scopes[fs];
        var outer = EnterScope(scope);
        if (fs.InitDeclaration is not null) EmitVariableDeclaration(fs.InitDeclaration);
        foreach (var e in fs.InitExpressions)
        {
            EmitExpression(e);
            IL.Emit(OpCodes.Pop);
        }
        var top = IL.DefineLabel();
        var update = IL.DefineLabel();
        var end = IL.DefineLabel();
        IL.MarkLabel(top);
        if (fs.Condition is not null)
        {
            MarkPosition(fs);
            EmitCondition(fs.Condition);
            IL.Emit(OpCodes.Brfalse, end);
        }
        EmitLoopBody(fs.Body, end, update);
        IL.MarkLabel(update);
        MarkPosition(fs);
        foreach (var e in fs.Update)
        {
            EmitExpression(e);
            IL.Emit(OpCodes.Pop);
        }
        IL.Emit(OpCodes.Br, top);
        IL.MarkLabel(end);
        ExitScope(outer);
    }

    private void EmitForeach(ForeachStatement fe)
    {
        var enumerator = IL.DeclareLocal(typeof(IEnumerator<AliceValue>));
        var type = IL.DeclareLocal(typeof(AliceType));
        LdInterp();
        EmitExpression(fe.Iterable);
        Call(nameof(RuntimeOps.Enumerate));
        IL.Emit(OpCodes.Stloc, enumerator);
        if (fe.Type is not null) EmitResolveType(fe.Type); else IL.Emit(OpCodes.Ldnull);
        IL.Emit(OpCodes.Stloc, type);

        var top = IL.DefineLabel();
        var end = IL.DefineLabel();
        IL.MarkLabel(top);
        MarkPosition(fe);
        IL.Emit(OpCodes.Ldloc, enumerator);
        IL.Emit(OpCodes.Callvirt, s_moveNext);
        IL.Emit(OpCodes.Brfalse, end);

        var scope = m_binder.Scopes[fe];
        var outer = EnterScope(scope);
        var slot = Temp(typeof(Variable));
        IL.Emit(OpCodes.Ldloc, enumerator);
        IL.Emit(OpCodes.Callvirt, s_current);
        IL.Emit(OpCodes.Ldloc, type);
        Call(nameof(RuntimeOps.ForeachSlot));
        IL.Emit(OpCodes.Stloc, slot);
        StoreSymbol(scope.Variables[fe.Variable], slot);
        Release(slot);

        m_ctx.Jumps.Add(new JumpTarget { Kind = JumpKind.Loop, Break = end, Continue = top });
        if (fe.Body is BlockStatement body)
        {
            EmitStatements(body.Statements, scope);
        }
        else
        {
            EmitStatement(fe.Body);
        }
        m_ctx.Jumps.RemoveAt(m_ctx.Jumps.Count - 1);
        ExitScope(outer);
        IL.Emit(OpCodes.Br, top);
        IL.MarkLabel(end);
    }

    private void EmitSwitch(SwitchStatement ss)
    {
        var value = IL.DeclareLocal(typeof(AliceValue));
        var start = IL.DeclareLocal(typeof(int));
        EmitExpression(ss.Value);
        IL.Emit(OpCodes.Stloc, value);
        LdInt(-1);
        IL.Emit(OpCodes.Stloc, start);

        var matched = IL.DefineLabel();
        var end = IL.DefineLabel();
        int defaultIndex = -1;
        for (int i = 0; i < ss.Sections.Count; i++)
        {
            foreach (var label in ss.Sections[i].Labels)
            {
                if (label is null)
                {
                    if (defaultIndex < 0) defaultIndex = i;
                    continue;
                }
                var next = IL.DefineLabel();
                IL.Emit(OpCodes.Ldloc, value);
                EmitExpression(label);
                IL.Emit(OpCodes.Callvirt, s_valueEquals);
                IL.Emit(OpCodes.Brfalse, next);
                LdInt(i);
                IL.Emit(OpCodes.Stloc, start);
                IL.Emit(OpCodes.Br, matched);
                IL.MarkLabel(next);
            }
        }
        if (defaultIndex >= 0)
        {
            LdInt(defaultIndex);
            IL.Emit(OpCodes.Stloc, start);
        }
        IL.MarkLabel(matched);
        MarkPosition(ss);
        IL.Emit(OpCodes.Ldloc, start);
        IL.Emit(OpCodes.Ldc_I4_0);
        IL.Emit(OpCodes.Blt, end);

        var scope = m_binder.Scopes[ss];
        var outer = EnterScope(scope);
        var sections = ss.Sections.Select(_ => IL.DefineLabel()).ToArray();
        IL.Emit(OpCodes.Ldloc, start);
        IL.Emit(OpCodes.Switch, sections);
        IL.Emit(OpCodes.Br, end);

        m_ctx.Jumps.Add(new JumpTarget { Kind = JumpKind.Switch, Break = end });
        for (int i = 0; i < ss.Sections.Count; i++)
        {
            var section = ss.Sections[i];
            IL.MarkLabel(sections[i]);
            EmitStatements(section.Body, scope);
            if (m_settings.FallThrough)
            {
                continue;
            }
            if (m_settings.CheckBreakWhenEndCaseBlock)
            {
                MarkPosition(section);
                LdBool(section.Labels.Any(l => l is null));
                LdFile();
                LdPosition(section);
                Call(nameof(RuntimeOps.CaseMissingBreak));
                IL.Emit(OpCodes.Throw);
            }
            else
            {
                IL.Emit(OpCodes.Br, end);
            }
        }
        m_ctx.Jumps.RemoveAt(m_ctx.Jumps.Count - 1);
        ExitScope(outer);
        IL.MarkLabel(end);
    }

    private void EmitTry(TryStatement ts)
    {
        if (ts.Catches.Count == 0 && ts.Finally is null)
        {
            EmitBlock(ts.Body);
            return;
        }
        var end = IL.DefineLabel();
        IL.BeginExceptionBlock();
        EmitBlock(ts.Body);
        IL.Emit(OpCodes.Leave, end);

        if (ts.Catches.Count > 0)
        {
            IL.BeginExceptFilterBlock();
            Call(nameof(RuntimeOps.IsCatchable));
            IL.BeginCatchBlock(null!);

            var raw = IL.DeclareLocal(typeof(object));
            var ex = IL.DeclareLocal(typeof(AliceException));
            var value = IL.DeclareLocal(typeof(AliceValue));
            IL.Emit(OpCodes.Stloc, raw);
            IL.Emit(OpCodes.Ldloc, raw);
            LdInterp();
            LdFile();
            IL.Emit(OpCodes.Ldloc, m_ctx.Pos);
            Call(nameof(RuntimeOps.ToAliceException));
            IL.Emit(OpCodes.Stloc, ex);
            IL.Emit(OpCodes.Ldloc, ex);
            Call(nameof(RuntimeOps.ExceptionValue));
            IL.Emit(OpCodes.Stloc, value);

            foreach (var clause in ts.Catches)
            {
                var next = IL.DefineLabel();
                var scope = m_binder.Scopes[clause];
                var outer = EnterScope(scope);
                if (clause.Variable is not null)
                {
                    var slot = Temp(typeof(Variable));
                    IL.Emit(OpCodes.Ldloc, value);
                    IL.Emit(OpCodes.Newobj, s_newVariable);
                    IL.Emit(OpCodes.Stloc, slot);
                    StoreSymbol(scope.Variables[clause.Variable], slot);
                    Release(slot);
                }
                if (clause.Filter is not null)
                {
                    MarkPosition(clause.Filter);
                    EmitCondition(clause.Filter);
                    IL.Emit(OpCodes.Brfalse, next);
                }
                EmitStatements(clause.Body.Statements, scope);
                ExitScope(outer);
                IL.Emit(OpCodes.Leave, end);
                IL.MarkLabel(next);
            }

            // どの catch 節にも一致しなかった場合は、例外を投げ直します
            var rethrow = IL.DefineLabel();
            IL.Emit(OpCodes.Ldloc, ex);
            IL.Emit(OpCodes.Ldloc, raw);
            IL.Emit(OpCodes.Beq, rethrow);
            IL.Emit(OpCodes.Ldloc, ex);
            IL.Emit(OpCodes.Throw);
            IL.MarkLabel(rethrow);
            IL.Emit(OpCodes.Rethrow);
        }

        if (ts.Finally is not null)
        {
            IL.BeginFinallyBlock();
            var finallyEnd = IL.DefineLabel();
            m_ctx.Jumps.Add(new JumpTarget { Kind = JumpKind.Finally, Break = finallyEnd });
            EmitBlock(ts.Finally);
            m_ctx.Jumps.RemoveAt(m_ctx.Jumps.Count - 1);
            IL.MarkLabel(finallyEnd);
        }
        IL.EndExceptionBlock();
        IL.MarkLabel(end);
    }

    private void EmitClass(ClassDeclaration cd)
    {
        var cls = IL.DeclareLocal(typeof(ClassDefinition));
        LdInterp();
        LdDyn();
        IL.Emit(OpCodes.Ldstr, cd.Name);
        LdInt(cd.BaseClasses.Count);
        IL.Emit(OpCodes.Newarr, typeof(AliceValue));
        for (int i = 0; i < cd.BaseClasses.Count; i++)
        {
            IL.Emit(OpCodes.Dup);
            LdInt(i);
            EmitQualified(ResolutionOf(cd.BaseClasses[i]), cd.BaseClasses[i]);
            IL.Emit(OpCodes.Stelem_Ref);
        }
        EmitStringArray(cd.BaseClasses.Select(b => string.Join('.', b)).ToList());
        MarkPosition(cd);
        Call(nameof(RuntimeOps.CreateClass));
        IL.Emit(OpCodes.Stloc, cls);

        foreach (var method in cd.Methods)
        {
            var target = m_binder.Functions[method];
            IL.Emit(OpCodes.Ldloc, cls);
            IL.Emit(OpCodes.Ldsfld, TemplateField(target));
            EmitEnvironments(target);
            Call(nameof(RuntimeOps.AddMethod));
        }
        if (m_binder.Functions.TryGetValue(cd, out var fieldInit))
        {
            var readonlyFields = cd.Fields
                .Where(f => f.Modifiers.HasFlag(Modifiers.Readonly) || f.Kind == DeclarationKind.Const)
                .SelectMany(f => f.Declarators.Select(d => d.Name))
                .ToList();
            IL.Emit(OpCodes.Ldloc, cls);
            IL.Emit(OpCodes.Ldsfld, TemplateField(fieldInit));
            EmitEnvironments(fieldInit);
            EmitStringArray(readonlyFields);
            Call(nameof(RuntimeOps.SetFieldInitializer));
        }

        var slot = Temp(typeof(Variable));
        MarkPosition(cd);
        IL.Emit(OpCodes.Ldloc, cls);
        Call(nameof(RuntimeOps.ClassSlot));
        IL.Emit(OpCodes.Stloc, slot);
        EmitDeclare(cd, cd.Name, slot);
        Release(slot);
    }

    /// <summary>列挙型の値を積みます</summary>
    private void EmitEnum(string name, IReadOnlyList<EnumMember> members)
    {
        IL.Emit(OpCodes.Ldstr, name);
        EmitStringArray(members.Select(m => m.Name).ToList());
        LdInt(members.Count);
        IL.Emit(OpCodes.Newarr, typeof(AliceValue));
        for (int i = 0; i < members.Count; i++)
        {
            if (members[i].Value is not { } v) continue;
            IL.Emit(OpCodes.Dup);
            LdInt(i);
            EmitExpression(v);
            IL.Emit(OpCodes.Stelem_Ref);
        }
        LdFile();
        var positions = members.Select(Position).ToArray();
        IL.Emit(OpCodes.Ldsfld, StaticField(typeof(int[]), "ints_", il =>
        {
            il.Emit(OpCodes.Ldc_I4, positions.Length);
            il.Emit(OpCodes.Newarr, typeof(int));
            for (int i = 0; i < positions.Length; i++)
            {
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldc_I4, positions[i]);
                il.Emit(OpCodes.Stelem_I4);
            }
        }));
        Call(nameof(RuntimeOps.CreateEnum));
    }

    private void EmitNamespace(NamespaceDeclaration nd)
    {
        string name = string.Join('.', nd.Name);
        if (nd.Body is null)
        {
            LdInterp();
            LdDyn();
            IL.Emit(OpCodes.Ldstr, name);
            Call(nameof(RuntimeOps.FileNamespace));
            return;
        }
        var scope = m_binder.Scopes[nd];
        var dyn = IL.DeclareLocal(typeof(Scope));
        LdInterp();
        LdDyn();
        IL.Emit(OpCodes.Ldstr, name);
        Call(nameof(RuntimeOps.NamespaceScope));
        IL.Emit(OpCodes.Stloc, dyn);
        var saved = new ScopeState(m_ctx.Dyn, m_ctx.Scope);
        m_ctx.Dyn = dyn;
        var outer = EnterScope(scope);
        EmitStatements(nd.Body.Statements, scope);
        ExitScope(outer);
        ExitScope(saved);
    }
}
