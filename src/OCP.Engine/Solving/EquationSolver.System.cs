using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine.Solving;

public static partial class EquationSolver
{
    private const string SystemMethod = "Levenberg–Marquardt";

    // Several equations in as many unknowns, by damped Gauss–Newton steps (Levenberg–Marquardt)
    // on SI magnitudes with a finite-difference Jacobian. An equation between matrices counts
    // once per element. Each unknown takes the unit of its guess. If an attempt from the guesses
    // fails, it starts again from nudged guesses: an unknown can have no effect at its guess
    // (σ² at σ = 0). As for one unknown, a result that does not satisfy the equations is a failure.
    private static SolverReport SolveSystem(SolverData data, IScope scope)
    {
        var problem = new SystemProblem(data, scope);
        var attempts = 0;
        var iterations = 0;
        foreach (var start in problem.Starts())
        {
            attempts++;
            var (x, residual, used) = problem.Iterate(start);
            iterations += used;
            if (x is null)
                continue;
            var notes = new List<string> { "One solution, the one reached from the initial guesses; the system may have others, which other guesses can reach." };
            if (attempts > 1)
                notes.Add("The initial guesses did not lead to a solution, so nudged guesses were used.");
            return new SolverReport(SolveStatus.Converged, problem.Roots(x), null, SystemMethod, iterations, residual, null, null,
                $"Solved {data.Unknowns.Count} unknowns from {problem.EquationCount} equations.", notes);
        }
        return new SolverReport(SolveStatus.NoConvergence, [], null, SystemMethod, iterations, double.NaN, null, null,
            "The system did not converge from the initial guesses. Try other guesses.", []);
    }

    private sealed class SystemProblem
    {
        private readonly SolverData _data;
        private readonly IScope _scope;
        private readonly IReadOnlyList<string> _unknowns;
        private readonly List<(ExpressionNode Left, ExpressionNode Right)> _equations;
        private readonly Quantity[] _guesses;

        public SystemProblem(SolverData data, IScope scope)
        {
            _data = data;
            _scope = scope;
            _unknowns = data.Unknowns;
            _equations = data.Equations.Select(Sides).ToList();
            _guesses = data.Guesses.Select((text, i) => Guess(text, _unknowns[i])).ToArray();

            var sides = SidesAt(_guesses.Select(g => g.Magnitude).ToArray(), out var error);
            if (sides is null)
                throw new SolverError(SolverReport.Failure(error!.Value.Status, error.Value.Message));
            EquationCount = sides.Count;
            if (sides.Count != _unknowns.Count)
                throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput,
                    $"{_unknowns.Count} unknowns need {_unknowns.Count} equations, and these give {sides.Count}. (A matrix equation counts once per element.)"));
        }

        public int EquationCount { get; }

        public IReadOnlyList<Quantity> Roots(double[] x) => x.Select((value, i) => new Quantity(value, _guesses[i].Dimension)).ToList();

        // The guesses, then the guesses moved a little each way, then further.
        public IEnumerable<double[]> Starts()
        {
            var guess = _guesses.Select(g => g.Magnitude).ToArray();
            yield return guess;
            foreach (var factor in new[] { 0.1, -0.1, 1, -1 })
                yield return guess.Select(g => g + factor * (g == 0 ? 1 : Math.Abs(g))).ToArray();
        }

        private Quantity Guess(string text, string name)
        {
            var translation = LatexTranslator.Translate(text);
            var parsed = translation.Text is { } engcal ? Parser.ParseExpression(engcal) : null;
            if (parsed?.Node is not { } node)
                throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"The initial guess of {name} cannot be read."));
            return Evaluator.Evaluate(node, _scope).Value is { } value && double.IsFinite(value.Magnitude)
                ? value
                : throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"The initial guess of {name} must be a single value."));
        }

        // Both sides of every equation at x; null with the reason when it cannot be evaluated.
        private List<(double Left, double Right)>? SidesAt(double[] x, out (SolveStatus Status, string Message)? error)
        {
            error = null;
            var locals = new Dictionary<string, Binding>(StringComparer.Ordinal);
            for (var i = 0; i < x.Length; i++)
                locals[_unknowns[i]] = new VariableBinding(new Quantity(x[i], _guesses[i].Dimension));
            var scope = new LayeredScope(_scope, locals);
            var sides = new List<(double, double)>();
            foreach (var (leftNode, rightNode) in _equations)
            {
                var left = Evaluator.Evaluate(leftNode, scope);
                var right = Evaluator.Evaluate(rightNode, scope);
                if (left.Result is null || right.Result is null)
                {
                    error = (SolveStatus.InvalidInput, (left.Diagnostics.Count > 0 ? left : right).Diagnostics[0].Message);
                    return null;
                }
                IReadOnlyList<Quantity> ls = left.Matrix?.Elements ?? (left.Value is { } l ? [l] : []);
                IReadOnlyList<Quantity> rs = right.Matrix?.Elements ?? (right.Value is { } r ? [r] : []);
                if (ls.Count == 0 || ls.Count != rs.Count)
                {
                    error = (SolveStatus.InvalidInput, "The two sides of an equation must both be numbers, or matrices of the same size.");
                    return null;
                }
                for (var k = 0; k < ls.Count; k++)
                {
                    if (!Problem.Agree(ls[k], rs[k]))
                    {
                        error = (SolveStatus.InvalidUnits, $"The units of an equation do not agree: {UnitOf(ls[k].Dimension)} on the left, {UnitOf(rs[k].Dimension)} on the right.");
                        return null;
                    }
                    sides.Add((ls[k].Magnitude, rs[k].Magnitude));
                }
            }
            return sides;
        }

        // The residuals, each relative to the size its equation had at the start.
        private double[]? Residuals(double[] x, double[] scale, out double worst)
        {
            worst = double.NaN;
            var sides = SidesAt(x, out _);
            if (sides is null)
                return null;
            var residuals = new double[sides.Count];
            worst = 0;
            for (var k = 0; k < residuals.Length; k++)
            {
                var (left, right) = sides[k];
                residuals[k] = (left - right) / scale[k];
                if (!double.IsFinite(residuals[k]))
                    return null;
                var size = Math.Max(Math.Max(Math.Abs(left), Math.Abs(right)), scale[k]);
                worst = Math.Max(worst, Math.Abs(left - right) / size);
            }
            return residuals;
        }

        public (double[]? X, double Residual, int Iterations) Iterate(double[] start)
        {
            var at = SidesAt(start, out _);
            if (at is null)
                return (null, double.NaN, 0);
            var scale = at.Select(s => Math.Max(Math.Abs(s.Left), Math.Abs(s.Right))).Select(s => s > 0 ? s : 1).ToArray();
            var x = (double[])start.Clone();
            var r = Residuals(x, scale, out var worst);
            if (r is null)
                return (null, double.NaN, 0);

            var damping = 1e-6;
            var iteration = 0;
            while (worst > _data.Tolerance && iteration < _data.MaxIterations && damping < 1e14)
            {
                iteration++;
                var jacobian = Jacobian(x, r, scale, start);
                var improved = false;
                while (!improved && damping < 1e14)
                {
                    if (Step(jacobian, r, damping) is { } step)
                    {
                        var next = x.Select((value, i) => value + step[i]).ToArray();
                        if (Residuals(next, scale, out var nextWorst) is { } nextR && nextR.Sum(v => v * v) < r.Sum(v => v * v))
                        {
                            (x, r, worst) = (next, nextR, nextWorst);
                            damping = Math.Max(damping / 10, 1e-12);
                            improved = true;
                            continue;
                        }
                    }
                    damping *= 10;
                }
            }
            return worst <= Math.Max(_data.Tolerance, VerificationTolerance) ? (x, worst, iteration) : (null, worst, iteration);
        }

        private double[,] Jacobian(double[] x, double[] r, double[] scale, double[] start)
        {
            var n = x.Length;
            var jacobian = new double[n, n];
            for (var j = 0; j < n; j++)
            {
                var size = Math.Max(Math.Abs(x[j]), Math.Abs(start[j]));
                var h = (size > 0 ? size : 1) * 1e-6;
                var moved = (double[])x.Clone();
                moved[j] += h;
                var shifted = Residuals(moved, scale, out _);
                if (shifted is null)
                {
                    h = -h;
                    moved[j] = x[j] + h;
                    shifted = Residuals(moved, scale, out _);
                }
                for (var k = 0; shifted is not null && k < n; k++)
                    jacobian[k, j] = (shifted[k] - r[k]) / h;
            }
            return jacobian;
        }

        // The damped step: (JᵀJ + λ·diag(JᵀJ)) δ = −Jᵀ r, by Gaussian elimination with
        // partial pivoting, after scaling each unknown so that SI magnitudes of very different
        // size stay well conditioned. Null when singular.
        private static double[]? Step(double[,] jacobian, double[] r, double damping)
        {
            var n = r.Length;
            var norm = new double[n];
            for (var j = 0; j < n; j++)
            {
                for (var k = 0; k < n; k++)
                    norm[j] += jacobian[k, j] * jacobian[k, j];
                norm[j] = norm[j] > 0 ? Math.Sqrt(norm[j]) : 1;
            }

            var a = new double[n, n + 1];
            for (var i = 0; i < n; i++)
            {
                for (var j = 0; j < n; j++)
                {
                    for (var k = 0; k < n; k++)
                        a[i, j] += jacobian[k, i] / norm[i] * jacobian[k, j] / norm[j];
                }
                for (var k = 0; k < n; k++)
                    a[i, n] -= jacobian[k, i] / norm[i] * r[k];
                a[i, i] += damping * Math.Max(a[i, i], 1e-12);
            }

            for (var c = 0; c < n; c++)
            {
                var pivot = c;
                for (var i = c + 1; i < n; i++)
                {
                    if (Math.Abs(a[i, c]) > Math.Abs(a[pivot, c]))
                        pivot = i;
                }
                if (a[pivot, c] == 0)
                    return null;
                for (var j = c; j <= n; j++)
                    (a[c, j], a[pivot, j]) = (a[pivot, j], a[c, j]);
                for (var i = 0; i < n; i++)
                {
                    if (i == c)
                        continue;
                    var factor = a[i, c] / a[c, c];
                    for (var j = c; j <= n; j++)
                        a[i, j] -= factor * a[c, j];
                }
            }
            var step = new double[n];
            for (var i = 0; i < n; i++)
                step[i] = a[i, n] / a[i, i] / norm[i];
            return step;
        }
    }
}
