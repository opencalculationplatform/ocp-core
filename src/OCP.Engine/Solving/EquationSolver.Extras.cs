using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine.Solving;

/// <summary>A solver solved again for a range of one of its inputs: the input's values, and each answer at each (null where it failed).</summary>
/// <param name="Columns">What each answer is: the unknowns, then an optimization's objective.</param>
public sealed record SolverSweep(string Name, IReadOnlyList<Quantity> Values, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<Quantity>?> Results);

/// <summary>How much each answer changes, in %, when the input is 1 % larger; null where it could not be found.</summary>
public sealed record SolverSensitivity(string Input, IReadOnlyList<double?> Changes);

public static partial class EquationSolver
{
    /// <summary>Most inputs whose sensitivity is found, the first ones the solver uses.</summary>
    public const int MaxSensitivityInputs = 12;

    public static SolverReport Solve(SolverData data, IScope scope)
    {
        var plain = data with { SweepName = string.Empty, Sensitivity = false };
        var report = SolveCore(plain, scope);
        if (data.Validate() is not null)
            return report;
        if (report.Solved && data.Mode != SolverMode.Optimize)
            report = report with { EquationChecks = CheckEquations(data, scope, report) };
        if (report.Solved && data.Sensitivity)
            report = report with { Sensitivities = Sensitivities(plain, scope, report) };
        if (data.HasSweep)
            report = report with { Sweep = Sweep(plain, data, scope, out var sweepProblem), SweepProblem = sweepProblem };
        return report;
    }

    // The answers a report gives, in order: each unknown (the first root for several), then the objective.
    private static IReadOnlyList<Quantity>? Answers(SolverData data, SolverReport report)
    {
        if (!report.Solved)
            return null;
        var values = data.IsMultiple ? report.Roots.ToList() : [report.Roots[0]];
        if (report.Objective is { } objective)
            values.Add(objective);
        return values;
    }

    private static IReadOnlyList<string> Columns(SolverData data) =>
        [.. data.IsMultiple ? data.Unknowns : [data.StoredName], .. data.Mode == SolverMode.Optimize ? [data.ResultName ?? "objective"] : Array.Empty<string>()];

    // Each equation's two sides at the solution (the first root): the reader sees it holds.
    private static IReadOnlyList<ConstraintCheck> CheckEquations(SolverData data, IScope scope, SolverReport report)
    {
        var locals = new Dictionary<string, Binding>(StringComparer.Ordinal);
        if (data.IsMultiple)
            for (var i = 0; i < data.Unknowns.Count; i++)
                locals[data.Unknowns[i]] = new VariableBinding(report.Roots[i]);
        else
            locals[data.Variable.Trim()] = new VariableBinding(report.Roots[0]);
        var at = new LayeredScope(scope, locals);
        var checks = new List<ConstraintCheck>();
        foreach (var equation in data.Equations.Where(e => e.Trim().Length > 0))
        {
            try
            {
                var (left, right) = Sides(equation);
                if (Evaluator.Evaluate(left, at).Value is not { } l || Evaluator.Evaluate(right, at).Value is not { } r)
                    continue;   // a matrix equation is checked by the solver itself
                var scale = Math.Max(Math.Max(Math.Abs(l.Magnitude), Math.Abs(r.Magnitude)), 1e-300);
                var residual = Math.Abs(l.Magnitude - r.Magnitude);
                var holds = data.Mode == SolverMode.LeastSquares || residual / scale <= 1e-6
                    || residual <= Nudged(left, right, locals, scope, residual);
                checks.Add(new ConstraintCheck(equation, "=", l, r.Dimension == l.Dimension || r.Magnitude != 0 ? r : new Quantity(0, l.Dimension), holds, false));
            }
            catch (SolverError)
            {
            }
        }
        return checks;
    }

    // How much the equation's two sides move apart when each unknown is nudged by a millionth of
    // itself: a leftover smaller than that is the answer's own rounding, so the equation holds
    // (x³ − 2x − 5 = 0 leaves 1.4×10⁻¹⁴ at x = 2.0946, against 0 on the right: no relative test
    // can see that it holds).
    private static double Nudged(ExpressionNode left, ExpressionNode right, Dictionary<string, Binding> locals, IScope scope, double residual)
    {
        var change = 0.0;
        foreach (var (name, binding) in locals)
        {
            if (binding is not VariableBinding { Value: ScalarValue { Quantity: var q } })
                continue;
            var step = q.Magnitude == 0 ? 1e-9 : Math.Abs(q.Magnitude) * 1e-6;
            var moved = new Dictionary<string, Binding>(locals, StringComparer.Ordinal) { [name] = new VariableBinding(new ScalarValue(new Quantity(q.Magnitude + step, q.Dimension))) };
            var at = new LayeredScope(scope, moved);
            if (Evaluator.Evaluate(left, at).Value is { } l && Evaluator.Evaluate(right, at).Value is { } r)
                change += Math.Abs(Math.Abs(l.Magnitude - r.Magnitude) - residual);
        }
        return change;
    }

    // Solved again with each input 1 % larger: the % change of each answer.
    private static IReadOnlyList<SolverSensitivity> Sensitivities(SolverData data, IScope scope, SolverReport report)
    {
        var baseline = Answers(data, report)!;
        var unknowns = new HashSet<string>(data.IsMultiple ? data.Unknowns : [data.Variable.Trim()], StringComparer.Ordinal);
        var inputs = References(data)
            .Where(name => !unknowns.Contains(name) && scope.Lookup(name) is VariableBinding { Value: ScalarValue { Quantity.Magnitude: var v } } && v != 0 && double.IsFinite(v))
            .OrderBy(name => name, StringComparer.Ordinal)
            .Take(MaxSensitivityInputs);
        var results = new List<SolverSensitivity>();
        foreach (var input in inputs)
        {
            var value = ((ScalarValue)((VariableBinding)scope.Lookup(input)!).Value).Quantity;
            var moved = new LayeredScope(scope, new Dictionary<string, Binding>(StringComparer.Ordinal)
            {
                [input] = new VariableBinding(new Quantity(value.Magnitude * 1.01, value.Dimension)),
            });
            var answers = Answers(data, SolveCore(data, moved));
            results.Add(new SolverSensitivity(input, baseline.Select<Quantity, double?>((b, i) =>
                answers is null || b.Magnitude == 0 ? null : (answers[i].Magnitude - b.Magnitude) / Math.Abs(b.Magnitude) * 100).ToList()));
        }
        return results;
    }

    // Solved at each of SweepSteps + 1 equal steps of the parameter from SweepFrom to SweepTo.
    private static SolverSweep? Sweep(SolverData plain, SolverData data, IScope scope, out string? problem)
    {
        problem = null;
        var name = data.SweepName.Trim();
        Quantity? Read(string text, string what)
        {
            try
            {
                return Evaluator.Evaluate(Parse(text, what), scope).Value;
            }
            catch (SolverError)
            {
                return null;
            }
        }
        var from = Read(data.SweepFrom, "The sweep's first value");
        var to = Read(data.SweepTo, "The sweep's last value");
        if (from is not { } a || to is not { } b)
        {
            problem = "The sweep's first and last values must be single values.";
            return null;
        }
        if (a.Dimension != b.Dimension && a.Dimension.IsDimensionless && a.Magnitude == 0) a = new Quantity(0, b.Dimension);
        if (a.Dimension != b.Dimension && b.Dimension.IsDimensionless && b.Magnitude == 0) b = new Quantity(0, a.Dimension);
        if (a.Dimension != b.Dimension)
        {
            problem = "The sweep's first and last values must have compatible units.";
            return null;
        }
        if (scope.Lookup(name) is not VariableBinding { Value: ScalarValue { Quantity: var current } })
        {
            problem = $"{name} is not a value defined above, so it cannot be swept.";
            return null;
        }
        if (current.Dimension != a.Dimension)
        {
            problem = $"{name} is in {UnitOf(current.Dimension)}, but the sweep's values are in {UnitOf(a.Dimension)}.";
            return null;
        }
        var values = Enumerable.Range(0, data.SweepSteps + 1)
            .Select(k => new Quantity(a.Magnitude + (b.Magnitude - a.Magnitude) * k / data.SweepSteps, a.Dimension)).ToList();
        var results = values.Select(v => Answers(plain, SolveCore(plain, new LayeredScope(scope,
            new Dictionary<string, Binding>(StringComparer.Ordinal) { [name] = new VariableBinding(v) })))).ToList();
        return new SolverSweep(name, values, Columns(plain), results);
    }
}
