using OCP.Core.Units;

namespace OCP.Plugin.Abstractions;

/// <summary>
/// A calculation written out the way an engineer checks it: what went in, each step with its
/// formula and source, each check with its utilisation, and what the calculation does not
/// cover. OCP shows it under a worksheet component and puts it in Word and PDF reports.
/// </summary>
/// <param name="Title">What was calculated, e.g. "Steel beam IPE 300 S355".</param>
/// <param name="Sections">The parts of the calculation, in order.</param>
public sealed record CalculationReport(string Title, IReadOnlyList<ReportSection> Sections)
{
    /// <summary>The standards followed, with their editions, e.g. "EN 1993-1-1:2005+A1:2014".</summary>
    public IReadOnlyList<string> Standards { get; init; } = [];

    /// <summary>What the calculation takes for granted, e.g. "Load applied at the shear centre".</summary>
    public IReadOnlyList<string> Assumptions { get; init; } = [];

    /// <summary>Things the user should look at, e.g. a National Annex value left at its recommended value.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>What the calculation does not check, e.g. "Web buckling under concentrated loads (EN 1993-1-5 §6)".</summary>
    public IReadOnlyList<string> Limitations { get; init; } = [];

    /// <summary>Every check in every section.</summary>
    public IEnumerable<ReportCheck> Checks => Sections.SelectMany(s => s.Items).OfType<ReportCheck>();
}

/// <summary>A titled part of a <see cref="CalculationReport"/>.</summary>
/// <param name="Title">E.g. "Material", "Cross-section classification", "Bending resistance".</param>
/// <param name="Items">Its content, in order.</param>
public sealed record ReportSection(string Title, IReadOnlyList<ReportItem> Items);

/// <summary>A value with the unit to show it in.</summary>
/// <param name="Value">The value, in SI units.</param>
/// <param name="Unit">The unit to show it in, e.g. "kN·m" written <c>kN*m</c>; null shows a plain number, or SI units.</param>
public readonly record struct ReportQuantity(Quantity Value, string? Unit)
{
    /// <summary>A plain number, e.g. a ratio.</summary>
    public static ReportQuantity Number(double value) => new(Quantity.Dimensionless(value), null);
}

/// <summary>Something in a <see cref="ReportSection"/>.</summary>
public abstract record ReportItem;

/// <summary>A sentence of explanation.</summary>
/// <param name="Text">The text.</param>
public sealed record ReportParagraph(string Text) : ReportItem;

/// <summary>A given value: an input, or a property looked up in a table.</summary>
/// <param name="Label">What it is, e.g. "Yield strength".</param>
/// <param name="Symbol">Its symbol, e.g. "f_y" (an underscore starts a subscript).</param>
/// <param name="Value">The value.</param>
/// <param name="Source">Where it comes from, e.g. "EN 1993-1-1 Table 3.1"; null for user input.</param>
public sealed record ReportValue(string Label, string Symbol, ReportQuantity Value, string? Source = null) : ReportItem;

/// <summary>A value calculated from others.</summary>
/// <param name="Label">What it is, e.g. "Plastic resistance".</param>
/// <param name="Symbol">Its symbol, e.g. "N_pl,Rd".</param>
/// <param name="Formula">The formula in symbols, e.g. "A·f_y/γ_M0".</param>
/// <param name="Result">The result.</param>
/// <param name="Clause">The clause and equation it follows, e.g. "EN 1993-1-1 6.2.3(2), Eq. (6.6)"; null if none.</param>
public sealed record ReportStep(string Label, string Symbol, string Formula, ReportQuantity Result, string? Clause = null) : ReportItem
{
    /// <summary>The formula with the numbers put in, e.g. "5381 mm² · 355 MPa / 1.00"; null if not given.</summary>
    public string? Substitution { get; init; }
}

/// <summary>A design check: an action against a resistance.</summary>
/// <param name="Label">What is checked, e.g. "Bending resistance".</param>
/// <param name="Clause">The clause, e.g. "EN 1993-1-1 6.2.5, Eq. (6.12)".</param>
/// <param name="Action">The design action, e.g. M_Ed.</param>
/// <param name="Resistance">The design resistance, e.g. M_c,Rd.</param>
/// <param name="Utilization">Action over resistance, or the left-hand side of an interaction formula.</param>
public sealed record ReportCheck(string Label, string Clause, ReportQuantity Action, ReportQuantity Resistance, double Utilization) : ReportItem
{
    /// <summary>Whether the check is met: <see cref="Utilization"/> at most 1.</summary>
    public bool Passed => Utilization <= 1.0;

    /// <summary>The symbols of the action and resistance, e.g. ("M_y,Ed", "M_c,Rd"); null shows none.</summary>
    public (string Action, string Resistance)? Symbols { get; init; }
}
