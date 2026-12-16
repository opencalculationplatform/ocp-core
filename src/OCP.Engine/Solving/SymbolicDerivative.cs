using OCP.Engine.Syntax;

namespace OCP.Engine.Solving;

/// <summary>
/// The exact derivative of an expression with respect to one variable, as another expression
/// the evaluator runs with the same scope (and so the same units). Covers arithmetic, powers
/// and the elementary built-in functions; anything else (user-defined functions, sums,
/// integrals, min, max, comparisons involving the variable) gives null, and the solver then
/// uses a numerical derivative and says so.
/// </summary>
public static class SymbolicDerivative
{
    private static readonly NumberLiteral Zero = new(0, default);
    private static readonly NumberLiteral One = new(1, default);
    private static readonly NumberLiteral Two = new(2, default);

    public static ExpressionNode? Differentiate(ExpressionNode node, string variable)
    {
        if (!Depends(node, variable))
            return Zero;
        return node switch
        {
            VariableReference => One,
            UnaryExpression { Operator: UnaryOperator.Negate } u => Neg(Differentiate(u.Operand, variable)),
            UnaryExpression { Operator: UnaryOperator.Plus } u => Differentiate(u.Operand, variable),
            BinaryExpression b => Binary(b, variable),
            FunctionCall call => Function(call, variable),
            _ => null,
        };
    }

    /// <summary>True when the variable occurs in the expression.</summary>
    public static bool Depends(ExpressionNode node, string variable) => node switch
    {
        VariableReference v => v.Name == variable,
        NumberLiteral or ImaginaryLiteral or QuantityLiteral or TextLiteral => false,
        UnaryExpression u => Depends(u.Operand, variable),
        BinaryExpression b => Depends(b.Left, variable) || Depends(b.Right, variable),
        FunctionCall call => call.Arguments.Any(a => Depends(a, variable)),
        MatrixLiteral m => m.Rows.Any(r => r.Any(e => Depends(e, variable))),
        IndexExpression i => Depends(i.Target, variable) || i.Indices.Any(e => Depends(e, variable)),
        SumExpression s => Depends(s.Lower, variable) || Depends(s.Upper, variable) || (s.Index != variable && Depends(s.Body, variable)),
        IntegralExpression s => Depends(s.Lower, variable) || Depends(s.Upper, variable) || (s.Variable != variable && Depends(s.Integrand, variable)),
        ConditionalExpression c => c.Branches.Any(b => Depends(b.Condition, variable) || Depends(b.Value, variable)) || (c.Otherwise is { } o && Depends(o, variable)),
        _ => true,
    };

    private static ExpressionNode? Binary(BinaryExpression b, string x)
    {
        var (u, v) = (b.Left, b.Right);
        switch (b.Operator)
        {
            case BinaryOperator.Add or BinaryOperator.Subtract:
            {
                if (Differentiate(u, x) is not { } du || Differentiate(v, x) is not { } dv)
                    return null;
                return b.Operator == BinaryOperator.Add ? Add(du, dv) : Sub(du, dv);
            }
            case BinaryOperator.Multiply:
            {
                if (Differentiate(u, x) is not { } du || Differentiate(v, x) is not { } dv)
                    return null;
                return Add(Mul(du, v), Mul(u, dv));
            }
            case BinaryOperator.Divide:
            {
                if (Differentiate(u, x) is not { } du || Differentiate(v, x) is not { } dv)
                    return null;
                if (IsZero(dv))
                    return Div(du, v);
                return Div(Sub(Mul(du, v), Mul(u, dv)), Pow(v, Two));
            }
            case BinaryOperator.Power:
            {
                if (!Depends(v, x))
                {
                    // d(u^c) = c·u^(c−1)·du
                    if (Differentiate(u, x) is not { } du)
                        return null;
                    var reduced = v is NumberLiteral n ? new NumberLiteral(n.Value - 1, default) : (ExpressionNode)Bin(BinaryOperator.Subtract, v, One);
                    return Mul(Mul(v, Pow(u, reduced)), du);
                }
                if (Differentiate(v, x) is not { } dv)
                    return null;
                if (!Depends(u, x))
                    return Mul(Mul(b, Call("ln", u)), dv); // d(c^v) = c^v·ln c·dv
                if (Differentiate(u, x) is not { } du2)
                    return null;
                // d(u^v) = u^v·(dv·ln u + v·du/u)
                return Mul(b, Add(Mul(dv, Call("ln", u)), Div(Mul(v, du2), u)));
            }
            default:
                return null; // Comparisons are steps: no useful derivative.
        }
    }

    private static ExpressionNode? Function(FunctionCall call, string x)
    {
        if (call.Arguments.Count != 1 || Differentiate(call.Arguments[0], x) is not { } du)
            return null;
        var u = call.Arguments[0];
        ExpressionNode? outer = call.Name switch
        {
            "sqrt" => Div(One, Mul(Two, call)),
            "sin" => Call("cos", u),
            "cos" => Neg(Call("sin", u)),
            "tan" => Div(One, Pow(Call("cos", u), Two)),
            "asin" => Div(One, Call("sqrt", Sub(One, Pow(u, Two)))),
            "acos" => Neg(Div(One, Call("sqrt", Sub(One, Pow(u, Two))))),
            "atan" => Div(One, Add(One, Pow(u, Two))),
            "exp" => call,
            "ln" => Div(One, u),
            "log" => Div(One, Mul(u, Call("ln", new NumberLiteral(10, default)))),
            "abs" => Div(u, call),
            _ => null,
        };
        return outer is null ? null : Mul(outer, du);
    }

    private static bool IsZero(ExpressionNode node) => node is NumberLiteral { Value: 0 };

    private static bool IsOne(ExpressionNode node) => node is NumberLiteral { Value: 1 };

    private static BinaryExpression Bin(BinaryOperator op, ExpressionNode left, ExpressionNode right) => new(op, left, right, default, default);

    private static FunctionCall Call(string name, ExpressionNode argument) => new(name, default, [argument], default);

    // The builders drop terms that are exactly zero and factors that are exactly one, so the
    // derivative of a polynomial stays small.
    private static ExpressionNode? Neg(ExpressionNode? a) => a switch
    {
        null => null,
        NumberLiteral n => new NumberLiteral(-n.Value, default),
        _ => new UnaryExpression(UnaryOperator.Negate, a, default),
    };

    private static ExpressionNode Add(ExpressionNode a, ExpressionNode b) => IsZero(a) ? b : IsZero(b) ? a : Bin(BinaryOperator.Add, a, b);

    private static ExpressionNode Sub(ExpressionNode a, ExpressionNode b) => IsZero(b) ? a : IsZero(a) ? Neg(b)! : Bin(BinaryOperator.Subtract, a, b);

    private static ExpressionNode Mul(ExpressionNode a, ExpressionNode b) =>
        IsZero(a) || IsZero(b) ? Zero : IsOne(a) ? b : IsOne(b) ? a : Bin(BinaryOperator.Multiply, a, b);

    private static ExpressionNode Div(ExpressionNode a, ExpressionNode b) => IsZero(a) ? Zero : IsOne(b) ? a : Bin(BinaryOperator.Divide, a, b);

    private static ExpressionNode Pow(ExpressionNode a, ExpressionNode b) => IsOne(b) ? a : Bin(BinaryOperator.Power, a, b);
}
