using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

/// <summary>
/// Solving inside formulas, as Mathcad's functions: roots of an expression in a variable,
/// its minimum or maximum, linear systems, eigenvalues, roots of polynomials, fits and
/// interpolation. Units go through: lsolve's answer is in b's unit over A's, a fit's
/// coefficients in y's unit over x's powers.
/// </summary>
public sealed partial class Evaluator
{
    /// <summary>Functions of values: lsolve(A, b), eigenvals(A), eigenvecs(A), polyroots(v), polyfit(vx, vy, n), line, slope, intercept, linterp, lspline, interp.</summary>
    public static IReadOnlySet<string> SolvingFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
        { "lsolve", "eigenvals", "eigenvecs", "polyroots", "polyfit", "line", "slope", "intercept", "linterp", "lspline", "interp" };

    /// <summary>Functions of an expression and its variable, evaluated many times: root, minimize, maximize.</summary>
    public static IReadOnlySet<string> ExpressionFunctions { get; } = new HashSet<string>(StringComparer.Ordinal) { "root", "minimize", "maximize" };

    // --- root, minimize, maximize ---------------------------------------------------------

    // root(f(x), x) from x's value above; root(f(x), x, a, b) within [a, b], where f changes sign.
    // minimize(f(x), x) / maximize(f(x), x) near x's value above, or within [a, b].
    private Value VisitExpressionFunction(FunctionCall call, IScope scope)
    {
        var name = call.Name;
        if (call.Arguments.Count is not (2 or 4))
            return Fail(DiagnosticCode.WrongArgumentCount,
                $"'{name}' takes an expression and its variable, and optionally an interval: {name}(f(x), x) or {name}(f(x), x, a, b).", call.Span);
        if (call.Arguments[1] is not VariableReference { Name: var variable })
            return Fail(DiagnosticCode.InvalidArgument, $"The second argument of '{name}' is the variable, a name such as x.", call.Arguments[1].Span);

        Quantity? a = null, b = null, guess = null;
        if (call.Arguments.Count == 4)
        {
            var errorsBefore = _diagnostics.Count;
            var (lower, upper) = (Visit(call.Arguments[2], scope), Visit(call.Arguments[3], scope));
            if (_diagnostics.Count > errorsBefore || _abort is not null)
                return Failed;
            if (lower is not ScalarValue { Quantity: var lo } || upper is not ScalarValue { Quantity: var hi })
                return Fail(DiagnosticCode.InvalidArgument, $"The interval of '{name}' is two single values.", call.Span);
            if (lo.Dimension != hi.Dimension)
                return Fail(DiagnosticCode.DimensionMismatch, $"The ends of the interval of '{name}' must have compatible units.", call.Span);
            if (!(lo.Magnitude < hi.Magnitude) && !(lo.Magnitude > hi.Magnitude))
                return Fail(DiagnosticCode.InvalidArgument, $"The interval of '{name}' is empty: its ends are equal.", call.Span);
            (a, b) = lo.Magnitude < hi.Magnitude ? (lo, hi) : (hi, lo);
        }
        else
        {
            if (scope.Lookup(variable) is not VariableBinding { Value: ScalarValue { Quantity: var start } })
                return Fail(DiagnosticCode.UndefinedVariable,
                    $"'{name}({variable} …)' starts from {variable}'s value above: define {variable} as the guess, or give an interval: {name}(f({variable}), {variable}, a, b).", call.Arguments[1].Span);
            guess = start;
        }
        var dimension = (a ?? guess!.Value).Dimension;

        // f at a value of the variable; NaN where it cannot be evaluated (its errors are not reported).
        Dimension? valueDimension = null;
        string? problem = null;
        double F(double x)
        {
            if (problem is not null || _abort is not null)
                return double.NaN;
            var locals = new Dictionary<string, Binding>(StringComparer.Ordinal) { [variable] = new VariableBinding(new Quantity(x, dimension)) };
            var before = _diagnostics.Count;
            var value = Visit(call.Arguments[0], new LayeredScope(scope, locals));
            if (_diagnostics.Count > before)
            {
                _diagnostics.RemoveRange(before, _diagnostics.Count - before);
                return double.NaN;
            }
            if (value is not ScalarValue { Quantity: var q })
            {
                problem = $"The expression of '{name}' must give a single value, not a matrix.";
                return double.NaN;
            }
            valueDimension ??= q.Dimension;
            if (q.Dimension != valueDimension)
            {
                problem = $"The expression of '{name}' changes unit with {variable}.";
                return double.NaN;
            }
            return q.Magnitude;
        }

        double? result = name == "root" ? Root(F, a?.Magnitude, b?.Magnitude, guess?.Magnitude) : Extreme(F, name == "maximize", a?.Magnitude, b?.Magnitude, guess?.Magnitude);
        if (_abort is not null)
            return Failed;
        if (problem is not null)
            return Fail(DiagnosticCode.InvalidArgument, problem, call.Arguments[0].Span);
        if (result is not { } x)
        {
            var reason = name != "root" ? "it could not be evaluated near the guess"
                : a is not null ? $"the expression has the same sign at both ends of the interval (or cannot be evaluated there), so the interval may hold no root"
                : "it did not converge from the guess; give an interval where the expression changes sign";
            return Fail(DiagnosticCode.FunctionEvaluationFailed, $"'{name}' found no answer: {reason}.", call.Span);
        }
        return new Quantity(x, dimension);
    }

    // A root by Brent's method within [a, b], or by the secant method from a guess.
    private static double? Root(Func<double, double> f, double? a, double? b, double? guess)
    {
        if (a is { } lo && b is { } hi)
        {
            var (fa, fb) = (f(lo), f(hi));
            if (!double.IsFinite(fa) || !double.IsFinite(fb) || Math.Sign(fa) == Math.Sign(fb) && fa != 0 && fb != 0)
                return null;
            if (fa == 0) return lo;
            if (fb == 0) return hi;
            // Brent: bisection guarded by secant and inverse quadratic steps.
            double c = lo, fc = fa, d = hi - lo, e = d;
            for (var i = 0; i < 200; i++)
            {
                if (Math.Sign(fb) == Math.Sign(fc)) { c = lo; fc = fa; d = e = hi - lo; }
                if (Math.Abs(fc) < Math.Abs(fb)) { lo = hi; hi = c; c = lo; fa = fb; fb = fc; fc = fa; }
                var tolerance = 2e-15 * Math.Abs(hi) + 1e-300;
                var m = (c - hi) / 2;
                if (Math.Abs(m) <= tolerance || fb == 0)
                    return hi;
                if (Math.Abs(e) >= tolerance && Math.Abs(fa) > Math.Abs(fb))
                {
                    double p, q, r, s = fb / fa;
                    if (lo == c) { p = 2 * m * s; q = 1 - s; }
                    else { q = fa / fc; r = fb / fc; p = s * (2 * m * q * (q - r) - (hi - lo) * (r - 1)); q = (q - 1) * (r - 1) * (s - 1); }
                    if (p > 0) q = -q; else p = -p;
                    if (2 * p < Math.Min(3 * m * q - Math.Abs(tolerance * q), Math.Abs(e * q))) { e = d; d = p / q; }
                    else { d = m; e = m; }
                }
                else { d = m; e = m; }
                lo = hi; fa = fb;
                hi += Math.Abs(d) > tolerance ? d : (m > 0 ? tolerance : -tolerance);
                fb = f(hi);
                if (!double.IsFinite(fb))
                    return null;
            }
            return null;
        }
        var x0 = guess!.Value;
        var x1 = x0 == 0 ? 1e-4 : x0 * (1 + 1e-4);
        var (f0, f1) = (f(x0), f(x1));
        var scale = Math.Max(Math.Abs(f0), Math.Abs(f1));
        for (var i = 0; i < 200; i++)
        {
            if (!double.IsFinite(f0) || !double.IsFinite(f1))
                return null;
            if (Math.Abs(f1) <= 1e-13 * scale || f1 == 0)
                return x1;
            if (f1 == f0)
                return null;
            var x2 = x1 - f1 * (x1 - x0) / (f1 - f0);
            (x0, f0, x1) = (x1, f1, x2);
            f1 = f(x1);
            if (Math.Abs(x1 - x0) <= 1e-14 * Math.Max(Math.Abs(x1), 1e-300) && double.IsFinite(f1))
                return Math.Abs(f1) <= 1e-8 * Math.Max(scale, 1e-300) ? x1 : null;
        }
        return null;
    }

    // The smallest (or largest) value: within [a, b] from the best of a grid, refined by golden sections;
    // from a guess by Nelder–Mead.
    private static double? Extreme(Func<double, double> f, bool largest, double? a, double? b, double? guess)
    {
        double G(double x) => f(x) is var v && double.IsFinite(v) ? (largest ? -v : v) : double.PositiveInfinity;
        if (a is { } lo && b is { } hi)
        {
            const int grid = 60;
            var best = Enumerable.Range(0, grid + 1).Select(k => lo + (hi - lo) * k / grid).MinBy(G);
            if (double.IsPositiveInfinity(G(best)))
                return null;
            var step = (hi - lo) / grid;
            double left = Math.Max(lo, best - step), right = Math.Min(hi, best + step);
            var ratio = (Math.Sqrt(5) - 1) / 2;
            double c = right - ratio * (right - left), d = left + ratio * (right - left);
            for (var i = 0; i < 200 && right - left > 1e-13 * Math.Max(Math.Abs(left), 1e-300); i++)
            {
                if (G(c) < G(d)) { right = d; d = c; c = right - ratio * (right - left); }
                else { left = c; c = d; d = left + ratio * (right - left); }
            }
            var middle = (left + right) / 2;
            return G(middle) <= G(best) ? middle : best;
        }
        var start = guess!.Value;
        if (double.IsPositiveInfinity(G(start)))
            return null;
        var found = OCP.Engine.Solving.EquationSolver.NelderMead(v => G(v[0]), [start], start == 0 ? 1 : Math.Abs(start) * 0.1, 2000)[0];
        return double.IsPositiveInfinity(G(found)) ? null : found;
    }

    // --- Functions of values -----------------------------------------------------------------

    private Value CallSolvingFunction(FunctionCall call, Value[] arguments)
    {
        MatrixValue? Matrix(int i, string what)
        {
            if (i < arguments.Length && arguments[i] is MatrixValue m)
                return m;
            Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes {what}.", i < call.Arguments.Count ? call.Arguments[i].Span : call.Span);
            return null;
        }
        bool Count(int min, int max, string signature)
        {
            if (arguments.Length >= min && arguments.Length <= max)
                return true;
            Fail(DiagnosticCode.WrongArgumentCount, $"'{call.Name}' is called as {signature}.", call.Span);
            return false;
        }
        bool SameUnit(MatrixValue m, int i, string what, out Dimension dimension)
        {
            dimension = m.Elements[0].Dimension;
            var first = dimension;
            if (m.Elements.All(e => e.Dimension == first))
                return true;
            Fail(DiagnosticCode.DimensionMismatch, $"{what} needs every element in the same unit.", call.Arguments[i].Span);
            return false;
        }
        Value Column(IEnumerable<Quantity> values)
        {
            var list = values.ToList();
            return new MatrixValue(list.Count, 1, list);
        }

        switch (call.Name)
        {
            case "lsolve":
            {
                if (!Count(2, 2, "lsolve(A, b)") || Matrix(0, "a square matrix A, then a vector b") is not { } m || Matrix(1, "a square matrix A, then a vector b") is not { } v)
                    return Failed;
                if (m.HasComplex || v.HasComplex)
                    return ComplexSolve(call, m, v);
                if (m.Rows != m.Columns || !v.IsVector || v.Elements.Count != m.Rows)
                    return Fail(DiagnosticCode.InvalidArgument, $"lsolve(A, b) needs a square A and a b with as many elements as A has rows; these are {Size(m)} and {Size(v)}.", call.Span);
                if (!SameUnit(m, 0, "lsolve's A", out var da) || !SameUnit(v, 1, "lsolve's b", out var db))
                    return Failed;
                var n = m.Rows;
                _steps += n * n * n;
                var a = new double[n, n];
                for (var r = 0; r < n; r++)
                    for (var c = 0; c < n; c++)
                        a[r, c] = m[r, c].Magnitude;
                var x = Gauss(a, v.Elements.Select(e => e.Magnitude).ToArray());
                if (x is null)
                    return Fail(DiagnosticCode.InvalidArgument, "lsolve: the matrix is singular, so the system has no single solution.", call.Arguments[0].Span);
                var unit = db.Divide(da);
                return Column(x.Select(value => new Quantity(value, unit)));
            }
            case "eigenvals" or "eigenvecs":
            {
                if (!Count(1, 1, $"{call.Name}(A)") || Matrix(0, "a square symmetric matrix") is not { } m)
                    return Failed;
                if (m.Rows != m.Columns || !SameUnit(m, 0, $"{call.Name}'s matrix", out var d))
                    return m.Rows != m.Columns ? Fail(DiagnosticCode.InvalidArgument, $"{call.Name} needs a square matrix, not {Size(m)}.", call.Arguments[0].Span) : Failed;
                var n = m.Rows;
                var scale = m.Elements.Max(e => Math.Abs(e.Magnitude));
                for (var r = 0; r < n; r++)
                    for (var c = r + 1; c < n; c++)
                        if (Math.Abs(m[r, c].Magnitude - m[c, r].Magnitude) > 1e-10 * Math.Max(scale, 1e-300))
                            return Fail(DiagnosticCode.InvalidArgument, $"{call.Name} takes a symmetric matrix (as stiffness, mass and stress matrices are), whose eigenvalues are real.", call.Arguments[0].Span);
                _steps += 10 * n * n * n;
                var (values, vectors) = Jacobi(m, n);
                var order = Enumerable.Range(0, n).OrderBy(k => values[k]).ToArray();
                if (call.Name == "eigenvals")
                    return Column(order.Select(k => new Quantity(values[k], d)));
                // Each eigenvector a column of unit length, its largest element positive, in the order of the eigenvalues.
                var elements = new Quantity[n * n];
                for (var col = 0; col < n; col++)
                {
                    var k = order[col];
                    var sign = Enumerable.Range(0, n).Select(r => vectors[r, k]).MaxBy(Math.Abs) < 0 ? -1 : 1;
                    for (var r = 0; r < n; r++)
                        elements[r * n + col] = Quantity.Dimensionless(sign * vectors[r, k]);
                }
                return new MatrixValue(n, n, elements);
            }
            case "polyroots":
            {
                if (!Count(1, 1, "polyroots(v), v the coefficients from the constant up") || Matrix(0, "a vector of coefficients, the constant first") is not { } v)
                    return Failed;
                if (!v.IsVector || v.Elements.Count < 2)
                    return Fail(DiagnosticCode.InvalidArgument, "polyroots takes a vector of at least two coefficients, the constant first.", call.Arguments[0].Span);
                var coefficients = v.Elements.ToList();
                while (coefficients.Count > 1 && coefficients[^1].Magnitude == 0)
                    coefficients.RemoveAt(coefficients.Count - 1);
                if (coefficients.Count < 2)
                    return Fail(DiagnosticCode.InvalidArgument, "polyroots: the polynomial is a constant, with no roots.", call.Arguments[0].Span);
                // The unknown's unit: a₀/a₁, and every aₖ·xᵏ in a₀'s unit.
                var unknown = coefficients[1].Magnitude != 0 || coefficients.Count == 2
                    ? coefficients[0].Dimension.Divide(coefficients[1].Dimension)
                    : default;
                for (var k = 1; k < coefficients.Count; k++)
                    if (coefficients[k].Dimension.Multiply(unknown.Pow(new Rational(k, 1))) != coefficients[0].Dimension && coefficients[k].Magnitude != 0)
                        return Fail(DiagnosticCode.DimensionMismatch, "polyroots: the coefficients' units do not make every term aₖ·xᵏ the same unit.", call.Arguments[0].Span);
                var roots = PolynomialRoots(coefficients.Select(c => c.Magnitude).ToArray());
                var real = roots.Where(z => Math.Abs(z.Imaginary) <= 1e-9 * Math.Max(1, z.Magnitude)).Select(z => z.Real).OrderBy(x => x).ToList();
                if (real.Count == 0)
                    return Fail(DiagnosticCode.FunctionEvaluationFailed, "polyroots: the polynomial has no real roots.", call.Span);
                return Column(real.Select(x => new Quantity(x, unknown)));
            }
            case "polyfit" or "line" or "slope" or "intercept":
            {
                var degree = 1;
                if (call.Name == "polyfit")
                {
                    if (!Count(3, 3, "polyfit(vx, vy, n)"))
                        return Failed;
                    if (arguments[2] is not ScalarValue { Quantity: { Dimension.IsDimensionless: true } nq } || nq.Magnitude != Math.Floor(nq.Magnitude) || nq.Magnitude is < 0 or > 10)
                        return Fail(DiagnosticCode.InvalidArgument, "polyfit's degree n is a whole number from 0 to 10.", call.Arguments[2].Span);
                    degree = (int)nq.Magnitude;
                }
                else if (!Count(2, 2, $"{call.Name}(vx, vy)"))
                    return Failed;
                if (Matrix(0, "the x values and the y values, two vectors") is not { } vx || Matrix(1, "the x values and the y values, two vectors") is not { } vy)
                    return Failed;
                if (!vx.IsVector || !vy.IsVector || vx.Elements.Count != vy.Elements.Count)
                    return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes two vectors of the same length.", call.Span);
                if (!SameUnit(vx, 0, "The x values", out var dx) || !SameUnit(vy, 1, "The y values", out var dy))
                    return Failed;
                if (vx.Elements.Count < degree + 1)
                    return Fail(DiagnosticCode.InvalidArgument, $"A fit of degree {degree} needs at least {degree + 1} points.", call.Span);
                var fit = PolynomialFit(vx.Elements.Select(e => e.Magnitude).ToArray(), vy.Elements.Select(e => e.Magnitude).ToArray(), degree);
                if (fit is null)
                    return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}': the x values do not spread enough to fit.", call.Span);
                Quantity Coefficient(int k) => new(fit[k], dy.Divide(dx.Pow(new Rational(k, 1))));
                return call.Name switch
                {
                    "slope" => Coefficient(1),
                    "intercept" => Coefficient(0),
                    _ => Column(Enumerable.Range(0, degree + 1).Select(Coefficient)),
                };
            }
            case "linterp" or "lspline" or "interp":
            {
                var spline = call.Name != "linterp";
                var offset = call.Name == "interp" ? 1 : 0;
                if (!Count(call.Name == "lspline" ? 2 : 3 + offset, call.Name == "lspline" ? 2 : 3 + offset,
                        call.Name switch { "linterp" => "linterp(vx, vy, x)", "lspline" => "lspline(vx, vy)", _ => "interp(vs, vx, vy, x), vs from lspline(vx, vy)" }))
                    return Failed;
                if (Matrix(offset, "the x values and the y values, two vectors") is not { } vx || Matrix(offset + 1, "the x values and the y values, two vectors") is not { } vy)
                    return Failed;
                if (!vx.IsVector || !vy.IsVector || vx.Elements.Count != vy.Elements.Count || vx.Elements.Count < 2)
                    return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes two vectors of the same length, at least 2.", call.Span);
                if (!SameUnit(vx, offset, "The x values", out var dx) || !SameUnit(vy, offset + 1, "The y values", out var dy))
                    return Failed;
                var xs = vx.Elements.Select(e => e.Magnitude).ToArray();
                if (xs.Zip(xs.Skip(1)).Any(p => p.Second <= p.First))
                    return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' needs the x values in increasing order.", call.Arguments[offset].Span);
                var ys = vy.Elements.Select(e => e.Magnitude).ToArray();
                var curvatureUnit = dy.Divide(dx.Pow(new Rational(2, 1)));
                if (call.Name == "lspline")
                    return Column(NaturalSpline(xs, ys).Select(v => new Quantity(v, curvatureUnit)));
                var at = arguments[offset + 2];
                double[]? s = null;
                if (call.Name == "interp")
                {
                    if (arguments[0] is not MatrixValue vs || vs.Elements.Count != xs.Length)
                        return Fail(DiagnosticCode.InvalidArgument, "interp's first argument is lspline(vx, vy), of the same length as vx.", call.Arguments[0].Span);
                    s = vs.Elements.Select(e => e.Magnitude).ToArray();
                }
                Quantity? One(Quantity x, ExpressionNode where)
                {
                    if (x.Dimension != dx)
                    {
                        Fail(DiagnosticCode.DimensionMismatch, $"'{call.Name}' looks up x in {Describe(dx)}, not {Describe(x.Dimension)}.", where.Span);
                        return null;
                    }
                    return new Quantity(s is null ? Linear(xs, ys, x.Magnitude) : Spline(xs, ys, s, x.Magnitude), dy);
                }
                var place = call.Arguments[offset + 2];
                switch (at)
                {
                    case ScalarValue { Quantity: var x }:
                        return One(x, place) is { } single ? single : Failed;
                    case MatrixValue points:
                        var values = new List<Quantity>();
                        foreach (var point in points.Elements)
                        {
                            if (One(point, place) is not { } found)
                                return Failed;
                            values.Add(found);
                        }
                        return new MatrixValue(points.Rows, points.Columns, values);
                    default:
                        return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' looks up a value or a vector of values.", place.Span);
                }
            }
        }
        return Fail(DiagnosticCode.UndefinedFunction, $"The function '{call.Name}' is not defined.", call.NameSpan);
    }

    // Gaussian elimination with partial pivoting; null when singular.
    private static double[]? Gauss(double[,] a, double[] b)
    {
        var n = b.Length;
        var scale = 0.0;
        foreach (var v in a) scale = Math.Max(scale, Math.Abs(v));
        for (var c = 0; c < n; c++)
        {
            var pivot = Enumerable.Range(c, n - c).MaxBy(r => Math.Abs(a[r, c]));
            if (Math.Abs(a[pivot, c]) <= 1e-14 * scale)
                return null;
            if (pivot != c)
            {
                for (var k = 0; k < n; k++) (a[c, k], a[pivot, k]) = (a[pivot, k], a[c, k]);
                (b[c], b[pivot]) = (b[pivot], b[c]);
            }
            for (var r = c + 1; r < n; r++)
            {
                var factor = a[r, c] / a[c, c];
                if (factor == 0) continue;
                for (var k = c; k < n; k++) a[r, k] -= factor * a[c, k];
                b[r] -= factor * b[c];
            }
        }
        var x = new double[n];
        for (var r = n - 1; r >= 0; r--)
        {
            var sum = b[r];
            for (var k = r + 1; k < n; k++) sum -= a[r, k] * x[k];
            x[r] = sum / a[r, r];
        }
        return x;
    }

    // The eigenvalues and eigenvectors (columns) of a symmetric matrix by Jacobi rotations.
    private static (double[] Values, double[,] Vectors) Jacobi(MatrixValue m, int n)
    {
        var a = new double[n, n];
        var v = new double[n, n];
        for (var r = 0; r < n; r++)
        {
            v[r, r] = 1;
            for (var c = 0; c < n; c++)
                a[r, c] = m[r, c].Magnitude;
        }
        for (var sweep = 0; sweep < 100; sweep++)
        {
            var off = 0.0;
            for (var p = 0; p < n; p++)
                for (var q = p + 1; q < n; q++)
                    off += a[p, q] * a[p, q];
            if (off < 1e-30 * Math.Max(1, Enumerable.Range(0, n).Sum(k => a[k, k] * a[k, k])))
                break;
            for (var p = 0; p < n; p++)
                for (var q = p + 1; q < n; q++)
                {
                    if (a[p, q] == 0) continue;
                    var theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    var t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    var c = 1 / Math.Sqrt(t * t + 1);
                    var s = t * c;
                    for (var k = 0; k < n; k++)
                    {
                        var (akp, akq) = (a[k, p], a[k, q]);
                        a[k, p] = c * akp - s * akq;
                        a[k, q] = s * akp + c * akq;
                    }
                    for (var k = 0; k < n; k++)
                    {
                        var (apk, aqk) = (a[p, k], a[q, k]);
                        a[p, k] = c * apk - s * aqk;
                        a[q, k] = s * apk + c * aqk;
                    }
                    for (var k = 0; k < n; k++)
                    {
                        var (vkp, vkq) = (v[k, p], v[k, q]);
                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;
                    }
                }
        }
        return (Enumerable.Range(0, n).Select(k => a[k, k]).ToArray(), v);
    }

    // Every root of a₀ + a₁x + … + aₙxⁿ, by the Durand–Kerner iteration, then each polished by Newton's method.
    private static System.Numerics.Complex[] PolynomialRoots(double[] a)
    {
        var n = a.Length - 1;
        var lead = a[n];
        var monic = a.Select(c => c / lead).ToArray();
        System.Numerics.Complex P(System.Numerics.Complex z)
        {
            var sum = System.Numerics.Complex.Zero;
            for (var k = n; k >= 0; k--) sum = sum * z + monic[k];
            return sum;
        }
        var radius = 1 + monic.Take(n).Max(Math.Abs);
        var roots = Enumerable.Range(0, n).Select(k => System.Numerics.Complex.FromPolarCoordinates(radius * 0.9, 2 * Math.PI * k / n + 0.4)).ToArray();
        for (var iteration = 0; iteration < 1000; iteration++)
        {
            var change = 0.0;
            for (var i = 0; i < n; i++)
            {
                var denominator = System.Numerics.Complex.One;
                for (var j = 0; j < n; j++)
                    if (j != i) denominator *= roots[i] - roots[j];
                if (denominator == System.Numerics.Complex.Zero) denominator = 1e-12;
                var step = P(roots[i]) / denominator;
                roots[i] -= step;
                change = Math.Max(change, step.Magnitude / Math.Max(1, roots[i].Magnitude));
            }
            if (change < 1e-15)
                break;
        }
        return roots;
    }

    // Least-squares polynomial coefficients from the constant up, by the normal equations on scaled x; null when singular.
    private static double[]? PolynomialFit(double[] x, double[] y, int degree)
    {
        var scale = x.Max(Math.Abs) is var s && s > 0 ? s : 1;
        var n = degree + 1;
        var a = new double[n, n];
        var b = new double[n];
        for (var i = 0; i < x.Length; i++)
        {
            var t = x[i] / scale;
            for (var r = 0; r < n; r++)
            {
                b[r] += Math.Pow(t, r) * y[i];
                for (var c = 0; c < n; c++)
                    a[r, c] += Math.Pow(t, r + c);
            }
        }
        var u = Gauss(a, b);
        return u?.Select((value, k) => value / Math.Pow(scale, k)).ToArray();
    }

    // Linear interpolation, extended along the end segments outside the data, as Mathcad does.
    private static double Linear(double[] xs, double[] ys, double x)
    {
        var k = Math.Clamp(Array.BinarySearch(xs, x) is var i && i >= 0 ? Math.Min(i, xs.Length - 2) : ~i - 1, 0, xs.Length - 2);
        return ys[k] + (ys[k + 1] - ys[k]) * (x - xs[k]) / (xs[k + 1] - xs[k]);
    }

    // The second derivatives of the natural cubic spline through the points (zero at the ends).
    private static double[] NaturalSpline(double[] x, double[] y)
    {
        var n = x.Length;
        var s = new double[n];
        if (n < 3)
            return s;
        var u = new double[n];
        for (var i = 1; i < n - 1; i++)
        {
            var sig = (x[i] - x[i - 1]) / (x[i + 1] - x[i - 1]);
            var p = sig * s[i - 1] + 2;
            s[i] = (sig - 1) / p;
            u[i] = (y[i + 1] - y[i]) / (x[i + 1] - x[i]) - (y[i] - y[i - 1]) / (x[i] - x[i - 1]);
            u[i] = (6 * u[i] / (x[i + 1] - x[i - 1]) - sig * u[i - 1]) / p;
        }
        s[n - 1] = 0;
        for (var k = n - 2; k >= 0; k--)
            s[k] = s[k] * s[k + 1] + u[k];
        s[0] = 0;
        return s;
    }

    // The spline's value at x, extended along the end pieces outside the data.
    private static double Spline(double[] x, double[] y, double[] s, double at)
    {
        var k = Math.Clamp(Array.BinarySearch(x, at) is var i && i >= 0 ? Math.Min(i, x.Length - 2) : ~i - 1, 0, x.Length - 2);
        var h = x[k + 1] - x[k];
        var a = (x[k + 1] - at) / h;
        var b = (at - x[k]) / h;
        return a * y[k] + b * y[k + 1] + ((a * a * a - a) * s[k] + (b * b * b - b) * s[k + 1]) * h * h / 6;
    }
}
