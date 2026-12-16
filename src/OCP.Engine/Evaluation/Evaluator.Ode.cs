using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

/// <summary>
/// Differential equations, as Mathcad's rkfixed and Rkadapt: y' = D(t, y) from y(t0) to t1,
/// the solution as a table of t and each value of y, with their units.
/// </summary>
public sealed partial class Evaluator
{
    /// <summary>rkfixed(y, t0, t1, n, D) and Rkadapt(…): D(t, y) gives the derivatives of the vector y.</summary>
    public static IReadOnlySet<string> OdeFunctions { get; } = new HashSet<string>(StringComparer.Ordinal) { "rkfixed", "Rkadapt" };

    // The solution at n equal steps, as a table: t, then each element of y.
    // rkfixed takes n classic Runge–Kutta steps; Rkadapt goes between them by adaptive Dormand–Prince steps.
    private Value VisitOde(FunctionCall call, IScope scope)
    {
        var name = call.Name;
        if (call.Arguments.Count != 5)
            return Fail(DiagnosticCode.WrongArgumentCount,
                $"'{name}' is called as {name}(y, t0, t1, n, D): the starting values, the interval, the number of steps and the name of D(t, y), the function giving the derivatives.", call.Span);
        if (call.Arguments[4] is not VariableReference { Name: var dName } || scope.Lookup(dName) is not FunctionBinding { Function: var d } || d.Parameters.Count != 2)
            return Fail(DiagnosticCode.InvalidArgument, $"The last argument of '{name}' is the name of a function D(t, y) defined above, giving the derivatives of y.", call.Arguments[4].Span);
        var errorsBefore = _diagnostics.Count;
        var values = call.Arguments.Take(4).Select(a => Visit(a, scope)).ToArray();
        if (_diagnostics.Count > errorsBefore || _abort is not null)
            return Failed;
        var start = values[0] switch
        {
            ScalarValue sv => new[] { sv.Quantity },
            MatrixValue { IsVector: true, HasTexts: false, HasComplex: false } mv => mv.Elements.ToArray(),
            _ => null,
        };
        if (start is null)
            return Fail(DiagnosticCode.InvalidArgument, $"The first argument of '{name}' is the starting value, or a vector of them.", call.Arguments[0].Span);
        if (values[1] is not ScalarValue { Quantity: var t0 } || values[2] is not ScalarValue { Quantity: var t1 } || t0.Dimension != t1.Dimension)
            return Fail(DiagnosticCode.InvalidArgument, $"The interval of '{name}' is two single values in one unit.", call.Span);
        if (values[3] is not ScalarValue { Quantity: { Dimension.IsDimensionless: true } nq } || nq.Magnitude != Math.Floor(nq.Magnitude) || nq.Magnitude < 1)
            return Fail(DiagnosticCode.InvalidArgument, $"The number of steps of '{name}' is a whole number, 1 or more.", call.Arguments[3].Span);
        var m = start.Length;
        var steps = (int)nq.Magnitude;
        if ((long)(steps + 1) * (m + 1) > MatrixValue.MaxElements)
            return Fail(DiagnosticCode.InvalidArgument, $"'{name}' would give {(long)(steps + 1) * (m + 1)} values; at most {MatrixValue.MaxElements} fit in a table. Take fewer steps.", call.Arguments[3].Span);

        var dimensions = start.Select(q => q.Dimension).ToArray();
        var rateDimensions = dimensions.Select(dim => dim.Divide(t0.Dimension)).ToArray();
        string? problem = null;
        double[]? Rate(double t, double[] y)
        {
            Value argument = m == 1 ? new ScalarValue(new Quantity(y[0], dimensions[0])) : new MatrixValue(m, 1, y.Select((v, i) => new Quantity(v, dimensions[i])));
            var result = CallUserFunction(d, call, [new ScalarValue(new Quantity(t, t0.Dimension)), argument]);
            if (_abort is not null || ReferenceEquals(result, Failed))
                return null;
            var rates = result switch
            {
                ScalarValue sv when m == 1 => new[] { sv.Quantity },
                MatrixValue mv when mv.Elements.Count == m => mv.Elements.ToArray(),
                _ => null,
            };
            if (rates is null)
            {
                problem = $"{dName}(t, y) must give {(m == 1 ? "a single value" : $"a vector of {m} values")}, one derivative for each value of y.";
                return null;
            }
            for (var i = 0; i < m; i++)
            {
                if (rates[i].Dimension != rateDimensions[i] && !(rates[i].Dimension.IsDimensionless && rates[i].Magnitude == 0))
                {
                    problem = $"{dName}(t, y)'s value {i + 1} is in {Describe(rates[i].Dimension)}, but the derivative of y's value {i + 1} is in {Describe(rateDimensions[i])}.";
                    return null;
                }
            }
            return rates.Select(q => q.Magnitude).ToArray();
        }
        static double[] Add(double[] y, double h, double[] k) => y.Select((v, i) => v + h * k[i]).ToArray();

        var h = (t1.Magnitude - t0.Magnitude) / steps;
        var table = new List<double[]>();
        table.Add([t0.Magnitude, .. start.Select(q => q.Magnitude)]);
        var yNow = start.Select(q => q.Magnitude).ToArray();
        var tNow = t0.Magnitude;
        for (var k = 0; k < steps; k++)
        {
            var tNext = t0.Magnitude + (k + 1) * h;
            double[]? yNext;
            if (name == "rkfixed")
            {
                var k1 = Rate(tNow, yNow);
                var k2 = k1 is null ? null : Rate(tNow + h / 2, Add(yNow, h / 2, k1));
                var k3 = k2 is null ? null : Rate(tNow + h / 2, Add(yNow, h / 2, k2));
                var k4 = k3 is null ? null : Rate(tNow + h, Add(yNow, h, k3));
                yNext = k4 is null ? null : yNow.Select((v, i) => v + h / 6 * (k1![i] + 2 * k2![i] + 2 * k3![i] + k4[i])).ToArray();
            }
            else
            {
                yNext = DormandPrince(Rate, tNow, tNext, yNow);
            }
            if (yNext is null || yNext.Any(v => !double.IsFinite(v)))
            {
                if (problem is not null)
                    return Fail(DiagnosticCode.InvalidArgument, problem, call.Arguments[4].Span);
                return _diagnostics.Count > errorsBefore ? Failed
                    : Fail(DiagnosticCode.FunctionEvaluationFailed, $"'{name}' could not go on past t = {tNow:G6} (in SI units): the solution grows without bound, or {dName} cannot be evaluated there.", call.Span);
            }
            (tNow, yNow) = (tNext, yNext);
            table.Add([tNow, .. yNow]);
            _steps += 4 * m;
        }
        var elements = table.SelectMany(row => row.Select((v, c) => new Quantity(v, c == 0 ? t0.Dimension : dimensions[c - 1])));
        return new MatrixValue(steps + 1, m + 1, elements);
    }

    // From t to tEnd by Dormand–Prince 5(4) steps, each kept within a relative error of 1e-9; null on failure.
    private static double[]? DormandPrince(Func<double, double[], double[]?> f, double t, double tEnd, double[] y)
    {
        double[] c = [0, 1.0 / 5, 3.0 / 10, 4.0 / 5, 8.0 / 9, 1, 1];
        double[][] a =
        [
            [],
            [1.0 / 5],
            [3.0 / 40, 9.0 / 40],
            [44.0 / 45, -56.0 / 15, 32.0 / 9],
            [19372.0 / 6561, -25360.0 / 2187, 64448.0 / 6561, -212.0 / 729],
            [9017.0 / 3168, -355.0 / 33, 46732.0 / 5247, 49.0 / 176, -5103.0 / 18656],
            [35.0 / 384, 0, 500.0 / 1113, 125.0 / 192, -2187.0 / 6784, 11.0 / 84],
        ];
        double[] b5 = [35.0 / 384, 0, 500.0 / 1113, 125.0 / 192, -2187.0 / 6784, 11.0 / 84, 0];
        double[] b4 = [5179.0 / 57600, 0, 7571.0 / 16695, 393.0 / 640, -92097.0 / 339200, 187.0 / 2100, 1.0 / 40];
        var span = tEnd - t;
        var h = span;
        var direction = Math.Sign(span);
        for (var guard = 0; guard < 100_000 && direction * (tEnd - t) > 1e-14 * Math.Abs(span); guard++)
        {
            if (direction * (t + h - tEnd) > 0)
                h = tEnd - t;
            var k = new double[7][];
            for (var s = 0; s < 7; s++)
            {
                var ys = (double[])y.Clone();
                for (var j = 0; j < s; j++)
                    for (var i = 0; i < y.Length; i++)
                        ys[i] += h * a[s][j] * k[j][i];
                if (f(t + c[s] * h, ys) is not { } rate)
                    return null;
                k[s] = rate;
            }
            var y5 = y.Select((v, i) => v + h * Enumerable.Range(0, 7).Sum(s => b5[s] * k[s][i])).ToArray();
            var y4 = y.Select((v, i) => v + h * Enumerable.Range(0, 7).Sum(s => b4[s] * k[s][i])).ToArray();
            var error = Enumerable.Range(0, y.Length).Max(i => Math.Abs(y5[i] - y4[i]) / (1e-12 + 1e-9 * Math.Max(Math.Abs(y[i]), Math.Abs(y5[i]))));
            if (!double.IsFinite(error))
                return null;
            if (error <= 1)
                (t, y) = (t + h, y5);
            h *= Math.Clamp(0.9 * Math.Pow(Math.Max(error, 1e-10), -0.2), 0.2, 5);
            if (Math.Abs(h) < 1e-14 * Math.Abs(span))
                return null;
        }
        return y;
    }
}
