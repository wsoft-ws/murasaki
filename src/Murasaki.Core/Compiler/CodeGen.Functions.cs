using System.Reflection.Emit;
using Murasaki.Ast;
using Murasaki.Runtime;

namespace Murasaki.Compiler;

internal sealed partial class CodeGen
{
    private enum JumpKind { Loop, Switch, Finally }

    private sealed class JumpTarget
    {
        public JumpKind Kind { get; init; }
        public Label Break { get; init; }
        public Label Continue { get; init; }
    }

    /// <summary>生成中のメソッドの状態</summary>
    private sealed class MethodContext
    {
        public required CFunction Function { get; init; }
        public required ILGenerator IL { get; init; }
        public required LocalBuilder Interp { get; init; }
        public required LocalBuilder Pos { get; init; }
        public required LocalBuilder Result { get; init; }
        public LocalBuilder? Last { get; init; }
        public Label EndNormal { get; init; }
        public Label Ret { get; init; }

        /// <summary>名前を動的に解決する際の起点となる、実行時のスコープを保持するローカル変数</summary>
        public LocalBuilder Dyn { get; set; } = null!;

        /// <summary>関数の実行時のスコープ (Frame.Scope) を保持するローカル変数</summary>
        public LocalBuilder FrameDyn { get; set; } = null!;
        public CScope Scope { get; set; } = null!;
        public bool InEnsures { get; set; }

        public Dictionary<VarSymbol, LocalBuilder> Locals { get; } = new();
        public Dictionary<CScope, LocalBuilder> Environments { get; } = new();
        public List<JumpTarget> Jumps { get; } = new();

        private readonly Dictionary<Type, Stack<LocalBuilder>> m_temps = new();

        public LocalBuilder Temp(Type type)
        {
            if (m_temps.TryGetValue(type, out var stack) && stack.Count > 0) return stack.Pop();
            return IL.DeclareLocal(type);
        }

        public void Release(LocalBuilder local)
        {
            if (!m_temps.TryGetValue(local.LocalType, out var stack))
            {
                stack = new Stack<LocalBuilder>();
                m_temps[local.LocalType] = stack;
            }
            stack.Push(local);
        }
    }

    private LocalBuilder Temp(Type type) => m_ctx.Temp(type);
    private void Release(LocalBuilder local) => m_ctx.Release(local);

    // =================================================================
    // 関数
    // =================================================================

    private void EmitFunction(CFunction fn, IReadOnlyList<Statement>? mainStatements)
    {
        var method = m_methods[fn];
        var il = method.GetILGenerator();
        var ctx = new MethodContext
        {
            Function = fn,
            IL = il,
            Interp = il.DeclareLocal(typeof(Interpreter)),
            Pos = il.DeclareLocal(typeof(int)),
            Result = il.DeclareLocal(typeof(AliceValue)),
            Last = fn.IsMain ? il.DeclareLocal(typeof(AliceValue)) : null,
            EndNormal = il.DefineLabel(),
            Ret = il.DefineLabel(),
        };
        var saved = m_ctx;
        m_ctx = ctx;

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, s_frameInterpreter);
        il.Emit(OpCodes.Stloc, ctx.Interp);
        ctx.Dyn = il.DeclareLocal(typeof(Scope));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, s_frameScope);
        il.Emit(OpCodes.Stloc, ctx.Dyn);
        ctx.FrameDyn = ctx.Dyn;
        LdVoid();
        il.Emit(OpCodes.Stloc, ctx.Result);
        if (ctx.Last is not null)
        {
            LdVoid();
            il.Emit(OpCodes.Stloc, ctx.Last);
            il.Emit(OpCodes.Ldarg_0);
            LdInt(m_settings.ToFlags());
            EmitStringArray(m_messages);
            Call(nameof(RuntimeOps.EnterUnit));
        }

        // 関数の本体で発生した例外に位置を記録し、.NET の例外を AliceScript の例外に変換します
        il.BeginExceptionBlock();

        var bodyScope = fn.BodyScope;
        var outer = EnterScope(bodyScope, isFunctionBody: true);

        if (fn.IsMain)
        {
            EmitStatements(mainStatements!, bodyScope);
        }
        else if (fn.FieldInitClass is { } cls)
        {
            EmitFieldInitializer(cls);
        }
        else
        {
            var info = fn.Info!;
            EmitParameterBinding(info);
            foreach (var req in info.Requires)
            {
                MarkPosition(req);
                var ok = il.DefineLabel();
                EmitCondition(req);
                il.Emit(OpCodes.Brtrue, ok);
                LdFile();
                LdPosition(req);
                Call(nameof(RuntimeOps.RequiresFailed));
                il.Emit(OpCodes.Throw);
                il.MarkLabel(ok);
            }
            if (info.ExpressionBody is not null)
            {
                MarkPosition(info.ExpressionBody);
                EmitExpression(info.ExpressionBody);
                il.Emit(OpCodes.Stloc, ctx.Result);
                il.Emit(OpCodes.Br, ctx.Ret);
            }
            else if (info.Body is not null)
            {
                EmitStatements(info.Body.Statements, bodyScope);
            }
        }

        // 本文の終わりまで実行された場合
        il.MarkLabel(ctx.EndNormal);
        if (ctx.Last is not null)
        {
            il.Emit(OpCodes.Ldloc, ctx.Last);
        }
        else
        {
            LdVoid();
        }
        il.Emit(OpCodes.Stloc, ctx.Result);

        // return 文で抜けた場合
        il.MarkLabel(ctx.Ret);
        if (fn.Info is { Ensures.Count: > 0 } withEnsures)
        {
            ctx.InEnsures = true;
            foreach (var ens in withEnsures.Ensures)
            {
                if (m_provenContracts?.Contains(ens) == true)
                {
                    // 静的検証で常に成り立つことが証明されているため、チェックを省略します
                    continue;
                }
                MarkPosition(ens);
                var ok = il.DefineLabel();
                EmitCondition(ens);
                il.Emit(OpCodes.Brtrue, ok);
                LdFile();
                LdPosition(ens);
                Call(nameof(RuntimeOps.EnsuresFailed));
                il.Emit(OpCodes.Throw);
                il.MarkLabel(ok);
            }
            ctx.InEnsures = false;
        }
        ExitScope(outer);

        il.BeginExceptFilterBlock();
        il.Emit(OpCodes.Ldloc, ctx.Interp);
        LdFile();
        il.Emit(OpCodes.Ldloc, ctx.Pos);
        Call(nameof(RuntimeOps.Filter));
        il.BeginCatchBlock(null!);
        il.Emit(OpCodes.Ldloc, ctx.Interp);
        LdFile();
        il.Emit(OpCodes.Ldloc, ctx.Pos);
        Call(nameof(RuntimeOps.Wrap));
        il.Emit(OpCodes.Throw);
        il.EndExceptionBlock();

        il.Emit(OpCodes.Ldloc, ctx.Result);
        il.Emit(OpCodes.Ret);

        m_ctx = saved;
    }

    private void EmitParameterBinding(FunctionInfo info)
    {
        var scope = m_ctx.Function.BodyScope;
        var cell = Temp(typeof(Variable));
        for (int i = 0; i < info.Parameters.Count; i++)
        {
            var p = info.Parameters[i];
            IL.Emit(OpCodes.Ldarg_0);
            IL.Emit(OpCodes.Callvirt, s_frameParameters);
            LdInt(i);
            IL.Emit(OpCodes.Ldelem_Ref);
            if (p.Default is not null)
            {
                var bound = IL.DefineLabel();
                IL.Emit(OpCodes.Dup);
                IL.Emit(OpCodes.Brtrue, bound);
                IL.Emit(OpCodes.Pop);
                MarkPosition(p.Default);
                var value = Temp(typeof(AliceValue));
                EmitExpression(p.Default);
                IL.Emit(OpCodes.Stloc, value);
                IL.Emit(OpCodes.Ldarg_0);
                LdInt(i);
                IL.Emit(OpCodes.Ldloc, value);
                Release(value);
                Call(nameof(RuntimeOps.BindDefault));
                IL.MarkLabel(bound);
            }
            IL.Emit(OpCodes.Stloc, cell);
            // 同じ名前の引数が複数ある場合は、後のものが優先されます
            StoreSymbol(scope.Variables[p.Name], cell);
        }
        Release(cell);
    }

    private void EmitFieldInitializer(ClassDeclaration cls)
    {
        var type = Temp(typeof(AliceType));
        var value = Temp(typeof(AliceValue));
        foreach (var decl in cls.Fields)
        {
            MarkPosition(decl);
            if (decl.Type is not null)
            {
                EmitResolveType(decl.Type);
            }
            else
            {
                IL.Emit(OpCodes.Ldnull);
            }
            IL.Emit(OpCodes.Stloc, type);
            foreach (var d in decl.Declarators)
            {
                MarkPosition(d);
                if (d.Initializer is null) LdNull(); else EmitExpression(d.Initializer);
                IL.Emit(OpCodes.Stloc, value);
                IL.Emit(OpCodes.Ldarg_0);
                IL.Emit(OpCodes.Ldstr, d.Name);
                LdInt((int)decl.Kind);
                IL.Emit(OpCodes.Ldloc, type);
                IL.Emit(OpCodes.Ldloc, value);
                LdBool(m_settings.TypeInference);
                Call(nameof(RuntimeOps.InitField));
            }
        }
        Release(type);
        Release(value);
    }

    /// <summary>関数が捕捉する変数の格納場所の配列を積みます</summary>
    private void EmitEnvironments(CFunction target)
    {
        if (target.CapturedEnvironments.Count == 0)
        {
            IL.Emit(OpCodes.Ldnull);
            return;
        }
        LdInt(target.CapturedEnvironments.Count);
        IL.Emit(OpCodes.Newarr, typeof(Variable[]));
        for (int i = 0; i < target.CapturedEnvironments.Count; i++)
        {
            IL.Emit(OpCodes.Dup);
            LdInt(i);
            EmitEnvironmentArray(target.CapturedEnvironments[i]);
            IL.Emit(OpCodes.Stelem_Ref);
        }
    }

    /// <summary>スコープの変数の格納場所の配列を積みます</summary>
    private void EmitEnvironmentArray(CScope scope)
    {
        if (scope.Function == m_ctx.Function)
        {
            IL.Emit(OpCodes.Ldloc, m_ctx.Environments[scope]);
            return;
        }
        int index = m_ctx.Function.IndexOfEnvironment(scope);
        if (index < 0) throw new InvalidOperationException($"スコープが捕捉されていません ({m_ctx.Function})");
        IL.Emit(OpCodes.Ldarg_0);
        IL.Emit(OpCodes.Callvirt, s_frameEnvironments);
        LdInt(index);
        IL.Emit(OpCodes.Ldelem_Ref);
    }

    // =================================================================
    // スコープと変数
    // =================================================================

    private readonly record struct ScopeState(LocalBuilder Dyn, CScope Scope);

    private ScopeState EnterScope(CScope scope, bool isFunctionBody = false)
    {
        var previous = new ScopeState(m_ctx.Dyn, m_ctx.Scope);
        if (scope.EnvironmentSize > 0)
        {
            var env = IL.DeclareLocal(typeof(Variable[]));
            LdInt(scope.EnvironmentSize);
            IL.Emit(OpCodes.Newarr, typeof(Variable));
            IL.Emit(OpCodes.Stloc, env);
            m_ctx.Environments[scope] = env;
        }
        if (!isFunctionBody)
        {
            // ループの本文などで再び入った場合に、前回の変数が見えないようにします
            foreach (var sym in scope.Order)
            {
                if (sym.Captured) continue;
                IL.Emit(OpCodes.Ldnull);
                IL.Emit(OpCodes.Stloc, Local(sym));
            }
        }
        if (scope.NeedsRuntimeScope && (!scope.IsDynamic || scope.Parent is not null))
        {
            var dyn = IL.DeclareLocal(typeof(Scope));
            LdDyn();
            Call(nameof(RuntimeOps.NewScope));
            IL.Emit(OpCodes.Stloc, dyn);
            m_ctx.Dyn = dyn;
        }
        m_ctx.Scope = scope;
        return previous;
    }

    private void ExitScope(ScopeState previous)
    {
        m_ctx.Dyn = previous.Dyn;
        m_ctx.Scope = previous.Scope;
    }

    private LocalBuilder Local(VarSymbol sym)
    {
        if (!m_ctx.Locals.TryGetValue(sym, out var local))
        {
            local = IL.DeclareLocal(typeof(Variable));
            m_ctx.Locals[sym] = local;
        }
        return local;
    }

    /// <summary>変数の格納場所 (未宣言の場合は null) を積みます</summary>
    private void LoadSymbol(VarSymbol sym)
    {
        if (!sym.Captured)
        {
            IL.Emit(OpCodes.Ldloc, Local(sym));
            return;
        }
        EmitEnvironmentArray(sym.Scope);
        LdInt(sym.EnvironmentIndex);
        IL.Emit(OpCodes.Ldelem_Ref);
    }

    private void StoreSymbol(VarSymbol sym, LocalBuilder cell)
    {
        if (!sym.Captured)
        {
            IL.Emit(OpCodes.Ldloc, cell);
            IL.Emit(OpCodes.Stloc, Local(sym));
            return;
        }
        EmitEnvironmentArray(sym.Scope);
        LdInt(sym.EnvironmentIndex);
        IL.Emit(OpCodes.Ldloc, cell);
        IL.Emit(OpCodes.Stelem_Ref);
    }

    private void LoadStep(VarSymbol? step, string name)
    {
        if (step is not null)
        {
            LoadSymbol(step);
            return;
        }
        LdDyn();
        IL.Emit(OpCodes.Ldstr, name);
        Call(nameof(RuntimeOps.FindField));
    }

    /// <summary>
    /// 静的に解決できる候補を順に試し、見つかった変数の格納場所を積んで found に分岐します。
    /// どれも見つからない場合はそのまま次の命令に進みます (スタックは空)。
    /// </summary>
    private void EmitSteps(Resolution r, Label found)
    {
        foreach (var step in r.Steps)
        {
            LoadStep(step, r.Name);
            IL.Emit(OpCodes.Dup);
            IL.Emit(OpCodes.Brtrue, found);
            IL.Emit(OpCodes.Pop);
        }
    }

    private Resolution ResolutionOf(object key)
        => m_binder.Resolutions.TryGetValue(key, out var r) ? r : throw new InvalidOperationException("名前が解決されていません");

    /// <summary>識別子の値を積みます</summary>
    private void EmitLoadName(Resolution r, Node at, string dynamicMethod = nameof(RuntimeOps.LoadName))
    {
        if (r.Steps.Count == 0)
        {
            MarkPosition(at);
            EmitSite(r.Name);
            LdInterp();
            LdDyn();
            Call(dynamicMethod);
            return;
        }
        var found = IL.DefineLabel();
        var end = IL.DefineLabel();
        EmitSteps(r, found);
        MarkPosition(at);
        EmitSite(r.Name);
        LdInterp();
        LdDyn();
        if (r.EndsWithFieldLookup && m_ctx.Function.IsMethod && m_ctx.Dyn == m_ctx.FrameDyn)
        {
            // フィールドは検索済みのため、メソッドの実行時のスコープの外側から解決します
            dynamicMethod = dynamicMethod == nameof(RuntimeOps.LoadCallee)
                ? nameof(RuntimeOps.LoadCalleeOutsideInstance)
                : nameof(RuntimeOps.LoadNameOutsideInstance);
        }
        Call(dynamicMethod);
        IL.Emit(OpCodes.Br, end);
        IL.MarkLabel(found);
        IL.Emit(OpCodes.Callvirt, s_getValue);
        IL.MarkLabel(end);
    }

    /// <summary>変数の格納場所を積みます</summary>
    private void EmitLoadVariable(Resolution r, Node at, bool orNull = false)
    {
        string method = orNull ? nameof(RuntimeOps.TryLoadVariable) : nameof(RuntimeOps.LoadVariable);
        if (r.Steps.Count == 0)
        {
            MarkPosition(at);
            EmitSite(r.Name);
            LdInterp();
            LdDyn();
            Call(method);
            return;
        }
        var found = IL.DefineLabel();
        EmitSteps(r, found);
        MarkPosition(at);
        EmitSite(r.Name);
        LdInterp();
        LdDyn();
        Call(method);
        IL.MarkLabel(found);
    }

    /// <summary>修飾名 (a.b.c) を解決した値 (見つからない場合は null 参照) を積みます</summary>
    private void EmitQualified(Resolution r, IReadOnlyList<string> parts)
    {
        if (r.Steps.Count == 0)
        {
            EmitSite(r.Name);
            LdInterp();
            LdDyn();
            Call(nameof(RuntimeOps.QualifiedRoot));
        }
        else
        {
            var found = IL.DefineLabel();
            var end = IL.DefineLabel();
            EmitSteps(r, found);
            EmitSite(r.Name);
            LdInterp();
            LdDyn();
            Call(nameof(RuntimeOps.QualifiedRoot));
            IL.Emit(OpCodes.Br, end);
            IL.MarkLabel(found);
            IL.Emit(OpCodes.Callvirt, s_getValue);
            IL.MarkLabel(end);
        }
        if (parts.Count > 1)
        {
            var root = Temp(typeof(AliceValue));
            IL.Emit(OpCodes.Stloc, root);
            LdInterp();
            IL.Emit(OpCodes.Ldloc, root);
            Release(root);
            EmitStringArray(parts);
            Call(nameof(RuntimeOps.QualifiedRest));
        }
    }

    /// <summary>型指定を解決した AliceType を積みます</summary>
    private void EmitResolveType(TypeSpec spec)
    {
        if (spec.IsAny)
        {
            IL.Emit(OpCodes.Ldsfld, s_anyType);
            return;
        }
        if (spec.Primitive is not null)
        {
            string encoded = RuntimeOps.EncodeType(spec);
            IL.Emit(OpCodes.Ldsfld, StaticField(typeof(AliceType), "type_", il =>
            {
                il.Emit(OpCodes.Ldstr, encoded);
                il.Emit(OpCodes.Call, Ops(nameof(RuntimeOps.DecodeType)));
                il.Emit(OpCodes.Call, Ops(nameof(RuntimeOps.PrimitiveType)));
            }));
            return;
        }
        EmitQualified(ResolutionOf(spec), spec.QualifiedName!);
        EmitTypeSpec(spec);
        Call(nameof(RuntimeOps.TypeFromResolved));
    }

    /// <summary>
    /// 静的なスコープでの宣言の前に、同じ名前の変数がすでに宣言されていないか確認します。
    /// </summary>
    private void EmitConflictCheck(object key, string name)
    {
        var r = ResolutionOf(key);
        var conflict = IL.DefineLabel();
        var ok = IL.DefineLabel();
        foreach (var step in r.Steps)
        {
            LoadStep(step, name);
            IL.Emit(OpCodes.Brtrue, conflict);
        }
        EmitSite(name);
        LdDyn();
        Call(nameof(RuntimeOps.CheckDeclarable));
        IL.Emit(OpCodes.Br, ok);
        IL.MarkLabel(conflict);
        IL.Emit(OpCodes.Ldstr, name);
        Call(nameof(RuntimeOps.AlreadyDefined));
        IL.Emit(OpCodes.Throw);
        IL.MarkLabel(ok);
    }

    /// <summary>現在のスコープに名前を宣言します (スロットはローカル変数 slot に格納済み)</summary>
    private void EmitDeclare(object key, string name, LocalBuilder slot)
    {
        var scope = m_ctx.Scope;
        if (scope.IsDynamic)
        {
            LdInterp();
            LdDyn();
            IL.Emit(OpCodes.Ldstr, name);
            IL.Emit(OpCodes.Ldloc, slot);
            Call(nameof(RuntimeOps.DeclareDynamic));
            return;
        }
        EmitConflictCheck(key, name);
        StoreSymbol(scope.Variables[name], slot);
    }

    /// <summary>関数宣言 (巻き上げ)</summary>
    private void EmitFunctionDefinition(FunctionDeclaration fd)
    {
        var target = m_binder.Functions[fd.Function];
        var template = TemplateField(target);
        if (m_ctx.Scope.IsDynamic)
        {
            LdInterp();
            LdDyn();
            IL.Emit(OpCodes.Ldsfld, template);
            EmitEnvironments(target);
            Call(nameof(RuntimeOps.DefineFunction));
            return;
        }
        LdInterp();
        LdDyn();
        IL.Emit(OpCodes.Ldsfld, template);
        EmitEnvironments(target);
        // 同じ名前の静的な変数のうち、最初に見つかったもの
        var r = ResolutionOf(fd);
        var found = IL.DefineLabel();
        EmitSteps(r, found);
        IL.Emit(OpCodes.Ldnull);
        IL.MarkLabel(found);
        Call(nameof(RuntimeOps.DefineLocalFunction));
        var slot = Temp(typeof(Variable));
        IL.Emit(OpCodes.Stloc, slot);
        StoreSymbol(m_ctx.Scope.Variables[fd.Function.Name], slot);
        Release(slot);
    }
}
