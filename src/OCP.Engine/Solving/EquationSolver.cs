using OCP.Core.Diagnostics;
using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine.Solving;

/// <summary>What a solver region shows. Quantities are in SI; the worksheet formats them.</summary>
/// <param name="Roots">The verified real solutions, smallest first; empty unless <see cref="Solved"/>.</param>
/// <param name="Complex">For an analytical quadratic without real roots: the roots Real ± i·Imaginary.</param>
/// <param name="Method">The method that produced the result, e.g. "Brent's method" or "Quadratic formula".</param>
/// <param name="Residual">Relative residual |lhs − rhs| / max(|lhs|, |rhs|), the worst over the roots.</param>
/// <param name="ResidualQuantity">The absolute residual lhs − rhs at that root, in the sides' unit.</param>
/// <param name="UnknownDimension">The unknown's dimension, when it could be established.</param>
/// <param name="Notes">What the user should know: other roots may exist, which guess was used, and so on.</param>
public sealed record SolverReport(
    SolveStatus Status,
    IReadOnlyList<Quantity> Roots,
    (Quantity Real, Quantity Imaginary)? Complex,
    string? Method,
    int Iterations,
    double Residual,
    Quantity? ResidualQuantity,
    Dimension? UnknownDimension,
    string Message,
    IReadOnlyList<string> Notes)
{
    public bool Solved => Status == SolveStatus.Converged && Roots.Count > 0;

    /// <summary>Optimization: the objective's value at the optimum (or at the nearest point found when none met the constraints).</summary>
    public Quantity? Objective { get; init; }

    /// <summary>Optimization: each constraint at that point.</summary>
    public IReadOnlyList<ConstraintCheck> Checks { get; init; } = [];

    /// <summary>Each equation's two sides at the solution.</summary>
    public IReadOnlyList<ConstraintCheck> EquationChecks { get; init; } = [];

    /// <summary>The % change of each answer for 1 % more of each input; empty unless asked for.</summary>
    public IReadOnlyList<SolverSensitivity> Sensitivities { get; init; } = [];

    /// <summary>The answers over the range of a swept input; null unless asked for (or when it could not be set up).</summary>
    public SolverSweep? Sweep { get; init; }

    /// <summary>Why the sweep could not be set up; null when it was, or not asked for.</summary>
    public string? SweepProblem { get; init; }

    /// <summary>The value stored in the result variable: the root, or a column vector of the roots; null when not solved.</summary>
    public Value? Binding => !Solved ? null : Roots.Count == 1 ? new ScalarValue(Roots[0]) : new MatrixValue(Roots.Count, 1, Roots);

    /// <summary>The diagnostic code that best describes a failure, for the worksheet's error list.</summary>
    public DiagnosticCode Code => Status switch
    {
        SolveStatus.DivisionByZero => DiagnosticCode.DivisionByZero,
        SolveStatus.InvalidUnits => DiagnosticCode.DimensionMismatch,
        SolveStatus.InvalidInput => DiagnosticCode.InvalidArgument,
        _ => DiagnosticCode.FunctionEvaluationFailed,
    };

    internal static SolverReport Failure(SolveStatus status, string message, Dimension? unknown = null, SolverMethod? method = null, int iterations = 0, IReadOnlyList<string>? notes = null) =>
        new(status, [], null, method is { } m ? EquationSolver.Describe(m) : null, iterations, double.NaN, null, unknown, message, notes ?? []);
}

/// <summary>
/// Solves one equation in one unknown, as set up in a solver region, with the worksheet's
/// definitions above it. Every solution is checked by substituting it into the equation, and
/// the residual is reported; a result that did not converge is a failure, never a solution.
/// </summary>
/// <remarks>
/// Units: the unknown takes the unit of the initial guess (or of the bounds); the two sides of
/// the equation must have the same dimension, and the residual is judged relative to their
/// size, so the tolerance means the same in mm as in m. In analytical mode without a guess,
/// the unknown's unit is inferred from the units in the equation.
/// </remarks>
public static partial class EquationSolver
{
    /// <summary>Grid pieces for a root search.</summary>
    public const int SearchIntervals = 400;

    /// <summary>A substituted root must satisfy the equation to this relative residual.</summary>
    public const double VerificationTolerance = 1e-8;

    // The solve itself, without the sweep, check and sensitivity added by Solve.
    private static SolverReport SolveCore(SolverData data, IScope scope)
    {
        if (data.Validate() is { } invalid)
            return SolverReport.Failure(SolveStatus.InvalidInput, invalid);
        try
        {
            if (data.Mode == SolverMode.Optimize)
                return Optimize(data, scope);
            if (data.Mode == SolverMode.LeastSquares)
                return LeastSquaresFit(data, scope);
            if (data.IsSystem)
                return SolveSystem(data, scope);
            var problem = Problem.Create(data, scope);
            return data.Mode switch
            {
                SolverMode.Analytical => Analytical(problem),
                SolverMode.RootSearch => Search(problem),
                _ => Numerical(problem),
            };
        }
        catch (SolverError e)
        {
            return e.Report;
        }
    }

    /// <summary>The names in an equation that could be its unknown, in order of appearance: variables, not functions.</summary>
    public static IReadOnlyList<string> Unknowns(string equation)
    {
        try
        {
            var names = new List<string>();
            foreach (var one in SolverData.SplitList(equation))
            {
                var (left, right) = Sides(one);
                foreach (var side in new[] { left, right })
                    Collect(side, names);
            }
            return names;
        }
        catch (SolverError)
        {
            return [];
        }

        static void Collect(ExpressionNode node, List<string> names)
        {
            switch (node)
            {
                case VariableReference v when !BuiltIns.IsBuiltIn(v.Name) && !names.Contains(v.Name):
                    names.Add(v.Name);
                    break;
                case UnaryExpression u:
                    Collect(u.Operand, names);
                    break;
                case BinaryExpression b:
                    Collect(b.Left, names);
                    Collect(b.Right, names);
                    break;
                case FunctionCall call:
                    foreach (var argument in call.Arguments)
                        Collect(argument, names);
                    break;
                case ConditionalExpression conditional:
                    foreach (var part in conditional.Branches.SelectMany(b => new[] { b.Condition, b.Value }).Append(conditional.Otherwise))
                        if (part is not null)
                            Collect(part, names);
                    break;
            }
        }
    }

    /// <summary>Every name the solver's expressions use, and the unknown (whose worksheet value can be the guess).</summary>
    public static IReadOnlySet<string> References(SolverData data)
    {
        var names = new HashSet<string>(data.Unknowns, StringComparer.Ordinal);
        var expressions = new List<ExpressionNode>();
        foreach (var equation in data.Equations)
        {
            try
            {
                var (left, right) = Sides(equation);
                expressions.Add(left);
                expressions.Add(right);
            }
            catch (SolverError)
            {
            }
        }
        // Optimization: the objective, both sides of each constraint, and every bound and choice.
        IEnumerable<string> texts = [.. data.Guesses, data.SecondGuess, .. data.PerUnknown(data.Lower), .. data.PerUnknown(data.Upper),
            .. data.PerUnknown(data.Choices).SelectMany(c => c.Split(',')), data.Objective, data.SweepFrom, data.SweepTo];
        if (data.HasSweep)
            names.Add(data.SweepName.Trim());
        foreach (var constraint in data.ConstraintList)
        {
            try
            {
                var relation = ReadRelation(constraint);
                expressions.Add(relation.Left);
                expressions.Add(relation.Right);
            }
            catch (SolverError)
            {
            }
        }
        foreach (var text in texts)
        {
            if (!string.IsNullOrWhiteSpace(text) && LatexTranslator.Translate(text).Text is { } engcal && Parser.ParseExpression(engcal).Node is { } node)
                expressions.Add(node);
        }
        foreach (var node in expressions)
            names.UnionWith(Syntax.References.Of(new EvaluationStatement(node, null, default)));
        return names;
    }

    internal static string Describe(SolverMethod method) => method switch
    {
        SolverMethod.Newton => "Newton–Raphson",
        SolverMethod.Secant => "Secant method",
        SolverMethod.Bisection => "Bisection",
        SolverMethod.Brent => "Brent's method",
        _ => "Automatic",
    };

    private static SolverReport Numerical(Problem p)
    {
        var finder = p.Finder();
        var notes = new List<string>(p.Notes);
        RootResult result;
        switch (p.Data.Method)
        {
            case SolverMethod.Newton:
                result = finder.Newton(p.RequireGuess("Newton–Raphson"), p.Lower, p.Upper);
                break;
            case SolverMethod.Secant:
                result = finder.Secant(p.RequireGuess("The secant method"), p.SecondGuess, p.Lower, p.Upper);
                break;
            case SolverMethod.Bisection or SolverMethod.Brent:
            {
                var (lower, upper) = p.RequireBounds(Describe(p.Data.Method));
                result = p.Data.Method == SolverMethod.Bisection ? finder.Bisection(lower, upper) : finder.Brent(lower, upper);
                break;
            }
            default:
                result = Automatic(p, finder, notes);
                break;
        }
        if (!result.Converged)
            return SolverReport.Failure(result.Status, result.Message, p.Dimension, result.Method, result.Iterations, notes);

        if (!p.IsLinear)
            notes.Add($"This is the root {(p.Lower is not null && p.Upper is not null && result.Method is SolverMethod.Brent or SolverMethod.Bisection ? "found in the bracket" : "reached from the initial guess")}. The equation may have other roots: other guesses or bounds can reach them, and Root search lists the sign changes in an interval.");
        var root = new Quantity(result.Root, p.Dimension);
        var (residual, absolute) = p.Verify(result.Root);
        return new SolverReport(SolveStatus.Converged, [root], null, Describe(result.Method), result.Iterations, residual, absolute, p.Dimension, result.Message, notes);
    }

    // Brent when the bounds bracket a root; otherwise Newton from the guess, then the secant
    // method if Newton fails. Every choice and fallback is reported in the notes.
    private static RootResult Automatic(Problem p, RootFinder finder, List<string> notes)
    {
        if (p.Lower is { } lower && p.Upper is { } upper)
        {
            var problem = finder.CheckBracket(lower, upper, out _, out _);
            if (problem is null)
            {
                notes.Add("Automatic: the bounds bracket a root, so Brent's method was used.");
                return finder.Brent(lower, upper);
            }
            if (p.Guess is null)
                return new RootResult(SolveStatus.InvalidInterval, double.NaN, 0, double.NaN, SolverMethod.Brent, problem);
            notes.Add($"Automatic: the bounds do not bracket a root ({problem.TrimEnd('.')}), so Newton–Raphson was used from the initial guess, within the bounds.");
        }
        else if (p.Lower is not null || p.Upper is not null)
            notes.Add("Automatic: only one bound is given, so it limits the iteration but no bracketing method can be used.");

        var guess = p.RequireGuess("Automatic mode without a bracketing interval");
        var newton = finder.Newton(guess, p.Lower, p.Upper);
        if (newton.Converged)
        {
            notes.Add("Automatic: Newton–Raphson from the initial guess.");
            return newton;
        }
        var secant = p.Finder().Secant(guess, p.SecondGuess, p.Lower, p.Upper);
        if (secant.Converged)
        {
            notes.Add($"Automatic: Newton–Raphson failed ({newton.Message.TrimEnd('.')}), so the secant method was used from the same guess.");
            return secant;
        }
        // Report Newton's failure, the first method tried, with the secant method's as a note.
        notes.Add($"The secant method, tried next, also failed: {secant.Message}");
        return newton;
    }

    private static SolverReport Search(Problem p)
    {
        var (lower, upper) = p.RequireBounds("Root search");
        if (!(lower < upper))
            return SolverReport.Failure(SolveStatus.InvalidInterval, "The lower bound must be smaller than the upper bound.", p.Dimension);
        var found = p.Finder().Search(lower, upper, SearchIntervals);
        var notes = new List<string>(p.Notes)
        {
            $"Root search looks for sign changes of lhs − rhs at {SearchIntervals + 1} evenly spaced points and refines each with Brent's method. Roots where the curve only touches zero, or that are closer together than the spacing, can be missed: this is not a proof that there are no others.",
        };
        if (found.Count == 0)
            return SolverReport.Failure(SolveStatus.NoRootFound, "No root found in the interval: lhs − rhs does not change sign at any of the search points.", p.Dimension, SolverMethod.Brent, 0, notes);
        var roots = found.Select(r => r.Root).Distinct().Order().ToList();
        var worst = roots.Select(p.Verify).MaxBy(v => v.Relative);
        if (roots.Count > 1)
            notes.Add($"{roots.Count} roots found; the result is a vector of them, smallest first ({p.Data.StoredName}[0] is the first).");
        return new SolverReport(SolveStatus.Converged, roots.Select(r => new Quantity(r, p.Dimension)).ToList(), null, "Root search (Brent's method)",
            found.Sum(r => r.Iterations), worst.Relative, worst.Absolute, p.Dimension, $"{roots.Count} root(s) found on the interval.", notes);
    }

    private static SolverReport Analytical(Problem p)
    {
        var degree = Math.Max(
            PolynomialSolver.Degree(p.Left, p.Variable, out var leftReason) ?? int.MaxValue,
            PolynomialSolver.Degree(p.Right, p.Variable, out var rightReason) ?? int.MaxValue);
        if (degree == int.MaxValue)
            return SolverReport.Failure(SolveStatus.Unsupported,
                $"Analytical mode solves equations that are linear or quadratic in {p.Variable}; this one is not, because {leftReason ?? rightReason}. Use Numerical mode with an initial guess, or Root search over an interval.", p.Dimension);
        if (degree > 2)
            return SolverReport.Failure(SolveStatus.Unsupported,
                $"The equation is a polynomial of degree {degree} in {p.Variable}; Analytical mode solves degree 1 and 2 only. Use Numerical mode with an initial guess, or Root search over an interval to find each real root.", p.Dimension);
        if (degree == 0)
            return Constant(p);

        // Coefficients from three exact evaluations; a second pass at the roots' own size
        // keeps rounding small when they are far from the first guess of the scale.
        var s = p.Guess is { } g && g != 0 ? Math.Abs(g) : 1;
        var (roots, scale) = Closed(p, degree, s);
        var size = roots.Real.Count > 0 ? roots.Real.Max(Math.Abs) : 0;
        if (size > 0 && (size > 10 * s || size < s / 10))
            (roots, scale) = Closed(p, degree, size);

        var notes = new List<string>(p.Notes);
        var method = degree == 1 ? "Closed form (linear)" : "Closed form (quadratic formula)";
        switch (roots.Case)
        {
            case PolynomialCase.Identity:
                return SolverReport.Failure(SolveStatus.InfiniteSolutions, $"Every value of {p.Variable} satisfies the equation: its two sides are identical.", p.Dimension);
            case PolynomialCase.Contradiction:
                return SolverReport.Failure(SolveStatus.NoSolution, $"No value of {p.Variable} satisfies the equation: {p.Variable} cancels out and the two sides differ.", p.Dimension);
            case PolynomialCase.ComplexRoots:
                return new SolverReport(SolveStatus.NoRealSolution, [],
                    (new Quantity(roots.ComplexReal, p.Dimension), new Quantity(roots.ComplexImaginary, p.Dimension)), method, 0, double.NaN, null, p.Dimension,
                    "No real solution: the two roots are complex conjugates. No value is stored.", notes);
            case PolynomialCase.RepeatedRoot:
                notes.Add("The discriminant is zero: this is a repeated (double) root.");
                break;
            case PolynomialCase.TwoRealRoots:
                notes.Add($"Two real roots; the result is a vector of both, smallest first ({p.Data.StoredName}[0] is the first).");
                break;
        }

        var checks = roots.Real.Select(p.Verify).ToList();
        var worst = checks.MaxBy(c => c.Relative);
        if (worst.Relative > VerificationTolerance)
            return SolverReport.Failure(SolveStatus.VerificationFailed,
                $"The closed-form roots do not satisfy the equation when substituted (relative residual {worst.Relative:G3}), probably because of rounding in nearly equal coefficients. Use Numerical mode.", p.Dimension);
        return new SolverReport(SolveStatus.Converged, roots.Real.Select(r => new Quantity(r, p.Dimension)).ToList(), null, method, 0,
            worst.Relative, worst.Absolute, p.Dimension, $"Exact solution of a {(degree == 1 ? "linear" : "quadratic")} equation, checked by substitution.", notes);
    }

    private static (PolynomialRoots Roots, double Scale) Closed(Problem p, int degree, double s)
    {
        var f0 = p.Required(0);
        var fp = p.Required(s);
        var fm = p.Required(-s);
        var c = f0.Value;
        var b = (fp.Value - fm.Value) / (2 * s);
        var a = degree == 2 ? (fp.Value + fm.Value - 2 * c) / (2 * s * s) : 0;
        var scale = Math.Max(f0.Scale, Math.Max(fp.Scale, fm.Scale));
        return (PolynomialSolver.Solve(a, b, c, scale, s), scale);
    }

    // Neither side mentions the unknown: the equation is simply true or false.
    private static SolverReport Constant(Problem p)
    {
        var sample = p.Required(0);
        return Math.Abs(sample.Value) <= Evaluator.EqualityTolerance * sample.Scale
            ? SolverReport.Failure(SolveStatus.InfiniteSolutions, $"{p.Variable} does not appear in the equation, and the equation holds, so every value of {p.Variable} satisfies it.", p.Dimension)
            : SolverReport.Failure(SolveStatus.NoSolution, $"{p.Variable} does not appear in the equation, and the equation does not hold, so it has no solution.", p.Dimension);
    }

    internal static (ExpressionNode Left, ExpressionNode Right) Sides(string equation)
    {
        if (string.IsNullOrWhiteSpace(equation))
            throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, "The equation is empty."));
        var positions = new List<int>();
        for (var i = 0; i < equation.Length; i++)
        {
            if (equation[i] != '=')
                continue;
            var before = i > 0 ? equation[i - 1] : ' ';
            var after = i + 1 < equation.Length ? equation[i + 1] : ' ';
            if (before is '<' or '>' or '!' or '=' || after == '=')
                continue; // part of a comparison: <=, >=, !=, ==
            positions.Add(i);
        }
        if (positions.Count > 1)
            throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, "The equation has more than one '='. Write one equation, e.g. x^2 = 2."));
        if (positions.Count == 0)
            return (Parse(equation, "The equation"), new NumberLiteral(0, default));
        var at = positions[0];
        return (Parse(equation[..at], "The left side"), Parse(equation[(at + 1)..], "The right side"));
    }

    private static ExpressionNode Parse(string text, string what)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{what} is empty."));
        var translation = LatexTranslator.Translate(text);
        if (translation.Text is not { } engcal)
            throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{what}: {translation.Error!.Message}"));
        var parsed = Parser.ParseExpression(engcal);
        return parsed.Node ?? throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{what}: {parsed.Error!.Message}"));
    }

    private static string UnitOf(Dimension dimension) =>
        dimension.IsDimensionless ? "no unit" : UnitFormatter.PreferredUnit(dimension).Symbol;

    /// <summary>One equation set up for solving: parsed sides, the unknown's unit, guesses and bounds as SI magnitudes.</summary>
    private sealed class Problem
    {
        private readonly IScope _scope;
        private ExpressionNode? _derivative;
        private bool _derivativeTried;

        private Problem(SolverData data, IScope scope, ExpressionNode left, ExpressionNode right)
        {
            Data = data;
            _scope = scope;
            Left = left;
            Right = right;
        }

        public SolverData Data { get; }
        public string Variable => Data.Variable;
        public ExpressionNode Left { get; }
        public ExpressionNode Right { get; }
        public Dimension Dimension { get; private set; }
        public double? Guess { get; private set; }
        public double? SecondGuess { get; private set; }
        public double? Lower { get; private set; }
        public double? Upper { get; private set; }
        public List<string> Notes { get; } = [];

        public bool IsLinear =>
            PolynomialSolver.Degree(Left, Variable, out _) is { } l && PolynomialSolver.Degree(Right, Variable, out _) is { } r && Math.Max(l, r) <= 1;

        public static Problem Create(SolverData data, IScope scope)
        {
            var (left, right) = Sides(data.Equation);
            var p = new Problem(data, scope, left, right);
            if (!SymbolicDerivative.Depends(left, data.Variable) && !SymbolicDerivative.Depends(right, data.Variable) && data.Mode != SolverMode.Analytical)
                throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"The unknown {data.Variable} does not appear in the equation."));
            p.ReadSettings();
            p.CheckUnits();
            return p;
        }

        public RootFinder Finder()
        {
            if (!_derivativeTried)
            {
                _derivativeTried = true;
                // A side that does not depend on the unknown differentiates to a unitless 0, which
                // must be left out rather than subtracted from a derivative that has a unit.
                if (SymbolicDerivative.Differentiate(Left, Variable) is { } dl && SymbolicDerivative.Differentiate(Right, Variable) is { } dr)
                    _derivative = dr is NumberLiteral { Value: 0 } ? dl
                        : dl is NumberLiteral { Value: 0 } ? new UnaryExpression(UnaryOperator.Negate, dr, default)
                        : new BinaryExpression(BinaryOperator.Subtract, dl, dr, default, default);
            }
            var derivative = _derivative;
            return new RootFinder(Sample, Data.Tolerance, Data.MaxIterations) { Derivative = derivative is null ? null : x => Slope(derivative, x) };
        }

        public double RequireGuess(string method) => Guess ?? throw new SolverError(SolverReport.Failure(SolveStatus.InvalidGuess,
            $"{method} needs an initial guess for {Variable}, e.g. 1 m{(Lower is not null && Upper is not null ? ", or choose Brent's method to use the bounds" : "")}.", Dimension));

        public (double Lower, double Upper) RequireBounds(string method) =>
            Lower is { } l && Upper is { } u ? (l, u) : throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInterval, $"{method} needs both a lower and an upper bound for {Variable}.", Dimension));

        /// <summary>The relative and the absolute residual of the equation at a root.</summary>
        public (double Relative, Quantity Absolute) Verify(double root)
        {
            var sample = Sample(root);
            if (!sample.Ok)
                throw new SolverError(SolverReport.Failure(SolveStatus.EvaluationFailed, $"The solution cannot be substituted back into the equation: {sample.Error}.", Dimension));
            var sides = Evaluate(Left, root).Value!.Value.Dimension;
            return (Math.Abs(sample.Value) / Math.Max(sample.Scale, 1e-300), new Quantity(sample.Value, sides));
        }

        /// <summary>lhs − rhs at x; failure is fatal (used where the equation must evaluate).</summary>
        public Sample Required(double x)
        {
            var sample = Sample(x);
            return sample.Ok ? sample : throw new SolverError(SolverReport.Failure(sample.DivisionByZero ? SolveStatus.DivisionByZero : SolveStatus.EvaluationFailed,
                $"The equation cannot be evaluated at {Variable} = {x:G6} (SI): {sample.Error}.", Dimension));
        }

        public Sample Sample(double x)
        {
            var left = Evaluate(Left, x);
            var right = Evaluate(Right, x);
            foreach (var side in new[] { left, right })
            {
                if (side.Matrix is not null)
                    return new Sample(double.NaN, 0, "a side of the equation is a matrix; the solver needs single values");
                if (side.Value is null)
                    return new Sample(double.NaN, 0, side.Problem, side.Diagnostics.Any(d => d.Code == DiagnosticCode.DivisionByZero));
            }
            var (l, r) = (left.Value!.Value, right.Value!.Value);
            if (!Agree(l, r))
                return new Sample(double.NaN, 0, $"the left side is in {UnitOf(l.Dimension)} but the right side in {UnitOf(r.Dimension)}");
            return new Sample(l.Magnitude - r.Magnitude, Math.Max(Math.Abs(l.Magnitude), Math.Abs(r.Magnitude)));
        }

        // The sides need one unit, except that a plain 0 goes with any, as in Mathcad
        // (a·x² + b·x + c = 0 with c in m²).
        internal static bool Agree(Quantity left, Quantity right) =>
            left.Dimension == right.Dimension || IsPlainZero(left) || IsPlainZero(right);

        private static bool IsPlainZero(Quantity q) => q.Magnitude == 0 && q.Dimension.IsDimensionless;

        private double? Slope(ExpressionNode derivative, double x) =>
            Evaluate(derivative, x).Value is { } d && double.IsFinite(d.Magnitude) ? d.Magnitude : null;

        private EvaluationResult Evaluate(ExpressionNode node, double x) => Evaluate(node, new Quantity(x, Dimension));

        private EvaluationResult Evaluate(ExpressionNode node, Quantity x) =>
            Evaluator.Evaluate(node, new LayeredScope(_scope, new Dictionary<string, Binding>(StringComparer.Ordinal) { [Variable] = new VariableBinding(x) }));

        private void ReadSettings()
        {
            var guess = Setting(Data.Guess, "The initial guess");
            if (guess is null && Data.Mode == SolverMode.Numerical && _scope.Lookup(Variable) is VariableBinding { Value: ScalarValue defined })
            {
                guess = defined.Quantity;
                Notes.Add($"No initial guess was given, so the worksheet's value of {Variable} above this region was used.");
            }
            var second = Setting(Data.SecondGuess, "The second starting point");
            var lower = Setting(Data.Lower, "The lower bound");
            var upper = Setting(Data.Upper, "The upper bound");

            Dimension? dimension = (guess ?? lower ?? upper)?.Dimension;
            foreach (var (value, what) in new[] { (second, "second starting point"), (lower, "lower bound"), (upper, "upper bound") })
            {
                if (value is { } v && dimension is { } d && v.Dimension != d)
                    throw new SolverError(SolverReport.Failure(SolveStatus.InvalidUnits,
                        $"The {what} is in {UnitOf(v.Dimension)} but {(guess is not null ? "the initial guess" : "the lower bound")} is in {UnitOf(d)}; they must have compatible units.", d));
            }
            if (dimension is null)
            {
                if (Data.Mode != SolverMode.Analytical)
                    throw new SolverError(SolverReport.Failure(Data.Mode == SolverMode.RootSearch ? SolveStatus.InvalidInterval : SolveStatus.InvalidGuess,
                        Data.Mode == SolverMode.RootSearch
                            ? $"Root search needs a lower and an upper bound for {Variable}."
                            : $"Numerical mode needs an initial guess for {Variable} (with its unit, e.g. 1 m), or a lower and upper bound."));
                dimension = Infer() ?? throw new SolverError(SolverReport.Failure(SolveStatus.InvalidUnits,
                    $"The unit of {Variable} could not be worked out from the equation. Give an initial guess with its unit (e.g. 1 m) to set it."));
                if (!dimension.Value.IsDimensionless)
                    Notes.Add($"{Variable} is in {UnitOf(dimension.Value)}, worked out from the units in the equation.");
            }
            Dimension = dimension.Value;
            Guess = guess?.Magnitude;
            SecondGuess = second?.Magnitude;
            Lower = lower?.Magnitude;
            Upper = upper?.Magnitude;
        }

        private Quantity? Setting(string text, string what)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            var result = Evaluator.Evaluate(Parse(text, what), _scope);
            if (result.Matrix is not null)
                throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{what} must be a single value, not a matrix."));
            if (result.Value is not { } value)
                throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{what}: {result.Problem}"));
            if (!double.IsFinite(value.Magnitude))
                throw new SolverError(SolverReport.Failure(SolveStatus.InvalidInput, $"{what} is not a finite number."));
            return value;
        }

        // The two sides must evaluate, with the same dimension, at a point in the unknown's unit.
        private void CheckUnits()
        {
            var x = Guess ?? (Lower is { } l && Upper is { } u ? l + (u - l) / 2 : Lower ?? Upper ?? 1);
            var left = Evaluate(Left, x);
            var right = Evaluate(Right, x);
            var mismatch = left.Diagnostics.Concat(right.Diagnostics).FirstOrDefault(d => d.Code is DiagnosticCode.DimensionMismatch or DiagnosticCode.DimensionedExponent);
            if (mismatch is not null || (left.Value is { } lv && right.Value is { } rv && !Agree(lv, rv)))
            {
                var detail = mismatch?.Message ?? $"the left side is in {UnitOf(left.Value!.Value.Dimension)} but the right side in {UnitOf(right.Value!.Value.Dimension)}";
                var hint = Infer() is { } fits && fits != Dimension
                    ? $" The equation is consistent with {Variable} in {UnitOf(fits)}: give the guess and bounds that unit (e.g. 1 {UnitOf(fits)})."
                    : "";
                throw new SolverError(SolverReport.Failure(SolveStatus.InvalidUnits, $"The units do not agree with {Variable} in {UnitOf(Dimension)}: {detail}.{hint}", Dimension));
            }
            if (left.Matrix is not null || right.Matrix is not null)
                throw new SolverError(SolverReport.Failure(SolveStatus.Unsupported, "A side of the equation is a matrix. The solver handles one equation in one unknown; systems of equations are not supported yet.", Dimension));
        }

        /// <summary>
        /// A dimension for the unknown that makes the equation consistent: tried among no unit,
        /// the units of the values in the equation, and their ratios and square roots.
        /// </summary>
        private Dimension? Infer()
        {
            var leaves = new HashSet<Dimension>();
            CollectDimensions(Left, leaves);
            CollectDimensions(Right, leaves);
            var candidates = new List<Dimension> { default };
            foreach (var a in leaves)
            {
                candidates.Add(a);
                foreach (var b in leaves)
                    candidates.Add(a.Divide(b));
            }
            foreach (var d in candidates.ToList())
                candidates.Add(d.Pow(new Rational(1, 2)));
            foreach (var d in candidates.Distinct())
            {
                if (new[] { 1.0, 2.0 }.All(x => Consistent(new Quantity(x, d))))
                    return d;
            }
            return null;

            bool Consistent(Quantity x)
            {
                var l = Evaluate(Left, x).Value;
                var r = Evaluate(Right, x).Value;
                return l is { } lq && r is { } rq && lq.Dimension == rq.Dimension;
            }
        }

        private void CollectDimensions(ExpressionNode node, HashSet<Dimension> into)
        {
            switch (node)
            {
                case QuantityLiteral q:
                    into.Add(q.Unit.Dimension);
                    break;
                case VariableReference v when v.Name != Variable && _scope.Lookup(v.Name) is VariableBinding { Value: ScalarValue s }:
                    into.Add(s.Quantity.Dimension);
                    break;
                case UnaryExpression u:
                    CollectDimensions(u.Operand, into);
                    break;
                case BinaryExpression b:
                    CollectDimensions(b.Left, into);
                    CollectDimensions(b.Right, into);
                    break;
                case FunctionCall call:
                    foreach (var argument in call.Arguments)
                        CollectDimensions(argument, into);
                    break;
            }
        }
    }

    private sealed class SolverError(SolverReport report) : Exception(report.Message)
    {
        public SolverReport Report { get; } = report;
    }
}
