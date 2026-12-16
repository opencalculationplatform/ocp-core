using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OCP.Core.Documents;

public enum SolverMode
{
    /// <summary>A closed-form solution for linear and quadratic equations; refused for anything else.</summary>
    Analytical,

    /// <summary>One root by an iterative method, from the initial guess and/or bounds.</summary>
    Numerical,

    /// <summary>Every sign change of the equation on a grid over [lower, upper], each refined by Brent's method.</summary>
    RootSearch,

    /// <summary>
    /// The smallest (or largest) value of <see cref="SolverData.Objective"/> over the unknowns, within their bounds and
    /// choices, meeting <see cref="SolverData.Constraints"/>.
    /// </summary>
    Optimize,

    /// <summary>The best fit of the equations, as many as wanted: the unknowns making the sum of their squared residuals least.</summary>
    LeastSquares,
}

public enum SolverMethod
{
    /// <summary>Brent's method when the bounds bracket a root, otherwise Newton–Raphson (then the secant method if Newton fails); the method used is always reported.</summary>
    Automatic,
    Newton,
    Secant,
    Bisection,
    Brent,
}

/// <summary>
/// The settings of an equation solver region. Expressions are stored as written (LaTeX or
/// plain text) and checked when the worksheet is calculated, like a formula's content.
/// </summary>
/// <param name="Equation">The equation, e.g. "x^2 - 2 = 0" or "\frac{w L^2}{8} = M"; without '=' it means expression = 0. A system has its equations separated by ';'.</param>
/// <param name="Variable">The unknown, e.g. "x"; a system's unknowns separated by ',', e.g. "x, y".</param>
/// <param name="ResultName">The variable the solution is stored in for the formulas below; null uses the unknown's name.</param>
/// <param name="Guess">The initial guess, with its unit, e.g. "1 m"; empty when not given. A system has one per unknown, separated by ';'.</param>
/// <param name="SecondGuess">The secant method's second starting point; empty to derive it from the guess.</param>
/// <param name="Lower">The lower bound; empty when not given.</param>
/// <param name="Upper">The upper bound; empty when not given.</param>
/// <param name="Tolerance">Relative accuracy: of the residual (against the size of the equation's sides) and of the step.</param>
public sealed partial record SolverData(
    string Equation,
    string Variable,
    string? ResultName,
    SolverMode Mode,
    SolverMethod Method,
    string Guess,
    string SecondGuess,
    string Lower,
    string Upper,
    double Tolerance,
    int MaxIterations)
{
    public const double DefaultTolerance = 1e-10;
    public const double MinTolerance = 1e-15;
    public const double MaxTolerance = 1e-2;
    public const int DefaultMaxIterations = 100;
    public const int MaxMaxIterations = 10_000;
    public const int MaxExpressionLength = 500;

    /// <summary>
    /// The unit the answer is shown in, written as after '=' in a formula (e.g. "yr", "kN*m");
    /// empty for the worksheet's default unit. It changes only how the answer is shown.
    /// </summary>
    public string DisplayUnit { get; init; } = string.Empty;

    /// <summary>Optimize: what is made smallest (or largest), a formula of the unknowns.</summary>
    public string Objective { get; init; } = string.Empty;

    /// <summary>Optimize: the objective is made largest rather than smallest.</summary>
    public bool Maximize { get; init; }

    /// <summary>Optimize: the conditions to meet, separated by ';', each with ≤, ≥, &lt;, &gt; or = (e.g. "U_M ≤ 1; t ≥ 8 mm").</summary>
    public string Constraints { get; init; } = string.Empty;

    /// <summary>
    /// Optimize: what each unknown may be, separated by ';' in the unknowns' order: empty for any value, "integer"
    /// for whole numbers, or values separated by ',' (e.g. "8 mm, 10 mm, 12 mm") for those only.
    /// </summary>
    public string Choices { get; init; } = string.Empty;

    /// <summary>A parameter defined above to solve again for a range of its values (a sweep); empty for none.</summary>
    public string SweepName { get; init; } = string.Empty;

    /// <summary>The sweep's first value, a formula with its unit.</summary>
    public string SweepFrom { get; init; } = string.Empty;

    /// <summary>The sweep's last value.</summary>
    public string SweepTo { get; init; } = string.Empty;

    /// <summary>How many equal steps the sweep takes (it solves at one more value than this).</summary>
    public int SweepSteps { get; init; } = DefaultSweepSteps;

    public const int DefaultSweepSteps = 10;
    public const int MaxSweepSteps = 200;

    /// <summary>Whether to show how much the answer changes with each input: solved again with each one 1 % larger.</summary>
    public bool Sensitivity { get; init; }

    /// <summary>Whether a sweep is asked for.</summary>
    [JsonIgnore]
    public bool HasSweep => SweepName.Trim().Length > 0;

    /// <summary>Optimize and best fit: the unknowns found, each under its own name.</summary>
    [JsonIgnore]
    public bool IsMultiple => IsSystem || Mode is SolverMode.Optimize or SolverMode.LeastSquares;

    /// <summary>The constraints, one per item.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> ConstraintList => Constraints.Trim().Length == 0 ? [] : SplitList(Constraints).Where(c => c.Length > 0).ToList();

    /// <summary>A per-unknown list (guesses, bounds, choices): empty, or one item per unknown.</summary>
    public IReadOnlyList<string> PerUnknown(string text) => text.Trim().Length == 0 ? [] : SplitList(text);

    /// <summary>Most combinations of discrete choices tried one by one.</summary>
    public const int MaxCombinations = 50_000;

    /// <summary>A numerical solve of x² = 2 from x = 1, ready to edit.</summary>
    public static SolverData Default { get; } = new("x^2=2", "x", null, SolverMode.Numerical, SolverMethod.Automatic, "1", string.Empty, string.Empty, string.Empty, DefaultTolerance, DefaultMaxIterations);

    /// <summary>Most unknowns a system may have.</summary>
    public const int MaxUnknowns = 20;

    /// <summary>The name the solution is stored in.</summary>
    public string StoredName => ResultName ?? Variable;

    /// <summary>The unknowns: one, or a system's.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Unknowns => Variable.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The equations of a system; a single equation otherwise.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Equations => SplitList(Equation);

    /// <summary>The initial guesses of a system; a single guess otherwise.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Guesses => SplitList(Guess);

    /// <summary>Several equations in several unknowns, each stored under its own name.</summary>
    [JsonIgnore]
    public bool IsSystem => Unknowns.Count > 1;

    /// <summary>Every name the solution is stored in.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> StoredNames => Mode is SolverMode.Optimize
        ? (ResultName is { } objective ? [.. Unknowns, objective] : Unknowns)
        : IsMultiple ? Unknowns : [StoredName];

    /// <summary>Splits at each ';' that is not inside brackets or escaped, as \; is a space in LaTeX.</summary>
    public static IReadOnlyList<string> SplitList(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\\':
                    i++;
                    break;
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    depth--;
                    break;
                case ';' when depth == 0:
                    parts.Add(text[start..i].Trim());
                    start = i + 1;
                    break;
            }
        }
        parts.Add(text[start..].Trim());
        return parts;
    }

    /// <summary>The problem with these settings, or null when they are valid.</summary>
    public string? Validate()
    {
        if (!Enum.IsDefined(Mode) || !Enum.IsDefined(Method))
            return "Unknown solver mode or method.";
        var unknowns = Unknowns;
        if (unknowns.Count == 0 || !unknowns.All(Identifier().IsMatch) || Variable.TrimEnd().EndsWith(','))
            return $"\"{Variable}\" is not a valid name for the unknown.";
        if (Mode is SolverMode.Optimize or SolverMode.LeastSquares)
        {
            if (unknowns.Count > MaxUnknowns)
                return $"At most {MaxUnknowns} unknowns.";
            if (unknowns.Distinct(StringComparer.Ordinal).Count() != unknowns.Count)
                return "An unknown appears more than once.";
            if (Mode == SolverMode.Optimize && Objective.Trim().Length == 0)
                return "Give the objective: what is to be made smallest or largest.";
            if (Mode == SolverMode.LeastSquares && ResultName is not null)
                return "Each unknown of a best fit is stored under its own name.";
            if (Mode == SolverMode.LeastSquares && Guesses.Count != unknowns.Count)
                return $"{unknowns.Count} unknowns need {unknowns.Count} initial guesses, separated by ';'.";
            foreach (var (text, what) in new[] { (Guess, "initial guesses"), (Lower, "lower bounds"), (Upper, "upper bounds"), (Choices, "choices") })
                if (PerUnknown(text).Count is var count && count != 0 && count != unknowns.Count)
                    return $"Give the {what} for each of the {unknowns.Count} unknowns, separated by ';' (empty where there is none).";
            if (ResultName is { } objective && unknowns.Contains(objective))
                return "The objective is stored under a name of its own, not an unknown's.";
        }
        else if (IsSystem)
        {
            if (unknowns.Count > MaxUnknowns)
                return $"A system may have at most {MaxUnknowns} unknowns.";
            if (unknowns.Distinct(StringComparer.Ordinal).Count() != unknowns.Count)
                return "An unknown appears more than once.";
            if (ResultName is not null)
                return "Each unknown of a system is stored under its own name.";
            if (Mode != SolverMode.Numerical)
                return "A system of equations is solved in Numerical mode.";
            if (Guesses.Count != unknowns.Count)
                return $"{unknowns.Count} unknowns need {unknowns.Count} initial guesses, separated by ';'.";
        }
        if (HasSweep)
        {
            if (!Identifier().IsMatch(SweepName.Trim()) || unknowns.Contains(SweepName.Trim()))
                return $"\"{SweepName}\" is not a parameter to sweep: give the name of a value defined above, not an unknown.";
            if (SweepFrom.Trim().Length == 0 || SweepTo.Trim().Length == 0)
                return "Give the first and last values of the sweep.";
            if (SweepSteps is < 1 or > MaxSweepSteps)
                return $"A sweep takes 1 to {MaxSweepSteps} steps.";
            if (SweepFrom.Length > MaxExpressionLength || SweepTo.Length > MaxExpressionLength)
                return $"Solver expressions are at most {MaxExpressionLength} characters.";
        }
        if (ResultName is not null && !Identifier().IsMatch(ResultName))
            return $"\"{ResultName}\" is not a valid name for the result.";
        if (!double.IsFinite(Tolerance) || Tolerance < MinTolerance || Tolerance > MaxTolerance)
            return $"The tolerance must be from {MinTolerance:G1} to {MaxTolerance:G1}.";
        if (MaxIterations is < 1 or > MaxMaxIterations)
            return $"The iteration limit must be from 1 to {MaxMaxIterations}.";
        string?[] texts = [Equation, Guess, SecondGuess, Lower, Upper, DisplayUnit, Objective, Choices];
        if (Constraints is null || Constraints.Length > 4 * MaxExpressionLength)
            return $"The constraints are at most {4 * MaxExpressionLength} characters.";
        if (texts.Any(t => t is null || t.Length > MaxExpressionLength))
            return $"Solver expressions are at most {MaxExpressionLength} characters.";
        return null;
    }

    /// <summary>The names used in files and page messages.</summary>
    public static string Name(SolverMode mode) => mode switch
    {
        SolverMode.Analytical => "analytical",
        SolverMode.RootSearch => "rootSearch",
        SolverMode.Optimize => "optimize",
        SolverMode.LeastSquares => "leastSquares",
        _ => "numerical",
    };

    public static string Name(SolverMethod method) => method switch
    {
        SolverMethod.Newton => "newton",
        SolverMethod.Secant => "secant",
        SolverMethod.Bisection => "bisection",
        SolverMethod.Brent => "brent",
        _ => "automatic",
    };

    public static SolverMode? ParseMode(string? name) => name switch
    {
        "analytical" => SolverMode.Analytical,
        null or "numerical" => SolverMode.Numerical,
        "rootSearch" => SolverMode.RootSearch,
        "optimize" => SolverMode.Optimize,
        "leastSquares" => SolverMode.LeastSquares,
        _ => null,
    };

    public static SolverMethod? ParseMethod(string? name) => name switch
    {
        null or "automatic" => SolverMethod.Automatic,
        "newton" => SolverMethod.Newton,
        "secant" => SolverMethod.Secant,
        "bisection" => SolverMethod.Bisection,
        "brent" => SolverMethod.Brent,
        _ => null,
    };

    /// <summary>
    /// Reads <c>{ equation, variable, resultName, mode, method, guess, secondGuess, lower, upper,
    /// tolerance, maxIterations, displayUnit }</c>; missing fields take their defaults. Throws
    /// <see cref="FormatException"/> for anything invalid.
    /// </summary>
    public static SolverData Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object)
            throw new FormatException("'solver' must be an object.");
        string? Text(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var mode = ParseMode(Text("mode")) ?? throw new FormatException($"Unknown solver mode '{Text("mode")}'.");
        var method = ParseMethod(Text("method")) ?? throw new FormatException($"Unknown solver method '{Text("method")}'.");
        var tolerance = e.TryGetProperty("tolerance", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : DefaultTolerance;
        var iterations = e.TryGetProperty("maxIterations", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var count) ? count : DefaultMaxIterations;
        var data = new SolverData(Text("equation") ?? string.Empty, Text("variable") ?? string.Empty, Text("resultName") is { Length: > 0 } result ? result : null,
            mode, method, Text("guess") ?? string.Empty, Text("secondGuess") ?? string.Empty, Text("lower") ?? string.Empty, Text("upper") ?? string.Empty,
            tolerance, iterations)
        {
            DisplayUnit = Text("displayUnit") ?? string.Empty,
            Objective = Text("objective") ?? string.Empty,
            Maximize = e.TryGetProperty("maximize", out var max) && max.ValueKind == JsonValueKind.True,
            Constraints = Text("constraints") ?? string.Empty,
            Choices = Text("choices") ?? string.Empty,
            SweepName = Text("sweepName") ?? string.Empty,
            SweepFrom = Text("sweepFrom") ?? string.Empty,
            SweepTo = Text("sweepTo") ?? string.Empty,
            SweepSteps = e.TryGetProperty("sweepSteps", out var sweepSteps) && sweepSteps.ValueKind == JsonValueKind.Number && sweepSteps.TryGetInt32(out var stepCount) ? stepCount : DefaultSweepSteps,
            Sensitivity = e.TryGetProperty("sensitivity", out var sensitivity) && sensitivity.ValueKind == JsonValueKind.True,
        };
        return data.Validate() is { } problem ? throw new FormatException(problem) : data;
    }

    [GeneratedRegex(@"^\p{L}[\p{L}\p{N}_]{0,63}$")]
    private static partial Regex Identifier();
}
