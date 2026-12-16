using System.Numerics;
using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

// Matrices with complex elements, as an AC circuit's admittances: Y·V = I, V := lsolve(Y, I).
// They add, subtract, multiply, divide by a value or element by element, take whole powers
// (−1: the inverse), det and lsolve; the functions that move elements keep them, and Re, Im,
// abs, arg, conj and the other complex functions go element by element. Anything else takes
// real values only and says so.
public sealed partial class Evaluator
{
    /// <summary>Built-in functions that take a matrix with complex elements, besides <see cref="ComplexFunctions"/>.</summary>
    public static IReadOnlySet<string> ComplexMatrixFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "transpose", "rows", "cols", "length", "last", "matrow", "matcol", "submatrix", "augment", "stack", "reverse", "det", "lsolve", "IsString",
    };

    private const string ComplexMatrixMessage = "takes real values, not a matrix with complex numbers; take Re(…), Im(…) or abs(…) of it first";

    private static (Complex[] Z, Dimension[] D) Parts(MatrixValue m)
    {
        var z = new Complex[m.Elements.Count];
        var d = new Dimension[m.Elements.Count];
        for (var i = 0; i < z.Length; i++)
        {
            z[i] = new Complex(m.Elements[i].Magnitude, m.Imaginary(i));
            d[i] = m.Elements[i].Dimension;
        }
        return (z, d);
    }

    private static MatrixValue Build(int rows, int columns, Complex[] z, Dimension[] d) =>
        MatrixValue.FromCells(rows, columns, Enumerable.Range(0, z.Length).Select(i => ComplexOf(z[i], d[i])));

    private static bool IsComplexMatrixOperation(Value left, Value right) =>
        left is MatrixValue { HasComplex: true } || right is MatrixValue { HasComplex: true }
        || left is ComplexValue && right is MatrixValue || left is MatrixValue && right is ComplexValue;

    // A dimension shared by every element (a 0 takes the others'), or null when they differ.
    private static Dimension? Shared(Complex[] z, Dimension[] d)
    {
        Dimension? shared = null;
        for (var i = 0; i < z.Length; i++)
        {
            if (z[i] == Complex.Zero && d[i].IsDimensionless)
                continue;
            if (shared is { } s && s != d[i])
                return null;
            shared = d[i];
        }
        return shared ?? default(Dimension);
    }

    private Value ApplyComplexMatrix(BinaryExpression node, Value left, Value right, ref bool failed)
    {
        failed = true;
        if (left is TextValue || right is TextValue || left is MatrixValue { HasTexts: true } || right is MatrixValue { HasTexts: true })
            return Fail(DiagnosticCode.InvalidArgument, TextMatrixMessage, node.Span);
        var a = left as MatrixValue;
        var b = right as MatrixValue;
        (Complex Z, Dimension D)? Single(Value v) => AsComplex(v) is var (z, d) ? (z, d) : null;
        Value result;
        switch (node.Operator)
        {
            case BinaryOperator.Add or BinaryOperator.Subtract when a is not null && b is not null:
            {
                if (a.Rows != b.Rows || a.Columns != b.Columns)
                    return Fail(DiagnosticCode.InvalidArgument, $"Cannot {(node.Operator == BinaryOperator.Add ? "add" : "subtract")} a {Size(a)} and a {Size(b)} matrix: the sizes differ.", node.Span);
                var (za, da) = Parts(a);
                var (zb, db) = Parts(b);
                var z = new Complex[za.Length];
                var d = new Dimension[za.Length];
                for (var i = 0; i < z.Length; i++)
                {
                    if (da[i] != db[i] && !(za[i] == Complex.Zero && da[i].IsDimensionless) && !(zb[i] == Complex.Zero && db[i].IsDimensionless))
                        return Fail(DiagnosticCode.DimensionMismatch, $"Cannot {(node.Operator == BinaryOperator.Add ? "add" : "subtract")} {Describe(da[i])} and {Describe(db[i])}: the units are not compatible.", node.Span);
                    z[i] = node.Operator == BinaryOperator.Add ? za[i] + zb[i] : za[i] - zb[i];
                    d[i] = za[i] == Complex.Zero && da[i].IsDimensionless ? db[i] : da[i];
                }
                result = Build(a.Rows, a.Columns, z, d);
                break;
            }
            case BinaryOperator.Multiply when a is null || b is null:
            {
                var (matrix, scalar) = a is null ? (b!, Single(left)) : (a, Single(right));
                if (scalar is not var (k, dk))
                    return Fail(DiagnosticCode.InvalidArgument, "A matrix is multiplied by a single value or another matrix.", node.Span);
                var (z, d) = Parts(matrix);
                result = Build(matrix.Rows, matrix.Columns, z.Select(v => v * k).ToArray(), d.Select(x => x.Multiply(dk)).ToArray());
                break;
            }
            case BinaryOperator.Multiply:
            {
                if (a!.Columns != b!.Rows)
                    return Fail(DiagnosticCode.InvalidArgument, $"Cannot multiply a {Size(a)} by a {Size(b)} matrix: the first needs as many columns as the second has rows.", node.Span);
                var (za, da) = Parts(a);
                var (zb, db) = Parts(b);
                var z = new Complex[a.Rows * b.Columns];
                var d = new Dimension[z.Length];
                for (var r = 0; r < a.Rows; r++)
                {
                    for (var c = 0; c < b.Columns; c++)
                    {
                        Dimension? unit = null;
                        var sum = Complex.Zero;
                        for (var k = 0; k < a.Columns; k++)
                        {
                            var (x, y) = (za[r * a.Columns + k], zb[k * b.Columns + c]);
                            var term = da[r * a.Columns + k].Multiply(db[k * b.Columns + c]);
                            if (x != Complex.Zero && y != Complex.Zero)
                            {
                                if (unit is { } u && u != term)
                                    return Fail(DiagnosticCode.DimensionMismatch, "The products in a matrix product must share a unit.", node.Span);
                                unit = term;
                            }
                            sum += x * y;
                        }
                        z[r * b.Columns + c] = sum;
                        d[r * b.Columns + c] = unit ?? da[r * a.Columns].Multiply(db[c]);
                    }
                }
                _steps += a.Rows * a.Columns * b.Columns;
                result = Build(a.Rows, b.Columns, z, d);
                break;
            }
            case BinaryOperator.Divide when a is not null && b is null:
            {
                if (Single(right) is not var (k, dk) || k == Complex.Zero)
                    return Fail(DiagnosticCode.DivisionByZero, "Division by zero.", node.Right.Span);
                var (z, d) = Parts(a);
                result = Build(a.Rows, a.Columns, z.Select(v => v / k).ToArray(), d.Select(x => x.Divide(dk)).ToArray());
                break;
            }
            case BinaryOperator.Divide when a is not null && b is not null && a.Rows == b.Rows && a.Columns == b.Columns:
            {
                var (za, da) = Parts(a);
                var (zb, db) = Parts(b);
                if (zb.Contains(Complex.Zero))
                    return Fail(DiagnosticCode.DivisionByZero, "Division by zero: an element of the divisor is 0.", node.Right.Span);
                result = Build(a.Rows, a.Columns, za.Zip(zb, (x, y) => x / y).ToArray(), da.Zip(db, (x, y) => x.Divide(y)).ToArray());
                break;
            }
            case BinaryOperator.Power when a is not null && right is ScalarValue { Quantity: var exponent }:
            {
                if (!exponent.Dimension.IsDimensionless || exponent.Magnitude != Math.Floor(exponent.Magnitude) || Math.Abs(exponent.Magnitude) > 64)
                    return Fail(DiagnosticCode.InvalidArgument, "A matrix can only be raised to a whole power from -64 to 64 (-1 is the inverse).", node.Right.Span);
                if (a.Rows != a.Columns)
                    return Fail(DiagnosticCode.InvalidArgument, $"A matrix power needs a square matrix, not {Size(a)}.", node.Span);
                var (z, d) = Parts(a);
                if (Shared(z, d) is not { } unit)
                    return Fail(DiagnosticCode.DimensionMismatch, "A matrix power needs every element in the same unit.", node.Span);
                var n = (int)exponent.Magnitude;
                var size = a.Rows;
                var basis = z;
                var basisUnit = unit;
                if (n < 0)
                {
                    if (ComplexInverse(z, size) is not { } inverse)
                        return Fail(DiagnosticCode.InvalidArgument, "The matrix is singular (its determinant is 0), so it has no inverse.", node.Span);
                    basis = inverse;
                    basisUnit = unit.Pow(new Rational(-1, 1));
                    n = -n;
                }
                var power = Enumerable.Range(0, size * size).Select(i => i / size == i % size ? Complex.One : Complex.Zero).ToArray();
                for (var k = 0; k < n; k++)
                    power = Product(power, basis, size);
                _steps += n * size * size * size;
                result = Build(size, size, power, Enumerable.Repeat(basisUnit.Pow(new Rational(n, 1)), size * size).ToArray());
                break;
            }
            default:
                return Fail(DiagnosticCode.InvalidArgument, node.Operator is BinaryOperator.Divide
                    ? "Cannot divide by a matrix (except element by element, by one of the same size)."
                    : "Comparisons need two single values, not matrices.", node.Span);
        }
        failed = false;
        return result;
    }

    private static Complex[] Product(Complex[] a, Complex[] b, int n)
    {
        var p = new Complex[n * n];
        for (var r = 0; r < n; r++)
            for (var c = 0; c < n; c++)
            {
                var sum = Complex.Zero;
                for (var k = 0; k < n; k++)
                    sum += a[r * n + k] * b[k * n + c];
                p[r * n + c] = sum;
            }
        return p;
    }

    // Gauss–Jordan with partial pivoting on the elements' size: the inverse, or null when singular.
    private static Complex[]? ComplexInverse(Complex[] m, int n) => ComplexEliminate(m, n, Enumerable.Range(0, n * n).Select(i => i / n == i % n ? Complex.One : Complex.Zero).ToArray(), n, out _);

    // Solves M·X = B for X (n × width), or null when M is singular; the determinant on the way.
    private static Complex[]? ComplexEliminate(Complex[] m, int n, Complex[] b, int width, out Complex determinant)
    {
        var a = (Complex[])m.Clone();
        var x = (Complex[])b.Clone();
        determinant = Complex.One;
        var scale = a.Max(v => v.Magnitude);
        for (var c = 0; c < n; c++)
        {
            var pivot = Enumerable.Range(c, n - c).MaxBy(r => a[r * n + c].Magnitude);
            if (a[pivot * n + c].Magnitude <= 1e-14 * scale)
            {
                determinant = Complex.Zero;
                return null;
            }
            if (pivot != c)
            {
                determinant = -determinant;
                for (var k = 0; k < n; k++)
                    (a[c * n + k], a[pivot * n + k]) = (a[pivot * n + k], a[c * n + k]);
                for (var k = 0; k < width; k++)
                    (x[c * width + k], x[pivot * width + k]) = (x[pivot * width + k], x[c * width + k]);
            }
            var p = a[c * n + c];
            determinant *= p;
            for (var k = 0; k < n; k++)
                a[c * n + k] /= p;
            for (var k = 0; k < width; k++)
                x[c * width + k] /= p;
            for (var r = 0; r < n; r++)
            {
                if (r == c || a[r * n + c] == Complex.Zero)
                    continue;
                var f = a[r * n + c];
                for (var k = 0; k < n; k++)
                    a[r * n + k] -= f * a[c * n + k];
                for (var k = 0; k < width; k++)
                    x[r * width + k] -= f * x[c * width + k];
            }
        }
        return x;
    }

    // det of a square matrix with complex elements sharing one unit.
    private Value ComplexDeterminant(FunctionCall call, MatrixValue m)
    {
        if (m.Rows != m.Columns)
            return Fail(DiagnosticCode.InvalidArgument, $"A determinant needs a square matrix, not {Size(m)}.", call.Arguments[0].Span);
        var (z, d) = Parts(m);
        if (Shared(z, d) is not { } unit)
            return Fail(DiagnosticCode.DimensionMismatch, "A determinant needs every element in the same unit.", call.Arguments[0].Span);
        ComplexEliminate(z, m.Rows, new Complex[m.Rows], 1, out var determinant);
        _steps += m.Rows * m.Rows * m.Rows;
        return ComplexOf(determinant, unit.Pow(new Rational(m.Rows, 1)));
    }

    // lsolve(M, v) with complex values: x in v's unit over M's.
    private Value ComplexSolve(FunctionCall call, MatrixValue m, MatrixValue v)
    {
        if (m.Rows != m.Columns || !v.IsVector || v.Elements.Count != m.Rows)
            return Fail(DiagnosticCode.InvalidArgument, $"'lsolve' takes a square matrix and a vector of as many elements, not {Size(m)} and {Size(v)}.", call.Span);
        var (zm, dm) = Parts(m);
        var (zv, dv) = Parts(v);
        if (Shared(zm, dm) is not { } mu || Shared(zv, dv) is not { } vu)
            return Fail(DiagnosticCode.DimensionMismatch, "'lsolve' needs every element of the matrix in one unit, and every element of the vector in one unit.", call.Span);
        if (ComplexEliminate(zm, m.Rows, zv, 1, out _) is not { } x)
            return Fail(DiagnosticCode.InvalidArgument, "The matrix is singular (its determinant is 0), so the equations have no single solution.", call.Arguments[0].Span);
        _steps += m.Rows * m.Rows * m.Rows;
        return Build(m.Rows, 1, x, Enumerable.Repeat(vu.Divide(mu), m.Rows).ToArray());
    }
}
