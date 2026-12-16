using OCP.Engine.Syntax;

namespace OCP.Engine.Solving;

public enum PolynomialCase
{
    /// <summary>One root of a linear equation.</summary>
    Linear,
    TwoRealRoots,
    RepeatedRoot,
    /// <summary>Two complex conjugate roots and no real one.</summary>
    ComplexRoots,
    /// <summary>The equation holds for every value of the unknown.</summary>
    Identity,
    /// <summary>The equation holds for no value of the unknown (e.g. 0 = 1).</summary>
    Contradiction,
}

/// <summary>Roots of a·x² + b·x + c = 0 as SI magnitudes; complex roots are Real ± i·Imaginary.</summary>
public sealed record PolynomialRoots(PolynomialCase Case, IReadOnlyList<double> Real, double ComplexReal = double.NaN, double ComplexImaginary = double.NaN);

/// <summary>
/// The analytical part of the solver: decides from the expression's structure whether an
/// equation is a polynomial of degree at most two in the unknown, and solves those in closed
/// form. It is not general symbolic algebra; anything else is left to the numerical methods.
/// </summary>
public static class PolynomialSolver
{
    /// <summary>
    /// The degree of the expression as a polynomial in the variable, or null when it is not a
    /// polynomial: the variable under a function, in a denominator, in an exponent, or raised
    /// to anything but a whole non-negative number. <paramref name="reason"/> says which.
    /// </summary>
    public static int? Degree(ExpressionNode node, string variable, out string? reason)
    {
        reason = null;
        if (!SymbolicDerivative.Depends(node, variable))
            return 0;
        switch (node)
        {
            case VariableReference:
                return 1;
            case UnaryExpression { Operator: UnaryOperator.Not }:
                reason = $"{variable} appears in a logical expression";
                return null;
            case UnaryExpression u:
                return Degree(u.Operand, variable, out reason);
            case BinaryExpression b:
            {
                switch (b.Operator)
                {
                    case BinaryOperator.Add or BinaryOperator.Subtract:
                        return Degree(b.Left, variable, out reason) is { } l && Degree(b.Right, variable, out reason) is { } r ? Math.Max(l, r) : null;
                    case BinaryOperator.Multiply:
                        return Degree(b.Left, variable, out reason) is { } l2 && Degree(b.Right, variable, out reason) is { } r2 ? l2 + r2 : null;
                    case BinaryOperator.Divide:
                        if (SymbolicDerivative.Depends(b.Right, variable))
                        {
                            reason = $"{variable} appears in a denominator";
                            return null;
                        }
                        return Degree(b.Left, variable, out reason);
                    case BinaryOperator.Power:
                        if (SymbolicDerivative.Depends(b.Right, variable))
                        {
                            reason = $"{variable} appears in an exponent";
                            return null;
                        }
                        if (b.Right is NumberLiteral { Value: >= 0 and <= 64 } n && n.Value == Math.Floor(n.Value))
                            return Degree(b.Left, variable, out reason) is { } d ? d * (int)n.Value : null;
                        reason = $"{variable} is raised to a power that is not a whole number";
                        return null;
                    default:
                        reason = $"{variable} appears in a comparison or a logical expression";
                        return null;
                }
            }
            case FunctionCall call:
                reason = $"{variable} appears inside {call.Name}()";
                return null;
            default:
                reason = $"{variable} appears in a sum, integral, matrix or condition";
                return null;
        }
    }

    /// <summary>
    /// Solves a·x² + b·x + c = 0. Coefficients are compared with <paramref name="scale"/>, the
    /// size of the equation's terms, so a coefficient that is zero up to rounding counts as zero.
    /// </summary>
    /// <param name="x">A typical size of the unknown, to compare a·x², b·x and c.</param>
    public static PolynomialRoots Solve(double a, double b, double c, double scale, double x = 1)
    {
        const double zero = 1e-13;
        var size = Math.Max(scale, Math.Max(Math.Abs(a * x * x), Math.Max(Math.Abs(b * x), Math.Abs(c))));
        if (size == 0)
            return new PolynomialRoots(PolynomialCase.Identity, []);
        var aZero = Math.Abs(a * x * x) <= zero * size;
        var bZero = Math.Abs(b * x) <= zero * size;
        if (aZero && bZero)
            return new PolynomialRoots(Math.Abs(c) <= zero * size ? PolynomialCase.Identity : PolynomialCase.Contradiction, []);
        if (aZero)
            return new PolynomialRoots(PolynomialCase.Linear, [-c / b]);

        var discriminant = b * b - 4 * a * c;
        if (Math.Abs(discriminant) <= 1e-12 * Math.Max(b * b, Math.Abs(4 * a * c)))
            return new PolynomialRoots(PolynomialCase.RepeatedRoot, [-b / (2 * a)]);
        if (discriminant < 0)
            return new PolynomialRoots(PolynomialCase.ComplexRoots, [], -b / (2 * a), Math.Sqrt(-discriminant) / (2 * Math.Abs(a)));

        // The numerically stable form: no cancellation between −b and √D.
        var q = -0.5 * (b + Math.CopySign(Math.Sqrt(discriminant), b));
        var roots = new[] { q / a, c / q };
        Array.Sort(roots);
        return new PolynomialRoots(PolynomialCase.TwoRealRoots, roots);
    }
}
