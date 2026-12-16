using System.Numerics;
using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

// Complex numbers, as Mathcad's: 3+4i (or j), with units. Roots and logarithms of negative
// numbers give them; Re, Im, arg and conj take them apart. A result whose imaginary part is
// exactly 0 is an ordinary value again. Matrices and the other functions take real values.
public sealed partial class Evaluator
{
    /// <summary>Functions that take complex numbers (and give Re, Im, arg and conj of real ones too).</summary>
    public static IReadOnlySet<string> ComplexFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Re", "Im", "arg", "conj", "sqrt", "abs", "exp", "ln", "log", "sin", "cos", "tan", "sinh", "cosh", "tanh",
    };

    private const string ComplexOnlyMessage = "takes real values, not a complex number; take Re(…), Im(…) or abs(…) of it first";

    /// <summary>A complex result: an ordinary value when its imaginary part is exactly 0.</summary>
    private static Value ComplexOf(Complex z, Dimension dimension) =>
        z.Imaginary == 0 ? new ScalarValue(new Quantity(z.Real, dimension)) : new ComplexValue(z.Real, z.Imaginary, dimension);

    private static (Complex Number, Dimension Dimension)? AsComplex(Value value) => value switch
    {
        ComplexValue c => (c.Number, c.Dimension),
        ScalarValue { Quantity: var q } => (new Complex(q.Magnitude, 0), q.Dimension),
        _ => null,
    };

    // True when the call goes to CallComplexFunction: a complex argument, Re/Im/arg/conj, or
    // the square root or logarithm of a negative number.
    private static bool IsComplexCall(FunctionCall call, Value[] arguments) =>
        ComplexFunctions.Contains(call.Name)
        && (arguments.Any(a => a is ComplexValue)
            || call.Name is "Re" or "Im" or "arg" or "conj"
            || call.Name is "sqrt" or "ln" or "log" && arguments is [ScalarValue { Quantity.Magnitude: < 0 }]);

    private Value CallComplexFunction(FunctionCall call, Value[] arguments)
    {
        if (arguments.Length != 1)
            return Fail(DiagnosticCode.WrongArgumentCount, $"'{call.Name}' of a complex number takes 1 argument but was given {arguments.Length}.", call.Span);
        if (AsComplex(arguments[0]) is not var (z, dimension))
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes a single value.", call.Arguments[0].Span);

        switch (call.Name)
        {
            case "Re":
                return new Quantity(z.Real, dimension);
            case "Im":
                return new Quantity(z.Imaginary, dimension);
            case "abs":
                return new Quantity(z.Magnitude, dimension);
            case "arg":
                return Quantity.Dimensionless(z.Phase);   // from −π to π
            case "conj":
                return ComplexOf(Complex.Conjugate(z), dimension);
            case "sqrt":
                // The principal root; the unit's square root, as for a real value.
                return ComplexOf(Complex.Sqrt(z), dimension.Pow(new Rational(1, 2)));
        }

        if (!dimension.IsDimensionless)
            return Fail(DiagnosticCode.DimensionMismatch, $"'{call.Name}' expects a dimensionless value, but got {Describe(dimension)}.", call.Arguments[0].Span);
        var value = call.Name switch
        {
            "exp" => Complex.Exp(z),
            "ln" => Complex.Log(z),
            "log" => Complex.Log10(z),
            "sin" => Complex.Sin(z),
            "cos" => Complex.Cos(z),
            "tan" => Complex.Tan(z),
            "sinh" => Complex.Sinh(z),
            "cosh" => Complex.Cosh(z),
            _ => Complex.Tanh(z),
        };
        if (z == Complex.Zero && call.Name is "ln" or "log")
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' of 0 is not defined.", call.Arguments[0].Span);
        return ComplexOf(value, default(Dimension));
    }

    // + − × ÷ ^ with a complex operand (or a negative number to a fractional power), and = and ≠.
    private Value ApplyComplex(BinaryExpression node, Value left, Value right, ref bool failed)
    {
        failed = true;
        if (AsComplex(left) is not var (a, da) || AsComplex(right) is not var (b, db))
            return Fail(DiagnosticCode.InvalidArgument, "Complex numbers go with single values; matrices and texts hold real values only.", node.Span);
        // A plain 0 takes the other side's unit, as for real values.
        if (node.Operator is BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Equal or BinaryOperator.NotEqual && da != db)
        {
            if (a == Complex.Zero && da.IsDimensionless) da = db;
            else if (b == Complex.Zero && db.IsDimensionless) db = da;
        }
        Value result;
        switch (node.Operator)
        {
            case BinaryOperator.Add or BinaryOperator.Subtract:
                if (da != db)
                    return Fail(DiagnosticCode.DimensionMismatch, $"Cannot {(node.Operator == BinaryOperator.Add ? "add" : "subtract")} {Describe(da)} and {Describe(db)}: the units are not compatible.", node.Span);
                result = ComplexOf(node.Operator == BinaryOperator.Add ? a + b : a - b, da);
                break;
            case BinaryOperator.Multiply:
                result = ComplexOf(a * b, da.Multiply(db));
                break;
            case BinaryOperator.Divide:
                if (b == Complex.Zero)
                    return Fail(DiagnosticCode.DivisionByZero, "Division by zero.", node.Right.Span);
                result = ComplexOf(a / b, da.Divide(db));
                break;
            case BinaryOperator.Power:
            {
                if (!db.IsDimensionless)
                    return Fail(DiagnosticCode.DimensionedExponent, $"An exponent must be dimensionless, but this one is in {Describe(db)}.", node.Right.Span);
                var dimension = default(Dimension);
                if (!da.IsDimensionless)
                {
                    if (b.Imaginary != 0 || !Rational.TryFromDouble(b.Real, Parser.MaxExponentDenominator, out var rational))
                        return Fail(DiagnosticCode.NonRationalExponent, $"A value in {Describe(da)} can only be raised to a simple real fraction such as 2, -1 or 0.5.", node.Right.Span);
                    dimension = da.Pow(rational);
                }
                // A whole real exponent multiplies exactly (i^2 = −1, not −1 + 1e−16i).
                result = b.Imaginary == 0 && b.Real == Math.Floor(b.Real) && Math.Abs(b.Real) <= 64
                    ? ComplexOf(WholePower(a, (int)b.Real), dimension)
                    : ComplexOf(a == Complex.Zero ? Complex.Zero : Complex.Pow(a, b), dimension);
                break;
            }
            case BinaryOperator.Equal or BinaryOperator.NotEqual:
            {
                if (da != db)
                    return Fail(DiagnosticCode.DimensionMismatch, $"Cannot compare {Describe(da)} with {Describe(db)}.", node.Span);
                var same = a == b;
                result = Quantity.Dimensionless((node.Operator == BinaryOperator.Equal) == same ? 1 : 0);
                break;
            }
            default:
                return Fail(DiagnosticCode.InvalidArgument, "Complex numbers have no order: compare their Re(…), Im(…) or abs(…) instead.", node.Span);
        }
        failed = false;
        return result;
    }

    private static Complex WholePower(Complex z, int n)
    {
        if (n < 0)
            return Complex.One / WholePower(z, -n);
        var result = Complex.One;
        for (var k = 0; k < n; k++)
            result *= z;
        return result;
    }
}
