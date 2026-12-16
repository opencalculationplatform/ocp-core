using OCP.Core.Units;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.SDK;

/// <summary>
/// Writes a <see cref="CalculationReport"/> step by step, in the order the calculation goes.
/// Values are given in SI units with the unit to show them in.
/// </summary>
/// <example>
/// <code>
/// var report = new ReportWriter("Tension member")
///     .Standard("EN 1993-1-1:2005+A1:2014")
///     .Section("Resistance")
///     .Step("Plastic resistance", "N_pl,Rd", "A·f_y/γ_M0", npl, "kN", "6.2.3(2)a, Eq. (6.6)")
///     .Check("Tension", "6.2.3(1), Eq. (6.5)", ned, npl, "kN");
/// var result = report.Result();
/// </code>
/// </example>
public sealed class ReportWriter(string title)
{
    private readonly List<ReportSection> _sections = [];
    private readonly List<string> _standards = [];
    private readonly List<string> _assumptions = [];
    private readonly List<string> _warnings = [];
    private readonly List<string> _limitations = [];
    private string? _sectionTitle;
    private List<ReportItem> _items = [];

    /// <summary>The checks written so far.</summary>
    public IEnumerable<ReportCheck> Checks => _sections.SelectMany(s => s.Items).Concat(_items).OfType<ReportCheck>();

    /// <summary>Adds a standard followed, with its edition.</summary>
    public ReportWriter Standard(string standard)
    {
        if (!_standards.Contains(standard))
            _standards.Add(standard);
        return this;
    }

    /// <summary>Adds an assumption.</summary>
    public ReportWriter Assume(string assumption)
    {
        _assumptions.Add(assumption);
        return this;
    }

    /// <summary>Adds a warning for the user.</summary>
    public ReportWriter Warn(string warning)
    {
        if (!_warnings.Contains(warning))
            _warnings.Add(warning);
        return this;
    }

    /// <summary>Adds something the calculation does not cover.</summary>
    public ReportWriter Limit(string limitation)
    {
        if (!_limitations.Contains(limitation))
            _limitations.Add(limitation);
        return this;
    }

    /// <summary>Starts a new section; what follows goes into it.</summary>
    public ReportWriter Section(string sectionTitle)
    {
        Close();
        _sectionTitle = sectionTitle;
        return this;
    }

    /// <summary>Adds a sentence.</summary>
    public ReportWriter Text(string text) => Add(new ReportParagraph(text));

    /// <summary>Adds a given value in <paramref name="unit"/>.</summary>
    public ReportWriter Value(string label, string symbol, double si, Dimension dimension, string? unit, string? source = null) =>
        Add(new ReportValue(label, symbol, new ReportQuantity(new Quantity(si, dimension), unit), source));

    /// <summary>Adds a given value.</summary>
    public ReportWriter Value(string label, string symbol, Quantity value, string? unit, string? source = null) =>
        Add(new ReportValue(label, symbol, new ReportQuantity(value, unit), source));

    /// <summary>Adds a given plain number.</summary>
    public ReportWriter Number(string label, string symbol, double value, string? source = null) =>
        Add(new ReportValue(label, symbol, ReportQuantity.Number(value), source));

    /// <summary>Adds a calculated value.</summary>
    public ReportWriter Step(string label, string symbol, string formula, Quantity result, string? unit, string? clause = null, string? substitution = null) =>
        Add(new ReportStep(label, symbol, formula, new ReportQuantity(result, unit), clause) { Substitution = substitution });

    /// <summary>Adds a calculated plain number.</summary>
    public ReportWriter Step(string label, string symbol, string formula, double result, string? clause = null, string? substitution = null) =>
        Add(new ReportStep(label, symbol, formula, ReportQuantity.Number(result), clause) { Substitution = substitution });

    /// <summary>Adds a check of <paramref name="action"/> against <paramref name="resistance"/>: utilisation |action| / resistance.</summary>
    public ReportWriter Check(string label, string clause, Quantity action, Quantity resistance, string? unit, (string Action, string Resistance)? symbols = null)
    {
        var utilization = resistance.Magnitude > 0 ? Math.Abs(action.Magnitude) / resistance.Magnitude : double.PositiveInfinity;
        return Add(new ReportCheck(label, clause, new ReportQuantity(action, unit), new ReportQuantity(resistance, unit), utilization) { Symbols = symbols });
    }

    /// <summary>Adds an interaction check whose utilisation is the left-hand side of a formula ≤ 1.</summary>
    public ReportWriter Interaction(string label, string clause, double utilization) =>
        Add(new ReportCheck(label, clause, ReportQuantity.Number(utilization), ReportQuantity.Number(1), utilization));

    /// <summary>The report as written.</summary>
    public CalculationReport Build()
    {
        Close();
        return new CalculationReport(title, _sections.ToList())
        {
            Standards = _standards.ToList(),
            Assumptions = _assumptions.ToList(),
            Warnings = _warnings.ToList(),
            Limitations = _limitations.ToList(),
        };
    }

    /// <summary>
    /// The component result: passed when every check is met, failed otherwise, calculated when
    /// there are no checks. The summary names the governing check.
    /// </summary>
    public ComponentResult Result(IReadOnlyList<ComponentVisual>? visuals = null, Quantity? value = null)
    {
        var report = Build();
        var checks = report.Checks.ToList();
        if (checks.Count == 0)
            return new ComponentResult(ComponentStatus.Calculated, title, report) { Visuals = visuals ?? [], Value = value };
        var governing = checks.MaxBy(c => c.Utilization)!;
        var status = checks.All(c => c.Passed) ? ComponentStatus.Passed : ComponentStatus.Failed;
        var summary = $"Utilisation {governing.Utilization:0.000} — {(status == ComponentStatus.Passed ? "OK" : "NOT OK")} ({governing.Label}, {governing.Clause})";
        return new ComponentResult(status, summary, report) { Utilization = governing.Utilization, Visuals = visuals ?? [], Value = value };
    }

    private ReportWriter Add(ReportItem item)
    {
        _items.Add(item);
        return this;
    }

    private void Close()
    {
        if (_items.Count > 0)
            _sections.Add(new ReportSection(_sectionTitle ?? title, _items));
        _items = [];
    }
}
