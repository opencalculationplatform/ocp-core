using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine.Solving;

/// <summary>A constraint at the optimum: its two sides, whether it holds, and whether it limits the optimum.</summary>
/// <param name="Text">The constraint as written.</param>
/// <param name="Relation">"≤", "≥", "&lt;", "&gt;" or "=".</param>
/// <param name="Active">It is met with (almost) nothing to spare: the optimum lies on it.</param>
public sealed record ConstraintCheck(string Text, string Relation, Quantity Left, Quantity Right, bool Satisfied, bool Active);

public static partial class EquationSolver
{
    private const double FeasibleTolerance = 1e-6;   // relative violation still counted as met
    private const double ActiveTolerance = 1e-3;     // relative slack counted as on the constraint

    // An unknown of an optimization or best fit: its unit, starting value, bounds and choices, in SI.
    private sealed class Unknown(string name)
    {
        public string Name { get; } = name;
        public Dimension Dimension { get; set; }
        public double? Guess { get; set; }
        public double? Lower { get; set; }
        public double? Upper { get; set; }
        public double[]? Values { get; set; }   // discrete: these only
        public bool Discrete => Values is not null;

        public double Start => Guess ?? (Lower, Upper) switch
        {
            ({ } lo, { } hi) => (lo + hi) / 2,
            ({ } lo, null) => lo == 0 ? 1 : lo + Math.Abs(lo),
            (null, { } hi) => hi == 0 ? -1 : hi - Math.Abs(hi),
            _ => 0,
        };

        // The step that counts as one unit of movement: half the bounded range, or the size of the value.
        public double Scale => Lower is { } lo && Upper is { } hi && hi > lo ? (hi - lo) / 2
            : Math.Max(Math.Abs(Start), Math.Max(Math.Abs(Lower ?? 0), Math.Abs(Upper ?? 0))) is var size and > 0 ? size / 2 : 1;

        public double Clamp(double x) => Math.Min(Math.Max(x, Lower ?? double.NegativeInfinity), Upper ?? double.PositiveInfinity);
    }

    // A relation to meet: left op right.
    private sealed record Relation(string Text, string Op, ExpressionNode Left, ExpressionNode Right);

    // What a point gives: the objective, and each constraint's two sides; null when it cannot be evaluated there.
    private sealed record PointValue(double Objective, Dimension ObjectiveDimension, (double Left, double Right, Dimension Dimension)[] Sides);

    private static SolverReport Optimize(SolverData data, IScope scope)
    {
        var unknowns = ReadUnknowns(data, scope, requireStart: false);
        var objective = Parse(data.Objective.Replace("≤", @"\le ").Replace("≥", @"\ge "), "The objective");
        var relations = data.ConstraintList.Select(ReadRelation).ToList();
        var evaluations = 0;

        PointValue? At(double[] x)
        {
            evaluations++;
            var locals = new Dictionary<string, Binding>(StringComparer.Ordinal);
            for (var i = 0; i < x.Length; i++)
                locals[unknowns[i].Name] = new VariableBinding(new Quantity(x[i], unknowns[i].Dimension));
            var at = new LayeredScope(scope, locals);
            if (Evaluator.Evaluate(objective, at).Value is not { } f || !double.IsFinite(f.Magnitude))
                return null;
            var sides = new (double, double, Dimension)[relations.Count];
            for (var k = 0; k < relations.Count; k++)
            {
                if (Evaluator.Evaluate(relations[k].Left, at).Value is not { } l || Evaluator.Evaluate(relations[k].Right, at).Value is not { } r)
                    return null;
                if (l.Dimension != r.Dimension && !(r.Dimension.IsDimensionless && r.Magnitude == 0) && !(l.Dimension.IsDimensionless && l.Magnitude == 0))
                    throw new SolverError(SolverReport.Failure(SolveStatus.InvalidUnits,
                        $"\"{relations[k].Text}\" compares {UnitOf(l.Dimension)} with {UnitOf(r.Dimension)}."));
                sides[k] = (l.Magnitude, r.Magnitude, l.Dimension.IsDimensionless && l.Magnitude == 0 ? r.Dimension : l.Dimension);
            }
            return new PointValue(f.Magnitude, f.Dimension, sides);
        }

        // Scales: the objective's and each constraint's size at the first point that can be evaluated, so all count alike.
        var first = unknowns.Select(u => u.Discrete ? u.Values![0] : u.Clamp(u.Start)).ToArray();
        var start = At(first) ?? throw new SolverError(SolverReport.Failure(SolveStatus.EvaluationFailed,
            "The objective or a constraint cannot be evaluated at the starting point. Give initial guesses inside the region where they can."));
        var objectiveScale = Math.Abs(start.Objective) > 0 ? Math.Abs(start.Objective) : 1;
        var sideScales = start.Sides.Select(s => Math.Max(Math.Max(Math.Abs(s.Left), Math.Abs(s.Right)), 1e-300)).ToArray();
        double Violation(PointValue p, int k)
        {
            var (l, r, _) = p.Sides[k];
            var scale = Math.Max(sideScales[k], Math.Max(Math.Abs(l), Math.Abs(r)));
            var d = (l - r) / scale;
            return relations[k].Op switch { "≤" or "<" => Math.Max(d, 0), "≥" or ">" => Math.Max(-d, 0), _ => Math.Abs(d) };
        }
        double Worst(PointValue p) => relations.Count == 0 ? 0 : Enumerable.Range(0, relations.Count).Max(k => Violation(p, k));
        double Goal(PointValue p) => (data.Maximize ? -p.Objective : p.Objective) / objectiveScale;
        // Better: feasible before infeasible; among feasible the better objective, among infeasible the smaller violation.
        bool Better(PointValue a, PointValue? b)
        {
            if (b is null) return true;
            var (fa, fb) = (Worst(a) <= FeasibleTolerance, Worst(b) <= FeasibleTolerance);
            return fa != fb ? fa : fa ? Goal(a) < Goal(b) - 1e-15 * Math.Abs(Goal(b)) : Worst(a) < Worst(b);
        }

        var continuous = Enumerable.Range(0, unknowns.Count).Where(i => !unknowns[i].Discrete).ToArray();
        var discrete = Enumerable.Range(0, unknowns.Count).Where(i => unknowns[i].Discrete).ToArray();
        long combinations = discrete.Aggregate(1L, (n, i) => n * unknowns[i].Values!.Length);
        var limit = continuous.Length == 0 ? SolverData.MaxCombinations : 400;
        if (combinations > limit)
            throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput,
                $"The choices make {combinations:N0} combinations; at most {limit:N0} are tried{(continuous.Length > 0 ? " with continuous unknowns" : "")}. Narrow the choices or the bounds."));

        double[]? best = null;
        PointValue? bestValue = null;
        var starts = 0;
        foreach (var combination in Combinations(discrete.Select(i => unknowns[i].Values!).ToArray()))
        {
            var x = (double[])first.Clone();
            for (var k = 0; k < discrete.Length; k++)
                x[discrete[k]] = combination[k];
            if (continuous.Length == 0)
            {
                if (At(x) is { } value && Better(value, bestValue))
                    (best, bestValue) = (x, value);
                continue;
            }
            // The continuous unknowns, from several starts, with penalties for the constraints growing round by round.
            foreach (var from in StartPoints(unknowns, continuous, discrete.Length > 0 ? 2 : 8))
            {
                starts++;
                var u = new double[continuous.Length];
                double[] Point(double[] v)
                {
                    var p = (double[])x.Clone();
                    for (var k = 0; k < continuous.Length; k++)
                    {
                        var unknown = unknowns[continuous[k]];
                        p[continuous[k]] = unknown.Clamp(from[k] + v[k] * unknown.Scale);
                    }
                    return p;
                }
                foreach (var weight in new[] { 1e2, 1e4, 1e6, 1e8 })
                {
                    double Penalized(double[] v)
                    {
                        if (At(Point(v)) is not { } value)
                            return 1e30;
                        var penalty = relations.Count == 0 ? 0 : Enumerable.Range(0, relations.Count).Sum(k => Math.Pow(Violation(value, k), 2));
                        return Goal(value) + weight * penalty;
                    }
                    u = NelderMead(Penalized, u, weight == 1e2 ? 0.25 : 0.02, Math.Max(200, data.MaxIterations * 4) * continuous.Length);
                }
                var found = Point(u);
                if (At(found) is { } result && Better(result, bestValue))
                    (best, bestValue) = (found, result);
            }
        }
        if (best is null || bestValue is null)
            return SolverReport.Failure(SolveStatus.EvaluationFailed, "The objective could not be evaluated at any point tried.", iterations: evaluations);

        // Whole numbers stay whole; the report says how each constraint stands.
        var checks = relations.Select((r, k) =>
        {
            var (l, rr, dimension) = bestValue.Sides[k];
            var scale = Math.Max(sideScales[k], Math.Max(Math.Abs(l), Math.Abs(rr)));
            var met = Violation(bestValue, k) <= FeasibleTolerance;
            var active = r.Op != "=" && met && Math.Abs(l - rr) / scale <= ActiveTolerance;
            return new ConstraintCheck(r.Text, r.Op, new Quantity(l, dimension), new Quantity(rr, dimension), met, active);
        }).ToList();
        var worst = Worst(bestValue);
        var roots = best.Select((v, i) => new Quantity(v, unknowns[i].Dimension)).ToList();
        var objectiveValue = new Quantity(bestValue.Objective, bestValue.ObjectiveDimension);
        var method = continuous.Length == 0
            ? $"Search of all {combinations:N0} combinations"
            : discrete.Length == 0
                ? $"Nelder–Mead with penalties for the constraints, from {starts} starts"
                : $"Search of {combinations:N0} combinations, Nelder–Mead for {string.Join(", ", continuous.Select(i => unknowns[i].Name))}";
        var notes = new List<string>();
        if (continuous.Length > 0)
            notes.Add("The best of several starts. A problem with several minima may have a better one elsewhere: change the guesses or bounds to check.");
        else
            notes.Add("Every combination of the choices was tried, so this is the best of them.");
        for (var i = 0; i < unknowns.Count; i++)
        {
            var u = unknowns[i];
            if (!u.Discrete && (u.Lower is { } lo && Math.Abs(best[i] - lo) <= 1e-6 * u.Scale || u.Upper is { } hi && Math.Abs(best[i] - hi) <= 1e-6 * u.Scale))
                notes.Add($"{u.Name} is at its bound: a wider bound might give a better optimum.");
        }
        if (worst > FeasibleTolerance)
        {
            var failing = checks.Where(c => !c.Satisfied).Select(c => $"\"{c.Text}\"");
            return new SolverReport(SolveStatus.NoSolution, [], null, method, evaluations, worst, null, null,
                $"No point meeting every constraint was found; the nearest misses {string.Join(", ", failing)}.", notes)
            { Objective = objectiveValue, Checks = checks };
        }
        var word = data.Maximize ? "Largest" : "Smallest";
        return new SolverReport(SolveStatus.Converged, roots, null, method, evaluations, worst, null, null,
            checks.Count == 0 ? $"{word} objective found." : $"{word} objective meeting all {checks.Count} constraint{(checks.Count == 1 ? "" : "s")}.", notes)
        { Objective = objectiveValue, Checks = checks };
    }

    // Every combination of the discrete values (one empty combination when there are none).
    private static IEnumerable<double[]> Combinations(double[][] lists)
    {
        var index = new int[lists.Length];
        while (true)
        {
            yield return index.Select((k, i) => lists[i][k]).ToArray();
            var d = lists.Length - 1;
            while (d >= 0 && ++index[d] == lists[d].Length)
                index[d--] = 0;
            if (d < 0)
                yield break;
        }
    }

    // Starting points for the continuous unknowns: the guesses, then spread over the bounds (or around the guesses).
    private static IEnumerable<double[]> StartPoints(List<Unknown> unknowns, int[] continuous, int count)
    {
        yield return continuous.Select(i => unknowns[i].Clamp(unknowns[i].Start)).ToArray();
        var random = new Random(20261113);   // the same starts every time, so results repeat
        for (var s = 1; s < count; s++)
            yield return continuous.Select(i =>
            {
                var u = unknowns[i];
                var t = (s - 1 + random.NextDouble()) / (count - 1);   // stratified: one start in each slice
                return u.Lower is { } lo && u.Upper is { } hi ? lo + (hi - lo) * t : u.Clamp(u.Start + (2 * t - 1) * 2 * u.Scale);
            }).ToArray();
    }

    /// <summary>Nelder–Mead's simplex method: the minimum of <paramref name="f"/> near <paramref name="x0"/>, at most <paramref name="maxEvaluations"/> evaluations.</summary>
    internal static double[] NelderMead(Func<double[], double> f, double[] x0, double step, int maxEvaluations)
    {
        var n = x0.Length;
        var points = new double[n + 1][];
        var values = new double[n + 1];
        points[0] = (double[])x0.Clone();
        values[0] = f(points[0]);
        for (var i = 0; i < n; i++)
        {
            points[i + 1] = (double[])x0.Clone();
            points[i + 1][i] += step;
            values[i + 1] = f(points[i + 1]);
        }
        var evaluations = n + 1;
        while (evaluations < maxEvaluations)
        {
            var order = Enumerable.Range(0, n + 1).OrderBy(i => values[i]).ToArray();
            points = order.Select(i => points[i]).ToArray();
            values = order.Select(i => values[i]).ToArray();
            var spread = Math.Abs(values[n] - values[0]);
            var size = Enumerable.Range(1, n).Max(i => Enumerable.Range(0, n).Max(k => Math.Abs(points[i][k] - points[0][k])));
            if (size < 1e-10 || spread <= 1e-14 * (Math.Abs(values[0]) + 1e-14) && size < 1e-6)
                break;
            var centroid = new double[n];
            for (var i = 0; i < n; i++)
                for (var k = 0; k < n; k++)
                    centroid[k] += points[i][k] / n;
            double[] Toward(double t) => centroid.Select((c, k) => c + t * (points[n][k] - c)).ToArray();
            var reflected = Toward(-1);
            var fr = f(reflected);
            evaluations++;
            if (fr < values[0])
            {
                var expanded = Toward(-2);
                var fe = f(expanded);
                evaluations++;
                (points[n], values[n]) = fe < fr ? (expanded, fe) : (reflected, fr);
            }
            else if (fr < values[n - 1])
            {
                (points[n], values[n]) = (reflected, fr);
            }
            else
            {
                var contracted = fr < values[n] ? Toward(-0.5) : Toward(0.5);
                var fc = f(contracted);
                evaluations++;
                if (fc < Math.Min(fr, values[n]))
                {
                    (points[n], values[n]) = (contracted, fc);
                }
                else
                {
                    for (var i = 1; i <= n; i++)
                    {
                        points[i] = points[i].Select((v, k) => points[0][k] + 0.5 * (v - points[0][k])).ToArray();
                        values[i] = f(points[i]);
                        evaluations++;
                    }
                }
            }
        }
        var bestIndex = Array.IndexOf(values, values.Min());
        return points[bestIndex];
    }

    // The unknowns with their units, guesses, bounds and choices.
    private static List<Unknown> ReadUnknowns(SolverData data, IScope scope, bool requireStart)
    {
        var names = data.Unknowns;
        var guesses = data.PerUnknown(data.Guess);
        var lowers = data.PerUnknown(data.Lower);
        var uppers = data.PerUnknown(data.Upper);
        var choices = data.PerUnknown(data.Choices);
        string Item(IReadOnlyList<string> list, int i) => list.Count == 0 ? string.Empty : list[i];
        Quantity? Read(string text, string what)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            var value = Evaluator.Evaluate(Parse(text, what), scope).Value;
            return value is { } q && double.IsFinite(q.Magnitude) ? q
                : throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{what} must be a single value."));
        }
        var unknowns = new List<Unknown>();
        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i];
            var u = new Unknown(name);
            var guess = Read(Item(guesses, i), $"The initial guess of {name}");
            var lower = Read(Item(lowers, i), $"The lower bound of {name}");
            var upper = Read(Item(uppers, i), $"The upper bound of {name}");
            var choice = Item(choices, i).Trim();
            var listed = choice.Length == 0 || choice.Equals("integer", StringComparison.OrdinalIgnoreCase) ? null
                : choice.Split(',').Select(c => Read(c.Trim(), $"A choice of {name}")!.Value).ToList();
            var dimension = guess?.Dimension ?? lower?.Dimension ?? upper?.Dimension ?? listed?[0].Dimension ?? default;
            u.Dimension = dimension;
            Quantity Fit(Quantity q, string what) =>
                q.Dimension == dimension ? q : q.Dimension.IsDimensionless && q.Magnitude == 0 ? new Quantity(0, dimension)
                : throw new SolverError(SolverReport.Failure(SolveStatus.InvalidUnits, $"{what} of {name} is in {UnitOf(q.Dimension)}, not {UnitOf(dimension)} like its other values."));
            u.Guess = guess is { } g ? Fit(g, "The initial guess").Magnitude : null;
            u.Lower = lower is { } lo ? Fit(lo, "The lower bound").Magnitude : null;
            u.Upper = upper is { } hi ? Fit(hi, "The upper bound").Magnitude : null;
            if (u.Lower > u.Upper)
                throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"The lower bound of {name} is above its upper bound."));
            if (listed is not null)
                u.Values = listed.Select(q => Fit(q, "A choice").Magnitude).Distinct().ToArray();
            else if (choice.Equals("integer", StringComparison.OrdinalIgnoreCase))
            {
                if (u.Lower is not { } a || u.Upper is not { } b)
                    throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{name} is a whole number: give its lower and upper bounds."));
                if (!dimension.IsDimensionless)
                    throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{name} is a whole number, so it has no unit."));
                var count = Math.Floor(b) - Math.Ceiling(a) + 1;
                if (count is < 1 or > SolverData.MaxCombinations)
                    throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{name} has {count:N0} whole values between its bounds; give 1 to {SolverData.MaxCombinations:N0}."));
                u.Values = Enumerable.Range(0, (int)count).Select(k => Math.Ceiling(a) + k).ToArray();
            }
            if (requireStart && u.Guess is null)
                throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"Give an initial guess for {name}."));
            unknowns.Add(u);
        }
        return unknowns;
    }

    // "U_M ≤ 1" → its sides and relation; the relation found at the outermost level of the formula.
    private static Relation ReadRelation(string text)
    {
        var latex = text.Replace("≤", @"\le ").Replace("≥", @"\ge ").Replace("⩽", @"\le ").Replace("⩾", @"\ge ");
        var translation = LatexTranslator.Translate(latex);
        if (translation.Text is not { } engcal)
            throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"\"{text}\": {translation.Error!.Message}"));
        var depth = 0;
        for (var i = 0; i < engcal.Length; i++)
        {
            var c = engcal[i];
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') depth--;
            else if (depth == 0 && c is '<' or '>' or '=')
            {
                var two = i + 1 < engcal.Length && engcal[i + 1] == '=';
                var op = c switch { '<' => two ? "≤" : "<", '>' => two ? "≥" : ">", _ => "=" };
                var (left, right) = (engcal[..i], engcal[(i + (two || c == '=' && i + 1 < engcal.Length && engcal[i + 1] == '=' ? 2 : 1))..]);
                ExpressionNode Side(string side, string what) =>
                    Parser.ParseExpression(side).Node ?? throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"\"{text}\": its {what} cannot be read."));
                return new Relation(text, op, Side(left, "left side"), Side(right, "right side"));
            }
        }
        throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"\"{text}\" is not a constraint: write it with ≤, ≥, <, > or =."));
    }

    /// <summary>
    /// The best fit: the unknowns making Σ(lhs − rhs)² least over the equations (a matrix equation counts once per
    /// element), each equation weighted by its size at the guesses, by Levenberg–Marquardt; bounds are kept.
    /// </summary>
    private static SolverReport LeastSquaresFit(SolverData data, IScope scope)
    {
        var unknowns = ReadUnknowns(data, scope, requireStart: true);
        var equations = data.Equations.Select(Sides).ToList();
        var evaluations = 0;
        var dimensions = new Dimension[equations.Count];
        List<double[]>? Residuals(double[] x)
        {
            evaluations++;
            var locals = new Dictionary<string, Binding>(StringComparer.Ordinal);
            for (var i = 0; i < x.Length; i++)
                locals[unknowns[i].Name] = new VariableBinding(new Quantity(x[i], unknowns[i].Dimension));
            var at = new LayeredScope(scope, locals);
            var all = new List<double[]>();
            foreach (var (left, right) in equations)
            {
                var (l, r) = (Evaluator.Evaluate(left, at).Result, Evaluator.Evaluate(right, at).Result);
                if (l is null || r is null)
                    return null;
                var (ls, rs) = (Elements(l), Elements(r));
                if (rs.Count == 1 && ls.Count > 1) rs = Enumerable.Repeat(rs[0], ls.Count).ToList();
                if (ls.Count == 1 && rs.Count > 1) ls = Enumerable.Repeat(ls[0], rs.Count).ToList();
                if (ls.Count != rs.Count)
                    throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, "The two sides of an equation have different sizes."));
                if (ls[0].Dimension != rs[0].Dimension && !(rs[0].Dimension.IsDimensionless && rs[0].Magnitude == 0))
                    throw new SolverError(SolverReport.Failure(SolveStatus.InvalidUnits, $"An equation compares {UnitOf(ls[0].Dimension)} with {UnitOf(rs[0].Dimension)}."));
                dimensions[all.Count] = ls[0].Dimension.IsDimensionless && ls[0].Magnitude == 0 ? rs[0].Dimension : ls[0].Dimension;
                all.Add(ls.Select((q, k) => q.Magnitude - rs[k].Magnitude).ToArray());
            }
            return all;
        }
        static IReadOnlyList<Quantity> Elements(Value v) => v switch
        {
            ScalarValue s => [s.Quantity],
            MatrixValue m => m.Elements,
            _ => throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, "An equation of a best fit gives neither a value nor a matrix.")),
        };

        var x0 = unknowns.Select(u => u.Clamp(u.Start)).ToArray();
        var r0 = Residuals(x0) ?? throw new SolverError(SolverReport.Failure(SolveStatus.EvaluationFailed, "The equations cannot be evaluated at the initial guesses."));
        // Equations in one unit count alike (an ordinary least-squares fit); equations in different units are
        // weighted by the size of their residuals at the guesses, so that no unit outweighs another.
        var weights = new double[r0.Count];
        foreach (var group in Enumerable.Range(0, r0.Count).GroupBy(i => dimensions[i]))
        {
            var values = group.SelectMany(i => r0[i]).ToArray();
            var size = Math.Sqrt(values.Sum(v => v * v) / values.Length);
            foreach (var i in group)
                weights[i] = size > 0 ? 1 / size : 1;
        }
        var count = r0.Sum(r => r.Length);
        if (count < unknowns.Count)
            throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{unknowns.Count} unknowns need at least {unknowns.Count} equation values to fit; these give {count}."));
        double[]? Vector(double[] x) => Residuals(x) is { } r ? r.SelectMany((e, i) => e.Select(v => v * weights[i])).ToArray() : null;
        double[] FromU(double[] u) => u.Select((v, i) => unknowns[i].Clamp(x0[i] + v * unknowns[i].Scale)).ToArray();

        var n = unknowns.Count;
        var uNow = new double[n];
        var rNow = Vector(FromU(uNow))!;
        var cost = rNow.Sum(v => v * v);
        var lambda = 1e-3;
        var iterations = 0;
        for (; iterations < data.MaxIterations; iterations++)
        {
            // The Jacobian by central differences.
            var jacobian = new double[rNow.Length, n];
            for (var j = 0; j < n; j++)
            {
                const double h = 1e-6;
                var (up, down) = ((double[])uNow.Clone(), (double[])uNow.Clone());
                up[j] += h;
                down[j] -= h;
                var (ru, rd) = (Vector(FromU(up)), Vector(FromU(down)));
                if (ru is null || rd is null)
                    return SolverReport.Failure(SolveStatus.EvaluationFailed, "The equations cannot be evaluated near the current point.", iterations: evaluations);
                for (var i = 0; i < rNow.Length; i++)
                    jacobian[i, j] = (ru[i] - rd[i]) / (2 * h);
            }
            var improved = false;
            for (var attempt = 0; attempt < 12 && !improved; attempt++)
            {
                var a = new double[n, n];
                var g = new double[n];
                for (var p = 0; p < n; p++)
                {
                    for (var i = 0; i < rNow.Length; i++)
                        g[p] -= jacobian[i, p] * rNow[i];
                    for (var q = 0; q < n; q++)
                        for (var i = 0; i < rNow.Length; i++)
                            a[p, q] += jacobian[i, p] * jacobian[i, q];
                    a[p, p] *= 1 + lambda;
                    a[p, p] += 1e-12;
                }
                if (SolveLinear(a, g) is not { } step)
                {
                    lambda *= 10;
                    continue;
                }
                var uTry = uNow.Select((v, k) => v + step[k]).ToArray();
                if (Vector(FromU(uTry)) is { } rTry && rTry.Sum(v => v * v) is var c && c < cost)
                {
                    var change = cost - c;
                    (uNow, rNow, cost) = (uTry, rTry, c);
                    lambda = Math.Max(lambda / 10, 1e-12);
                    improved = true;
                    if (change <= data.Tolerance * Math.Max(cost, 1e-300) || step.Max(Math.Abs) <= data.Tolerance)
                        iterations = data.MaxIterations;   // converged
                }
                else
                {
                    lambda *= 10;
                }
            }
            if (!improved)
                break;   // no step lowers the sum further: a minimum
        }
        var best = FromU(uNow);
        var rms = Math.Sqrt(cost / rNow.Length);
        var roots = best.Select((v, i) => new Quantity(v, unknowns[i].Dimension)).ToList();
        var notes = new List<string>
        {
            $"{rNow.Length} values fitted with {n} unknowns. Equations in one unit count alike; different units are weighted by the size of their residuals at the guesses.",
            "The fit reached from the initial guesses; another fit may exist elsewhere.",
        };
        return new SolverReport(SolveStatus.Converged, roots, null, "Levenberg–Marquardt (least squares)", evaluations, rms, null, null,
            $"Best fit: root-mean-square residual {rms:G4} of the residuals at the guesses.", notes);
    }

    // Gaussian elimination with partial pivoting; null when singular.
    private static double[]? SolveLinear(double[,] a, double[] b)
    {
        var n = b.Length;
        var m = (double[,])a.Clone();
        var x = (double[])b.Clone();
        for (var c = 0; c < n; c++)
        {
            var pivot = Enumerable.Range(c, n - c).MaxBy(r => Math.Abs(m[r, c]));
            if (Math.Abs(m[pivot, c]) < 1e-300)
                return null;
            if (pivot != c)
            {
                for (var k = 0; k < n; k++) (m[c, k], m[pivot, k]) = (m[pivot, k], m[c, k]);
                (x[c], x[pivot]) = (x[pivot], x[c]);
            }
            for (var r = c + 1; r < n; r++)
            {
                var factor = m[r, c] / m[c, c];
                for (var k = c; k < n; k++) m[r, k] -= factor * m[c, k];
                x[r] -= factor * x[c];
            }
        }
        for (var r = n - 1; r >= 0; r--)
        {
            for (var k = r + 1; k < n; k++) x[r] -= m[r, k] * x[k];
            x[r] /= m[r, r];
        }
        return x.All(double.IsFinite) ? x : null;
    }
}
