using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Solving;

namespace OCP.Engine.Reports;

/// <summary>A solver's outcome as shown on the worksheet and in reports.</summary>
/// <param name="Solved">True only for a converged, verified solution.</param>
/// <param name="Status">A stable code for styling, e.g. "converged" or "noConvergence".</param>
/// <param name="StatusText">The status in words, e.g. "Converged" or "Did not converge".</param>
/// <param name="ResultLatex">The solution as LaTeX, e.g. <c>L=6\,\mathrm{m}</c>; null when there is none to show.</param>
/// <param name="Residual">The residual in words, with its unit; null when there is none.</param>
public sealed record SolverView(
    bool Solved,
    string Status,
    string StatusText,
    string? ResultLatex,
    string? Method,
    int Iterations,
    string? Residual,
    string Message,
    IReadOnlyList<string> Notes)
{
    /// <summary>Optimization: each constraint at the optimum.</summary>
    public IReadOnlyList<SolverCheckView> Checks { get; init; } = [];

    /// <summary>Each equation's two sides at the solution.</summary>
    public IReadOnlyList<SolverCheckView> EquationChecks { get; init; } = [];

    /// <summary>For each input, how much each answer changes when it is 1 % larger, in words.</summary>
    public IReadOnlyList<string> Sensitivity { get; init; } = [];

    /// <summary>The same as numbers, for the page's bars: per input, each answer's % change.</summary>
    public IReadOnlyList<SolverSensitivityView> SensitivityBars { get; init; } = [];

    /// <summary>The sweep, when one was asked for.</summary>
    public SolverSweepView? Sweep { get; init; }
}

/// <summary>A sweep for the page: the table's heads and rows as text, and the numbers for its chart in the units shown.</summary>
public sealed record SolverSweepView(IReadOnlyList<string> Heads, IReadOnlyList<IReadOnlyList<string>> Rows,
    string Name, string Unit, IReadOnlyList<string> Columns, IReadOnlyList<string> Units, IReadOnlyList<double> X, IReadOnlyList<IReadOnlyList<double>> Y);

/// <summary>An input's sensitivity: each answer's name and its % change (null where it could not be found) when the input is 1 % larger.</summary>
public sealed record SolverSensitivityView(string Input, IReadOnlyList<string> Answers, IReadOnlyList<double?> Changes);

/// <summary>A constraint at the optimum: as written (LaTeX), its two sides' values in words, and how it stands.</summary>
/// <param name="Values">E.g. "250 MPa ≤ 250 MPa".</param>
/// <param name="Status">"met", "active" (met with nothing to spare) or "failed".</param>
public sealed record SolverCheckView(string Latex, string Values, string Status);

public static class SolverFormatting
{
    public static SolverView Format(SolverData data, SolverReport report, UnitPreferences preferences, NumberFormat format)
    {
        var name = NameLatex(data.StoredName);
        var notes = report.Notes.ToList();
        // The unit asked for, when it fits the answer; otherwise the default, and a note.
        var shownIn = data.DisplayUnit.Length == 0 ? null : ExpressionEngine.ParseUnit(data.DisplayUnit);
        if (data.DisplayUnit.Length > 0 && shownIn is null)
            notes.Add($"\"{data.DisplayUnit}\" is not a unit; the answer is shown in the default unit.");
        else if (shownIn is not null && report.Roots.Count > 0 && report.Roots.All(r => r.Dimension != shownIn.Dimension))
        {
            notes.Add($"The answer is in {preferences.PreferredUnit(report.Roots[0].Dimension).Symbol} and cannot be shown in {shownIn.Symbol}.");
            shownIn = null;
        }
        string? result = null;
        if (report.Solved)
        {
            var values = report.Roots.Select(r => Quantity(r, shownIn?.Dimension == r.Dimension ? shownIn : preferences.PreferredUnit(r.Dimension), format)).ToList();
            result = data.IsMultiple
                ? string.Join(@",\quad ", data.Unknowns.Select((n, i) => $"{NameLatex(n)}={values[i]}"))
                : values.Count == 1
                ? $"{name}={values[0]}"
                : $@"{name}=\begin{{bmatrix}}{string.Join(@"\\", values)}\end{{bmatrix}}";
        }
        else if (report.Complex is var (re, im))
        {
            var unit = preferences.PreferredUnit(re.Dimension);
            var unitLatex = unit.Symbol.Length == 0 ? "" : $@"\,{LatexFormatter.Unit(unit.Symbol)}";
            result = $@"{name}=\left({LatexFormatter.Number(re.In(unit), format)}\pm{LatexFormatter.Number(im.In(unit), format)}\,i\right){unitLatex}";
        }

        string? residual = null;
        if (report.Solved && double.IsFinite(report.Residual))
        {
            // Against a side of 0 (x³ − 2x − 5 = 0), the relative residual is always 1 and says
            // nothing: only lhs − rhs is shown then.
            var againstZero = report.Residual >= 0.999 && report.ResidualQuantity is not null;
            residual = againstZero ? null : $"relative {NumberFormatter.Format(report.Residual, format)}";
            if (report.ResidualQuantity is { } absolute)
            {
                var unit = preferences.PreferredUnit(absolute.Dimension);
                var difference = $"lhs − rhs = {NumberFormatter.Format(absolute.In(unit), format)}{(unit.Symbol.Length == 0 ? "" : " " + Pretty(unit.Symbol))}";
                residual = residual is null ? difference : $"{residual} ({difference})";
            }
        }
        // An optimization shows its objective after the unknowns, and how each constraint stands.
        if (report.Objective is { } objective && result is not null)
        {
            var objectiveName = data.ResultName is { } named ? NameLatex(named) : @"\mathrm{objective}";
            result += $@"\quad\Rightarrow\quad {objectiveName}={Quantity(objective, preferences.PreferredUnit(objective.Dimension), format)}";
        }
        if (data.Mode is SolverMode.Optimize && report.Solved)
            residual = "every constraint met" + (report.Residual > 0 ? $" (largest relative violation {NumberFormatter.Format(report.Residual, format)})" : "");
        string Side(Quantity q)
        {
            var unit = preferences.PreferredUnit(q.Dimension);
            return $"{NumberFormatter.Format(q.In(unit), format)}{(unit.Symbol.Length == 0 ? "" : " " + Pretty(unit.Symbol))}";
        }
        var checks = report.Checks.Select(c =>
            new SolverCheckView(c.Text, $"{Side(c.Left)} {c.Relation} {Side(c.Right)}", !c.Satisfied ? "failed" : c.Active ? "active" : "met")).ToList();
        var equationChecks = report.EquationChecks.Select(c =>
            new SolverCheckView(c.Text, $"{Side(c.Left)} = {Side(c.Right)}", c.Satisfied ? "met" : "failed")).ToList();
        var names = data.IsMultiple ? data.Unknowns.ToList() : [data.StoredName];
        if (report.Objective is not null)
            names.Add(data.ResultName ?? "objective");
        var sensitivity = report.Sensitivities.Select(s =>
            $"{s.Input} 1 % larger: " + string.Join(", ", s.Changes.Select((c, i) =>
                $"{(i < names.Count ? names[i] : "?")} {(c is { } v ? (v >= 0 ? "+" : "−") + NumberFormatter.Format(Math.Abs(v), format) + " %" : "—")}"))).ToList();
        var bars = report.Sensitivities.Select(s =>
            new SolverSensitivityView(s.Input, s.Changes.Select((_, i) => i < names.Count ? names[i] : "?").ToList(), s.Changes)).ToList();
        if (report.SweepProblem is { } sweepProblem)
            notes.Add($"Sweep: {sweepProblem}");
        return new SolverView(report.Solved, Code(report.Status), StatusText(report), result, report.Method, report.Iterations, residual, report.Message, notes)
        {
            Checks = checks,
            EquationChecks = equationChecks,
            Sensitivity = sensitivity,
            SensitivityBars = bars,
            Sweep = report.Sweep is { } sweep ? SweepView(sweep, preferences, format) : null,
        };
    }

    // A sweep as a table and as numbers for its chart, each column in its display unit.
    private static SolverSweepView SweepView(SolverSweep sweep, UnitPreferences preferences, NumberFormat format)
    {
        var xUnit = preferences.PreferredUnit(sweep.Values[0].Dimension);
        var first = sweep.Results.FirstOrDefault(r => r is not null);
        var units = sweep.Columns.Select((_, i) => first is null ? null : preferences.PreferredUnit(first[i].Dimension)).ToList();
        string Head(string name, Unit? unit) => unit is null || unit.Symbol.Length == 0 ? name : $"{name} ({Pretty(unit.Symbol)})";
        var columns = sweep.Columns.Select((name, i) =>
            sweep.Results.Select(r => r is null || units[i] is not { } u ? double.NaN : r[i].In(u)).ToList()).ToList();
        var x = sweep.Values.Select(v => v.In(xUnit)).ToList();
        var rows = x.Select((v, k) => (IReadOnlyList<string>)[NumberFormatter.Format(v, format),
            .. columns.Select(c => double.IsNaN(c[k]) ? "—" : NumberFormatter.Format(c[k], format))]).ToList();
        return new SolverSweepView([Head(sweep.Name, xUnit), .. sweep.Columns.Select((n, i) => Head(n, units[i]))], rows,
            sweep.Name, xUnit.Symbol, sweep.Columns, units.Select(u => u?.Symbol ?? string.Empty).ToList(), x, columns);
    }

    // A unit as printed: kN·m, mm².
    private static string Pretty(string symbol) => symbol.Replace("*", "·").Replace("^2", "²").Replace("^3", "³").Replace("^4", "⁴").Replace("^-1", "⁻¹");

    /// <summary>A validated name as LaTeX: M_Ed becomes M_{Ed}. Names hold only letters, digits and '_'.</summary>
    public static string NameLatex(string name) => OCP.Core.Formatting.Names.Latex(name);

    private static string Quantity(Quantity q, Unit unit, NumberFormat format) => LatexFormatter.Quantity(q.In(unit), unit.Symbol, format);

    private static string Code(SolveStatus status)
    {
        var text = status.ToString();
        return char.ToLowerInvariant(text[0]) + text[1..];
    }

    private static string StatusText(SolverReport report) => report.Status switch
    {
        SolveStatus.Converged when report.Iterations == 0 && report.Method?.StartsWith("Closed form", StringComparison.Ordinal) == true => "Solved",
        SolveStatus.Converged => "Converged",
        SolveStatus.NoConvergence => "Did not converge",
        SolveStatus.InvalidGuess => "Invalid initial guess",
        SolveStatus.InvalidInterval => "Invalid interval",
        SolveStatus.DivisionByZero => "Division by zero",
        SolveStatus.SingularDerivative => "Zero derivative",
        SolveStatus.LeftBounds => "Left the bounds",
        SolveStatus.EvaluationFailed => "Evaluation failed",
        SolveStatus.InvalidInput => "Invalid input",
        SolveStatus.InvalidUnits => "Invalid units",
        SolveStatus.Unsupported => "Not supported",
        SolveStatus.NoRealSolution => "No real solution",
        SolveStatus.NoSolution => "No solution",
        SolveStatus.InfiniteSolutions => "Infinitely many solutions",
        SolveStatus.NoRootFound => "No root found",
        SolveStatus.VerificationFailed => "Substitution check failed",
        _ => report.Status.ToString(),
    };
}
