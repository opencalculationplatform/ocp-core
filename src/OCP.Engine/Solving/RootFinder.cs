using OCP.Core.Documents;

namespace OCP.Engine.Solving;

public enum SolveStatus
{
    Converged,
    NoConvergence,
    InvalidGuess,
    InvalidInterval,
    DivisionByZero,
    SingularDerivative,
    LeftBounds,
    EvaluationFailed,

    // Outcomes of the solver as a whole, before or instead of an iteration.
    InvalidInput,
    InvalidUnits,
    Unsupported,
    NoRealSolution,
    NoSolution,
    InfiniteSolutions,
    NoRootFound,
    VerificationFailed,
}

/// <summary>The equation's residual f = lhs − rhs at one point, with the size of its sides.</summary>
/// <param name="Scale">max(|lhs|, |rhs|): the residual is judged relative to it, so tolerances mean the same in any unit.</param>
/// <param name="Error">Why the equation could not be evaluated there, or null.</param>
/// <param name="DivisionByZero">The evaluation failed because it divided by zero.</param>
public readonly record struct Sample(double Value, double Scale, string? Error = null, bool DivisionByZero = false)
{
    public bool Ok => Error is null && double.IsFinite(Value);
}

/// <param name="Root">The root (SI magnitude), meaningful only when <see cref="Status"/> is Converged.</param>
/// <param name="Residual">|f| relative to the size of the equation's sides at the root.</param>
/// <param name="Method">The method that produced the result.</param>
/// <param name="Message">What happened, for the user: why it failed, or which method was used and why.</param>
public sealed record RootResult(SolveStatus Status, double Root, int Iterations, double Residual, SolverMethod Method, string Message)
{
    public bool Converged => Status == SolveStatus.Converged;
}

/// <summary>
/// Finds one root of f(x) = 0 by Newton–Raphson, the secant method, bisection or Brent's
/// method, on SI magnitudes. Units are the caller's concern; the residual is relative to the
/// size of the equation's two sides, so a tolerance means the same whatever the unit.
/// </summary>
/// <remarks>
/// Convergence: |f| ≤ tolerance × scale, where scale is the larger of the sides' sizes at the
/// root and at the start; or, for the open methods, a step below tolerance × |x| with
/// |f| ≤ √tolerance × scale. Bracketing methods also stop when the bracket is narrower than
/// tolerance × |x|. A result that meets none of these within the iteration limit is not
/// converged and is never presented as a solution.
/// </remarks>
public sealed class RootFinder(Func<double, Sample> f, double tolerance, int maxIterations)
{
    private readonly double _tolerance = tolerance;
    private readonly int _maxIterations = maxIterations;
    private double _scale;

    /// <summary>The exact derivative, when the caller could form one; otherwise a numerical one is used.</summary>
    public Func<double, double?>? Derivative { get; init; }

    public RootResult Newton(double x0, double? lower = null, double? upper = null)
    {
        var start = f(x0);
        if (!start.Ok)
            return Fail(start.DivisionByZero ? SolveStatus.DivisionByZero : SolveStatus.InvalidGuess, SolverMethod.Newton, 0, $"The equation cannot be evaluated at the initial guess: {start.Error ?? "the result is not finite"}.");
        _scale = Math.Max(start.Scale, Math.Abs(start.Value));
        var xScale = XScale(x0, lower, upper);
        var x = x0;
        var sample = start;
        var (slopes, numericalSteps) = (0, 0);
        for (var i = 1; i <= _maxIterations; i++)
        {
            if (IsRoot(sample))
                return Done(SolverMethod.Newton, x, sample, i - 1, NewtonMessage(slopes, numericalSteps));

            var slope = Derivative?.Invoke(x);
            slopes++;
            if (slope is null)
            {
                slope = NumericalDerivative(x, xScale);
                numericalSteps++;
            }
            if (slope is not { } d || !double.IsFinite(d))
                return Fail(SolveStatus.EvaluationFailed, SolverMethod.Newton, i, $"The derivative cannot be evaluated at x = {x:G6}.");
            // A slope this small gives a step out of all proportion: the tangent is (nearly) flat.
            if (Math.Abs(d) * xScale <= 1e-13 * Math.Max(Math.Abs(sample.Value), 1e-300))
                return Fail(SolveStatus.SingularDerivative, SolverMethod.Newton, i, $"The derivative is zero or nearly zero at x = {x:G6}, so Newton's step is undefined. Try another initial guess, or bounds with Brent's method.");

            var step = sample.Value / d;
            x -= step;
            if (Outside(x, lower, upper))
                return Fail(SolveStatus.LeftBounds, SolverMethod.Newton, i, $"Newton's iteration left the bounds (x = {x:G6}). Try a guess nearer the root, or Brent's method within the bounds.");
            sample = f(x);
            if (!sample.Ok)
                return Fail(SolveStatus.EvaluationFailed, SolverMethod.Newton, i, $"The equation cannot be evaluated at x = {x:G6}: {sample.Error ?? "the result is not finite"}.");
            if (Math.Abs(step) <= _tolerance * Math.Max(Math.Abs(x), xScale) && Math.Abs(sample.Value) <= Math.Sqrt(_tolerance) * Scale(sample))
                return Done(SolverMethod.Newton, x, sample, i, NewtonMessage(slopes, numericalSteps));
        }
        return Fail(SolveStatus.NoConvergence, SolverMethod.Newton, _maxIterations, $"Newton–Raphson did not converge in {_maxIterations} iterations (last x = {x:G6}, relative residual {Relative(sample):G3}).");
    }

    public RootResult Secant(double x0, double? x1 = null, double? lower = null, double? upper = null)
    {
        var a = f(x0);
        if (!a.Ok)
            return Fail(a.DivisionByZero ? SolveStatus.DivisionByZero : SolveStatus.InvalidGuess, SolverMethod.Secant, 0, $"The equation cannot be evaluated at the initial guess: {a.Error ?? "the result is not finite"}.");
        _scale = Math.Max(a.Scale, Math.Abs(a.Value));
        var xScale = XScale(x0, lower, upper);
        var xPrevious = x0;
        var x = x1 ?? x0 + Math.Max(Math.Abs(x0), xScale) * 1e-3;
        var previous = a;
        var sample = f(x);
        if (!sample.Ok)
            return Fail(SolveStatus.InvalidGuess, SolverMethod.Secant, 0, $"The equation cannot be evaluated at the second starting point: {sample.Error ?? "the result is not finite"}.");
        for (var i = 1; i <= _maxIterations; i++)
        {
            if (IsRoot(sample))
                return Done(SolverMethod.Secant, x, sample, i - 1, "Secant method.");
            var difference = sample.Value - previous.Value;
            if (difference == 0)
                return Fail(SolveStatus.DivisionByZero, SolverMethod.Secant, i, $"The secant line is horizontal (f is equal at x = {xPrevious:G6} and {x:G6}), so the step divides by zero. Try other starting points.");
            var step = sample.Value * (x - xPrevious) / difference;
            (xPrevious, previous) = (x, sample);
            x -= step;
            if (Outside(x, lower, upper))
                return Fail(SolveStatus.LeftBounds, SolverMethod.Secant, i, $"The secant iteration left the bounds (x = {x:G6}).");
            sample = f(x);
            if (!sample.Ok)
                return Fail(SolveStatus.EvaluationFailed, SolverMethod.Secant, i, $"The equation cannot be evaluated at x = {x:G6}: {sample.Error ?? "the result is not finite"}.");
            if (Math.Abs(step) <= _tolerance * Math.Max(Math.Abs(x), xScale) && Math.Abs(sample.Value) <= Math.Sqrt(_tolerance) * Scale(sample))
                return Done(SolverMethod.Secant, x, sample, i, "Secant method.");
        }
        return Fail(SolveStatus.NoConvergence, SolverMethod.Secant, _maxIterations, $"The secant method did not converge in {_maxIterations} iterations (last x = {x:G6}).");
    }

    public RootResult Bisection(double lower, double upper) => Bracketed(lower, upper, SolverMethod.Bisection);

    public RootResult Brent(double lower, double upper) => Bracketed(lower, upper, SolverMethod.Brent);

    /// <summary>Checks that [lower, upper] brackets a root; null when it does, else why not.</summary>
    public string? CheckBracket(double lower, double upper, out Sample fa, out Sample fb)
    {
        fa = f(lower);
        fb = f(upper);
        if (!(lower < upper))
            return "The lower bound must be smaller than the upper bound.";
        if (!fa.Ok)
            return $"The equation cannot be evaluated at the lower bound: {fa.Error ?? "the result is not finite"}.";
        if (!fb.Ok)
            return $"The equation cannot be evaluated at the upper bound: {fb.Error ?? "the result is not finite"}.";
        if (fa.Value != 0 && fb.Value != 0 && Math.Sign(fa.Value) == Math.Sign(fb.Value))
            return $"The interval does not bracket a root: lhs − rhs has the same sign at both bounds ({fa.Value:G4} and {fb.Value:G4}, in SI units). Choose bounds where it changes sign.";
        return null;
    }

    private RootResult Bracketed(double a, double b, SolverMethod method)
    {
        if (CheckBracket(a, b, out var fa, out var fb) is { } problem)
            return Fail(SolveStatus.InvalidInterval, method, 0, problem);
        _scale = Math.Max(Math.Max(fa.Scale, fb.Scale), Math.Max(Math.Abs(fa.Value), Math.Abs(fb.Value)));
        if (fa.Value == 0)
            return Done(method, a, fa, 0, "The lower bound is a root.");
        if (fb.Value == 0)
            return Done(method, b, fb, 0, "The upper bound is a root.");
        return method == SolverMethod.Bisection ? BisectionLoop(a, b, fa) : BrentLoop(a, b, fa, fb);
    }

    private RootResult BisectionLoop(double a, double b, Sample fa)
    {
        var xScale = Math.Max(Math.Abs(a), Math.Abs(b));
        for (var i = 1; i <= _maxIterations; i++)
        {
            var m = a + (b - a) / 2;
            var fm = f(m);
            if (!fm.Ok)
                return Fail(SolveStatus.EvaluationFailed, SolverMethod.Bisection, i, $"The equation cannot be evaluated at x = {m:G6}: {fm.Error ?? "the result is not finite"}.");
            if (IsRoot(fm) || (b - a) / 2 <= _tolerance * Math.Max(Math.Abs(m), xScale * 1e-300))
                return Done(SolverMethod.Bisection, m, fm, i, "Bisection.");
            if (Math.Sign(fm.Value) == Math.Sign(fa.Value))
                (a, fa) = (m, fm);
            else
                b = m;
        }
        return Fail(SolveStatus.NoConvergence, SolverMethod.Bisection, _maxIterations, $"Bisection needs more than {_maxIterations} iterations at this tolerance (bracket now [{a:G8}, {b:G8}]).");
    }

    // Brent's method (R. P. Brent, 1973): inverse quadratic interpolation and secant steps,
    // falling back to bisection whenever they would not shrink the bracket fast enough.
    private RootResult BrentLoop(double a, double b, Sample fa, Sample fb)
    {
        var fA = fa.Value;
        var fB = fb.Value;
        var c = a;
        var fC = fA;
        var d = b - a;
        var e = d;
        var last = fb;
        for (var i = 1; i <= _maxIterations; i++)
        {
            if (Math.Sign(fB) == Math.Sign(fC))
            {
                (c, fC) = (a, fA);
                d = e = b - a;
            }
            if (Math.Abs(fC) < Math.Abs(fB))
            {
                (a, b, c) = (b, c, b);
                (fA, fB, fC) = (fB, fC, fB);
            }
            var tol = 2 * double.Epsilon + _tolerance * Math.Abs(b);
            var m = (c - b) / 2;
            if (Math.Abs(m) <= tol || fB == 0 || Math.Abs(fB) <= _tolerance * Scale(last))
                return Done(SolverMethod.Brent, b, last with { Value = fB }, i - 1, "Brent's method.");

            if (Math.Abs(e) >= tol && Math.Abs(fA) > Math.Abs(fB))
            {
                double p, q;
                var s = fB / fA;
                if (a == c)
                {
                    p = 2 * m * s;
                    q = 1 - s;
                }
                else
                {
                    var r = fA / fC;
                    var t = fB / fC;
                    p = s * (2 * m * r * (r - t) - (b - a) * (t - 1));
                    q = (r - 1) * (t - 1) * (s - 1);
                }
                if (p > 0)
                    q = -q;
                p = Math.Abs(p);
                if (2 * p < Math.Min(3 * m * q - Math.Abs(tol * q), Math.Abs(e * q)))
                {
                    e = d;
                    d = p / q;
                }
                else
                {
                    d = m;
                    e = m;
                }
            }
            else
            {
                d = m;
                e = m;
            }
            (a, fA) = (b, fB);
            b += Math.Abs(d) > tol ? d : (m > 0 ? tol : -tol);
            last = f(b);
            if (!last.Ok)
                return Fail(SolveStatus.EvaluationFailed, SolverMethod.Brent, i, $"The equation cannot be evaluated at x = {b:G6}: {last.Error ?? "the result is not finite"}.");
            fB = last.Value;
        }
        return Fail(SolveStatus.NoConvergence, SolverMethod.Brent, _maxIterations, $"Brent's method needs more than {_maxIterations} iterations at this tolerance.");
    }

    /// <summary>
    /// Every root on [lower, upper] where lhs − rhs changes sign between neighbouring points of
    /// a grid of <paramref name="intervals"/> pieces (or is zero at one), each refined by
    /// Brent's method. Roots where the curve only touches zero, or closer together than the
    /// grid spacing, can be missed: this is a search, not a proof that there are no others.
    /// </summary>
    public IReadOnlyList<RootResult> Search(double lower, double upper, int intervals)
    {
        var roots = new List<RootResult>();
        var step = (upper - lower) / intervals;
        var previousX = lower;
        var previous = f(lower);
        for (var k = 1; k <= intervals; k++)
        {
            var x = k == intervals ? upper : lower + k * step;
            var sample = f(x);
            if (previous.Ok && previous.Value == 0)
                roots.Add(new RootResult(SolveStatus.Converged, previousX, 0, 0, SolverMethod.Brent, "A grid point is a root."));
            else if (previous.Ok && sample.Ok && sample.Value != 0 && Math.Sign(previous.Value) != Math.Sign(sample.Value))
            {
                var result = new RootFinder(f, _tolerance, _maxIterations).Brent(previousX, x);
                // A sign change across a pole (1/x) is not a root: its residual stays large.
                if (result.Converged && result.Residual <= Math.Sqrt(_tolerance))
                    roots.Add(result);
            }
            (previousX, previous) = (x, sample);
        }
        if (previous.Ok && previous.Value == 0)
            roots.Add(new RootResult(SolveStatus.Converged, upper, 0, 0, SolverMethod.Brent, "A grid point is a root."));
        return roots;
    }

    private string NewtonMessage(int slopes, int numericalSteps) =>
        Derivative is null || (numericalSteps > 0 && numericalSteps == slopes)
            ? "Newton–Raphson with a numerical (central-difference) derivative."
            : numericalSteps == 0
                ? "Newton–Raphson with the exact derivative."
                : $"Newton–Raphson with the exact derivative; a numerical derivative was used at {numericalSteps} point(s) where the exact one could not be evaluated.";

    private double NumericalDerivative(double x, double xScale)
    {
        // Central difference; h balances truncation against rounding error.
        var h = 6e-6 * Math.Max(Math.Abs(x), xScale);
        var right = f(x + h);
        var left = f(x - h);
        return right.Ok && left.Ok ? (right.Value - left.Value) / (2 * h) : double.NaN;
    }

    private bool IsRoot(Sample sample) => sample.Value == 0 || Math.Abs(sample.Value) <= _tolerance * Scale(sample);

    private double Scale(Sample sample) => Math.Max(Math.Max(sample.Scale, _scale), 1e-300);

    private double Relative(Sample sample) => Math.Abs(sample.Value) / Scale(sample);

    private static double XScale(double x0, double? lower, double? upper) =>
        Math.Max(Math.Max(Math.Abs(x0), lower is { } l && upper is { } u ? Math.Abs(u - l) : 0), 1e-12);

    private static bool Outside(double x, double? lower, double? upper) =>
        !double.IsFinite(x) || (lower is { } l && x < l) || (upper is { } u && x > u);

    private RootResult Done(SolverMethod method, double x, Sample sample, int iterations, string message) =>
        new(SolveStatus.Converged, x, iterations, Relative(sample), method, message);

    private static RootResult Fail(SolveStatus status, SolverMethod method, int iterations, string message) =>
        new(status, double.NaN, iterations, double.NaN, method, message);
}
