using Microsoft.Z3;
using Murasaki.Ast;
using Murasaki.Runtime;

namespace Murasaki.Verification;

/// <summary>
/// 記号的な値。<see cref="Ok"/> は評価が確実に例外なく完了する条件、
/// <see cref="Exact"/> は値が入力から正確に定まる (未知の関数の戻り値などを含まない) 条件です。
/// </summary>
internal readonly record struct SymValue(Expr V, BoolExpr Ok, BoolExpr Exact);

/// <summary>
/// 変数の型の制約
/// </summary>
internal sealed class TypeRule
{
    /// <summary>型の名前</summary>
    public required string Display { get; init; }

    /// <summary>型推論によって初期値の型に固定された制約かどうか</summary>
    public bool Inferred { get; init; }

    /// <summary>この制約を持つ変数を説明する文字列</summary>
    public string Describe(string name)
        => Inferred ? Display == "初期値の" ? $"変数 `{name}` (型推論で初期値の型に固定)" : $"変数 `{name}` (型推論で `{Display}` 型に固定)" : $"`{Display}` 型の変数 `{name}`";

    /// <summary>実行時の型チェックを通る値の条件 (過大近似)</summary>
    public required Func<Expr, BoolExpr> May { get; init; }

    /// <summary>実行時の型チェックを確実に通る値の条件 (過小近似)。静的に判定できない場合は null</summary>
    public Func<Expr, BoolExpr>? Must { get; init; }
}

/// <summary>
/// AliceScript の値を Z3 の式で表します。
/// 値は代数的データ型 Value = Num(FP64) | Bool(bool) | Str(string) | Null | Obj(kind, id) で表され、
/// number は IEEE 754 の倍精度浮動小数点数として扱われます。
/// </summary>
internal sealed class ValueEncoding
{
    public ValueEncoding(Context ctx)
    {
        Ctx = ctx;
        Fp = ctx.MkFPSort64();
        Rm = ctx.MkFPRoundNearestTiesToEven();
        var num = ctx.MkConstructor("Num", "is_num", new[] { "num_val" }, new Sort[] { Fp });
        var boolean = ctx.MkConstructor("Bool", "is_bool", new[] { "bool_val" }, new Sort[] { ctx.BoolSort });
        var str = ctx.MkConstructor("Str", "is_str", new[] { "str_val" }, new Sort[] { ctx.StringSort });
        var nul = ctx.MkConstructor("Null", "is_null");
        var obj = ctx.MkConstructor("Obj", "is_obj", new[] { "obj_kind", "obj_id" }, new Sort[] { ctx.IntSort, ctx.IntSort });
        Sort = ctx.MkDatatypeSort("Value", new[] { num, boolean, str, nul, obj });

        m_num = Sort.Constructors[0];
        m_bool = Sort.Constructors[1];
        m_str = Sort.Constructors[2];
        m_obj = Sort.Constructors[4];
        m_isNum = Sort.Recognizers[0];
        m_isBool = Sort.Recognizers[1];
        m_isStr = Sort.Recognizers[2];
        m_isNull = Sort.Recognizers[3];
        m_isObj = Sort.Recognizers[4];
        m_numVal = Sort.Accessors[0][0];
        m_boolVal = Sort.Accessors[1][0];
        m_strVal = Sort.Accessors[2][0];
        m_objKind = Sort.Accessors[4][0];
        NullValue = ctx.MkApp(Sort.Constructors[3]);
        True = ctx.MkTrue();
        False = ctx.MkFalse();
        // オブジェクトの真理値 (配列が空かどうかなど) は解釈しない関数で表します
        m_truthyObj = ctx.MkFuncDecl("truthy_obj", Sort, ctx.BoolSort);
    }

    public Context Ctx { get; }
    public DatatypeSort Sort { get; }
    public FPSort Fp { get; }
    public FPRMExpr Rm { get; }
    public Expr NullValue { get; }
    public BoolExpr True { get; }
    public BoolExpr False { get; }

    private readonly FuncDecl m_num, m_bool, m_str, m_obj;
    private readonly FuncDecl m_isNum, m_isBool, m_isStr, m_isNull, m_isObj;
    private readonly FuncDecl m_numVal, m_boolVal, m_strVal, m_objKind;
    private readonly FuncDecl m_truthyObj;

    public FuncDecl NumConstructor => m_num;
    public FuncDecl BoolConstructor => m_bool;
    public FuncDecl StrConstructor => m_str;
    public FuncDecl ObjConstructor => m_obj;

    // ----------------------------------------------------------------
    // 値の構築
    // ----------------------------------------------------------------

    public Expr Num(FPExpr n) => Ctx.MkApp(m_num, n);
    public Expr Num(double d) => Num(Ctx.MkFP(d, Fp));
    public Expr Bool(BoolExpr b) => Ctx.MkApp(m_bool, b);
    public Expr Str(SeqExpr s) => Ctx.MkApp(m_str, s);
    public Expr Str(string s) => Str(Ctx.MkString(EscapeString(s)));

    /// <summary>Z3 の文字列リテラルの表記にします (ASCII 以外の文字は \u{...} で表します)</summary>
    internal static string EscapeString(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var rune in s.EnumerateRunes())
        {
            if (rune.Value is >= 0x20 and < 0x7f && rune.Value != '\\') sb.Append((char)rune.Value);
            else sb.Append($"\\u{{{rune.Value:x}}}");
        }
        return sb.ToString();
    }

    /// <summary>Z3 の文字列リテラルの表記を元に戻します</summary>
    internal static string UnescapeString(string s)
        => System.Text.RegularExpressions.Regex.Replace(s, @"\\u\{([0-9a-fA-F]+)\}", m =>
        {
            int code = Convert.ToInt32(m.Groups[1].Value, 16);
            return code <= 0x10ffff && !(code is >= 0xd800 and <= 0xdfff) ? char.ConvertFromUtf32(code) : "\ufffd";
        });

    public Expr Obj(ValueKind kind) => Ctx.MkApp(m_obj, Ctx.MkInt((int)kind), Ctx.MkFreshConst("id", Ctx.IntSort));

    public Expr Fresh(string name) => Ctx.MkFreshConst(name, Sort);
    public FPExpr FreshNum() => (FPExpr)Ctx.MkFreshConst("n", Fp);
    public BoolExpr FreshBool() => (BoolExpr)Ctx.MkFreshConst("b", Ctx.BoolSort);
    public SeqExpr FreshString() => (SeqExpr)Ctx.MkFreshConst("s", Ctx.StringSort);

    /// <summary>リテラルの値を式にします</summary>
    public Expr? Literal(AliceValue value) => value switch
    {
        NumberValue n => Num(n.Value),
        BooleanValue b => Bool(b.Value ? True : False),
        StringValue s => Str(s.Value),
        _ when value.IsNull => NullValue,
        _ => null,
    };

    // ----------------------------------------------------------------
    // 値の種類と中身
    // ----------------------------------------------------------------

    public BoolExpr IsNum(Expr v) => (BoolExpr)Ctx.MkApp(m_isNum, v);
    public BoolExpr IsBool(Expr v) => (BoolExpr)Ctx.MkApp(m_isBool, v);
    public BoolExpr IsStr(Expr v) => (BoolExpr)Ctx.MkApp(m_isStr, v);
    public BoolExpr IsNull(Expr v) => (BoolExpr)Ctx.MkApp(m_isNull, v);
    public BoolExpr IsObj(Expr v) => (BoolExpr)Ctx.MkApp(m_isObj, v);
    public BoolExpr IsObjOf(Expr v, ValueKind kind) => And(IsObj(v), Ctx.MkEq(Ctx.MkApp(m_objKind, v), Ctx.MkInt((int)kind)));

    public FPExpr N(Expr v) => (FPExpr)Ctx.MkApp(m_numVal, v);
    public BoolExpr B(Expr v) => (BoolExpr)Ctx.MkApp(m_boolVal, v);
    public SeqExpr S(Expr v) => (SeqExpr)Ctx.MkApp(m_strVal, v);
    public IntExpr Kind(Expr v) => (IntExpr)Ctx.MkApp(m_objKind, v);

    /// <summary>2つの値が同じ種類かどうか</summary>
    public BoolExpr SameKind(Expr a, Expr b) => Or(
        And(IsNum(a), IsNum(b)),
        And(IsBool(a), IsBool(b)),
        And(IsStr(a), IsStr(b)),
        And(IsNull(a), IsNull(b)),
        And(IsObj(a), IsObj(b), Ctx.MkEq(Kind(a), Kind(b))));

    /// <summary>値を真理値として評価した結果 (AliceValue.AsBool)</summary>
    public BoolExpr Truthy(Expr v) => Or(
        And(IsNum(v), Not(Ctx.MkFPIsZero(N(v))), Not(Ctx.MkFPIsNaN(N(v)))),
        And(IsBool(v), B(v)),
        And(IsStr(v), Ctx.MkGt(Ctx.MkLength(S(v)), Ctx.MkInt(0))),
        And(IsObj(v), (BoolExpr)Ctx.MkApp(m_truthyObj, v)));

    /// <summary>真理値が正確に分かる (オブジェクトでない) かどうか</summary>
    public BoolExpr TruthyExact(Expr v) => Not(IsObj(v));

    /// <summary>ソースコード上の型指定から型の制約を作ります。制約がない場合 (var・variable) は null を返します。</summary>
    public TypeRule? RuleOf(TypeSpec? spec)
    {
        if (spec is null || spec.IsAny) return null;
        bool nullable = spec.Nullable;
        if (spec.Primitive is { } kind)
        {
            Func<Expr, BoolExpr> core = kind switch
            {
                ValueKind.Number => IsNum,
                ValueKind.String => IsStr,
                ValueKind.Boolean => IsBool,
                ValueKind.Null or ValueKind.Void => IsNull,
                _ => v => IsObjOf(v, kind),
            };
            Func<Expr, BoolExpr> rule = nullable ? v => Or(core(v), IsNull(v)) : core;
            return new TypeRule { Display = spec.DisplayName, May = rule, Must = rule };
        }
        // クラス型: オブジェクトであることだけが分かります
        return new TypeRule
        {
            Display = spec.DisplayName,
            May = v => nullable ? Or(IsObjOf(v, ValueKind.Object), IsNull(v)) : IsObjOf(v, ValueKind.Object),
            Must = null,
        };
    }

    /// <summary>
    /// 型推論 (#type_inference) によって初期値 <paramref name="init"/> の型に固定される変数の型の制約。
    /// 初期値が null またはクラスのインスタンスの場合は型が固定されません。
    /// </summary>
    public TypeRule InferredRule(Expr init) => new()
    {
        Display = "初期値の",
        Inferred = true,
        May = v => Or(IsNull(init), IsObjOf(init, ValueKind.Object), And(Not(IsNull(v)), SameKind(v, init))),
        Must = v => Or(IsNull(init), And(Not(IsNull(v)), SameKind(v, init))),
    };

    /// <summary>リテラルの種類から型推論の制約を作ります (クラスのフィールドの初期値など)</summary>
    public TypeRule? InferredRuleOf(Expression? init) => init switch
    {
        LiteralExpression { Value: var v } when !v.IsNull => KindRule(v.Kind),
        InterpolatedStringExpression => KindRule(ValueKind.String),
        ArrayExpression => KindRule(ValueKind.Array),
        _ => null,
    };

    private TypeRule KindRule(ValueKind kind)
    {
        Func<Expr, BoolExpr> rule = kind switch
        {
            ValueKind.Number => IsNum,
            ValueKind.String => IsStr,
            ValueKind.Boolean => IsBool,
            _ => v => IsObjOf(v, kind),
        };
        return new TypeRule { Display = AliceType.FromKind(kind).Name, Inferred = true, May = rule, Must = rule };
    }

    // ----------------------------------------------------------------
    // 論理演算 (定数を畳み込みます)
    // ----------------------------------------------------------------

    public BoolExpr And(params BoolExpr[] xs)
    {
        var list = new List<BoolExpr>(xs.Length);
        foreach (var x in xs)
        {
            if (x.IsFalse) return False;
            if (!x.IsTrue) list.Add(x);
        }
        return list.Count switch { 0 => True, 1 => list[0], _ => Ctx.MkAnd(list) };
    }

    public BoolExpr Or(params BoolExpr[] xs)
    {
        var list = new List<BoolExpr>(xs.Length);
        foreach (var x in xs)
        {
            if (x.IsTrue) return True;
            if (!x.IsFalse) list.Add(x);
        }
        return list.Count switch { 0 => False, 1 => list[0], _ => Ctx.MkOr(list) };
    }

    public BoolExpr Not(BoolExpr x) => x.IsTrue ? False : x.IsFalse ? True : Ctx.MkNot(x);

    public BoolExpr Implies(BoolExpr a, BoolExpr b) => Or(Not(a), b);

    public Expr Ite(BoolExpr c, Expr a, Expr b)
    {
        if (c.IsTrue || a.Equals(b)) return a;
        if (c.IsFalse) return b;
        return Ctx.MkITE(c, a, b);
    }

    public BoolExpr Ite(BoolExpr c, BoolExpr a, BoolExpr b) => (BoolExpr)Ite(c, (Expr)a, b);

    // ----------------------------------------------------------------
    // 反例の表示
    // ----------------------------------------------------------------

    /// <summary>モデルにおける値を AliceScript の表記で返します</summary>
    public string Render(Model model, Expr value)
    {
        var v = model.Eval(value, true);
        if (v.IsApp && v.FuncDecl.Equals(m_num))
        {
            return NumberValue.FormatNumber(ToDouble(v.Args[0]));
        }
        if (v.IsApp && v.FuncDecl.Equals(m_bool))
        {
            return v.Args[0].IsTrue ? "true" : "false";
        }
        if (v.IsApp && v.FuncDecl.Equals(m_str))
        {
            return v.Args[0].IsString ? "\"" + UnescapeString(v.Args[0].String) + "\"" : "(文字列)";
        }
        if (v.IsApp && v.FuncDecl.Equals(m_obj))
        {
            return v.Args[0] is IntNum k ? $"({AliceType.FromKind((ValueKind)k.Int).Name})" : "(オブジェクト)";
        }
        return "null";
    }

    /// <summary>浮動小数点数の定数を double にします</summary>
    public double ToDouble(Expr fp)
    {
        var f = (FPExpr)fp;
        if (Ctx.MkFPIsNaN(f).Simplify().IsTrue) return double.NaN;
        var bits = Ctx.MkFPToIEEEBV(f).Simplify();
        return bits is BitVecNum bv ? BitConverter.Int64BitsToDouble((long)bv.UInt64) : double.NaN;
    }
}
