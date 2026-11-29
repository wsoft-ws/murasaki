using System.Globalization;
using System.Text;
using Murasaki.Ast;

namespace Murasaki.Runtime;

/// <summary>
/// 演算子の意味論。Losetta の Parser.MergeCells と互換の振る舞いをします。
/// </summary>
public static class Operators
{
    public static AliceValue Binary(BinaryOperator op, AliceValue left, AliceValue right)
    {
        switch (op)
        {
            case BinaryOperator.Equal:
                return AliceValue.FromBool(left.ValueEquals(right));
            case BinaryOperator.NotEqual:
                return AliceValue.FromBool(!left.ValueEquals(right));
            case BinaryOperator.NullCoalescing:
                return left.IsNull ? right : left;
            case BinaryOperator.LogicalAnd:
                return AliceValue.FromBool(left.AsBool() && right.AsBool());
            case BinaryOperator.LogicalOr:
                return AliceValue.FromBool(left.AsBool() || right.AsBool());
        }

        if (left is NumberValue ln && right is NumberValue rn)
        {
            return Numbers(op, ln.Value, rn.Value);
        }
        if (left is BooleanValue lb && right is BooleanValue rb)
        {
            return Booleans(op, lb.Value, rb.Value);
        }
        if (op == BinaryOperator.Add && (left is StringValue || right is StringValue))
        {
            return new StringValue(left.AsString() + right.AsString());
        }
        if (left is StringValue ls && right is StringValue rs)
        {
            return Strings(op, ls.Value, rs.Value);
        }
        if (left is ArrayValue la)
        {
            return Arrays(op, la, right);
        }
        if (left is DelegateValue ld && right is DelegateValue rd)
        {
            return Delegates(op, ld, rd);
        }
        if (left is BytesValue lbytes && right is BytesValue rbytes && op == BinaryOperator.Add)
        {
            var result = new byte[lbytes.Value.Length + rbytes.Value.Length];
            lbytes.Value.CopyTo(result, 0);
            rbytes.Value.CopyTo(result, lbytes.Value.Length);
            return new BytesValue(result);
        }
        throw InvalidOperands(op, left, right);
    }

    private static AliceException InvalidOperands(BinaryOperator op, AliceValue left, AliceValue right)
        => new($"`{AliceType.Of(left)}`型と`{AliceType.Of(right)}`型の間で演算子`{Symbol(op)}`を使用することはできません", ErrorCode.INVALID_OPERAND);

    public static string Symbol(BinaryOperator op) => op switch
    {
        BinaryOperator.Add => "+",
        BinaryOperator.Subtract => "-",
        BinaryOperator.Multiply => "*",
        BinaryOperator.Divide => "/",
        BinaryOperator.Modulo => "%",
        BinaryOperator.Power => "**",
        BinaryOperator.ShiftLeft => "<<",
        BinaryOperator.ShiftRight => ">>",
        BinaryOperator.Less => "<",
        BinaryOperator.Greater => ">",
        BinaryOperator.LessEqual => "<=",
        BinaryOperator.GreaterEqual => ">=",
        BinaryOperator.Equal => "==",
        BinaryOperator.NotEqual => "!=",
        BinaryOperator.BitAnd => "&",
        BinaryOperator.BitOr => "|",
        BinaryOperator.BitXor => "^",
        BinaryOperator.LogicalAnd => "&&",
        BinaryOperator.LogicalOr => "||",
        BinaryOperator.NullCoalescing => "??",
        _ => op.ToString(),
    };

    private static int ToInt(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d) || d < int.MinValue || d > int.MaxValue)
        {
            throw new AliceException("数値が整数の範囲外です", ErrorCode.NUMBER_OUT_OF_RANGE);
        }
        return (int)d;
    }

    private static AliceValue Numbers(BinaryOperator op, double a, double b) => op switch
    {
        BinaryOperator.Add => NumberValue.Of(a + b),
        BinaryOperator.Subtract => NumberValue.Of(a - b),
        BinaryOperator.Multiply => NumberValue.Of(a * b),
        BinaryOperator.Divide => NumberValue.Of(a / b),
        BinaryOperator.Modulo => NumberValue.Of(a % b),
        BinaryOperator.Power => NumberValue.Of(Math.Pow(a, b)),
        BinaryOperator.ShiftLeft => NumberValue.Of(ToInt(a) << ToInt(b)),
        BinaryOperator.ShiftRight => NumberValue.Of(ToInt(a) >> ToInt(b)),
        BinaryOperator.BitAnd => NumberValue.Of(ToInt(a) & ToInt(b)),
        BinaryOperator.BitOr => NumberValue.Of(ToInt(a) | ToInt(b)),
        BinaryOperator.BitXor => NumberValue.Of(ToInt(a) ^ ToInt(b)),
        BinaryOperator.Less => AliceValue.FromBool(a < b),
        BinaryOperator.Greater => AliceValue.FromBool(a > b),
        BinaryOperator.LessEqual => AliceValue.FromBool(a <= b),
        BinaryOperator.GreaterEqual => AliceValue.FromBool(a >= b),
        _ => throw InvalidOperands(op, NumberValue.Of(a), NumberValue.Of(b)),
    };

    private static AliceValue Booleans(BinaryOperator op, bool a, bool b) => op switch
    {
        BinaryOperator.BitAnd => AliceValue.FromBool(a & b),
        BinaryOperator.BitOr => AliceValue.FromBool(a | b),
        BinaryOperator.BitXor => AliceValue.FromBool(a ^ b),
        _ => throw InvalidOperands(op, AliceValue.FromBool(a), AliceValue.FromBool(b)),
    };

    private static AliceValue Strings(BinaryOperator op, string a, string b) => op switch
    {
        BinaryOperator.Less => AliceValue.FromBool(string.CompareOrdinal(a, b) < 0),
        BinaryOperator.Greater => AliceValue.FromBool(string.CompareOrdinal(a, b) > 0),
        BinaryOperator.LessEqual => AliceValue.FromBool(string.CompareOrdinal(a, b) <= 0),
        BinaryOperator.GreaterEqual => AliceValue.FromBool(string.CompareOrdinal(a, b) >= 0),
        _ => throw InvalidOperands(op, new StringValue(a), new StringValue(b)),
    };

    private static AliceValue Arrays(BinaryOperator op, ArrayValue left, AliceValue right)
    {
        switch (op)
        {
            case BinaryOperator.Add:
                {
                    var result = left.ShallowCopy();
                    if (right is ArrayValue ra)
                    {
                        result.Items.AddRange(ra.Items);
                    }
                    else
                    {
                        result.Items.Add(right);
                    }
                    return result;
                }
            case BinaryOperator.Subtract:
                {
                    var result = left.ShallowCopy();
                    int index = result.Items.FindIndex(v => v.ValueEquals(right));
                    if (index >= 0) result.RemoveAt(index);
                    return result;
                }
            default:
                throw InvalidOperands(op, left, right);
        }
    }

    private static AliceValue Delegates(BinaryOperator op, DelegateValue left, DelegateValue right)
    {
        switch (op)
        {
            case BinaryOperator.Add:
                return new DelegateValue(left.Functions.Concat(right.Functions).ToList());
            case BinaryOperator.Subtract:
                {
                    var list = left.Functions.ToList();
                    foreach (var f in right.Functions)
                    {
                        int index = list.FindLastIndex(x => DelegateValue.SameCallable(x, f));
                        if (index >= 0) list.RemoveAt(index);
                    }
                    return new DelegateValue(list);
                }
            default:
                throw InvalidOperands(op, left, right);
        }
    }

    public static AliceValue Unary(UnaryOperator op, AliceValue operand)
    {
        switch (op)
        {
            case UnaryOperator.Not:
                return AliceValue.FromBool(!operand.AsBool());
            case UnaryOperator.Minus when operand is NumberValue n:
                return NumberValue.Of(-n.Value);
            case UnaryOperator.Plus when operand is NumberValue:
                return operand;
            case UnaryOperator.BitNot when operand is NumberValue n:
                return NumberValue.Of(~ToInt(n.Value));
            default:
                throw new AliceException($"`{AliceType.Of(operand)}`型の値に単項演算子を使用することはできません", ErrorCode.INVALID_OPERAND);
        }
    }

    /// <summary>値を指定された型に変換します (as 演算子・Convert メソッド)。変換できない場合は null を返します。</summary>
    public static AliceValue Convert(AliceValue value, AliceType type, bool throwError = false)
    {
        if (type.IsAny || (!value.IsNull && type.Matches(value)))
        {
            return value;
        }
        if (value.IsNull)
        {
            return AliceValue.Null;
        }
        AliceValue? result = type.Kind switch
        {
            ValueKind.String => new StringValue(value is ClassInstance ci && Interpreter.Current is { } interp ? ci.ToDisplayString(interp) : value.AsString()),
            ValueKind.Number => value switch
            {
                StringValue s when double.TryParse(s.Value.Replace("_", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) => NumberValue.Of(d),
                BooleanValue b => NumberValue.Of(b.Value ? 1 : 0),
                EnumValue => null,
                _ => null,
            },
            ValueKind.Boolean => value switch
            {
                StringValue s when bool.TryParse(s.Value.Trim(), out bool b) => AliceValue.FromBool(b),
                NumberValue n => AliceValue.FromBool(n.Value != 0),
                _ => null,
            },
            ValueKind.Array => value switch
            {
                StringValue s => new ArrayValue(s.Value.Select(c => (AliceValue)new StringValue(c.ToString()))),
                BytesValue b => new ArrayValue(b.Value.Select(x => (AliceValue)NumberValue.Of(x))),
                DelegateValue d => new ArrayValue(d.Functions.Select(f => (AliceValue)new DelegateValue(f))),
                _ => new ArrayValue(new[] { value }),
            },
            ValueKind.Bytes => value switch
            {
                StringValue s => new BytesValue(Encoding.UTF8.GetBytes(s.Value)),
                ArrayValue a when a.Items.All(i => i is NumberValue) => new BytesValue(a.Items.Select(i => (byte)((NumberValue)i).Value).ToArray()),
                NumberValue n => new BytesValue(BitConverter.GetBytes(n.Value)),
                _ => null,
            },
            ValueKind.Delegate => null,
            _ => null,
        };
        if (result is null && throwError)
        {
            throw new AliceException($"`{AliceType.Of(value)}`型の値を`{type}`型に変換できません", ErrorCode.COULDNT_CONVERT_VARIABLE);
        }
        return result ?? AliceValue.Null;
    }

    /// <summary>2つの値を比較します (並べ替えなどで使用)</summary>
    public static int Compare(AliceValue a, AliceValue b)
    {
        if (a is NumberValue na && b is NumberValue nb) return na.Value.CompareTo(nb.Value);
        if (a is StringValue sa && b is StringValue sb) return string.CompareOrdinal(sa.Value, sb.Value);
        if (a is BooleanValue ba && b is BooleanValue bb) return ba.Value.CompareTo(bb.Value);
        if (a.IsNull && b.IsNull) return 0;
        if (a.IsNull) return -1;
        if (b.IsNull) return 1;
        if (a.Kind != b.Kind) return a.Kind.CompareTo(b.Kind);
        return string.CompareOrdinal(a.AsString(), b.AsString());
    }

    /// <summary>値を複製します。配列の場合は deep が true なら要素も複製します。</summary>
    public static AliceValue Clone(AliceValue value, bool deep)
    {
        switch (value)
        {
            case ArrayValue a:
                {
                    var copy = a.ShallowCopy();
                    if (deep)
                    {
                        for (int i = 0; i < copy.Items.Count; i++) copy.Items[i] = Clone(copy.Items[i], true);
                    }
                    return copy;
                }
            case BytesValue b:
                return new BytesValue((byte[])b.Value.Clone());
            default:
                return value;
        }
    }
}

/// <summary>
/// 値の等価性に基づく比較子 (Distinct などで使用)
/// </summary>
public sealed class AliceValueComparer : IEqualityComparer<AliceValue>, IComparer<AliceValue>
{
    public static readonly AliceValueComparer Instance = new();
    public bool Equals(AliceValue? x, AliceValue? y) => x is null ? y is null : y is not null && x.ValueEquals(y);
    public int GetHashCode(AliceValue obj) => obj.ValueHashCode();
    public int Compare(AliceValue? x, AliceValue? y) => Operators.Compare(x ?? AliceValue.Null, y ?? AliceValue.Null);
}
