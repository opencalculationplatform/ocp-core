using OCP.Core.Diagnostics;
using OCP.Core.Units;

namespace OCP.Engine.Worksheet;

/// <summary>
/// The parameters of a component region as a line of the sheet: each expression is evaluated
/// where the component stands, so it can use the names defined above it and is calculated again
/// when one of them changes. <see cref="Stamp"/> changes when the plugin is reloaded or its
/// settings change, which makes the line new and calculated again too.
/// </summary>
/// <param name="Region">The region's id, for the host to keep its result by.</param>
/// <param name="Plugin">The plugin's id.</param>
/// <param name="Type">The component's type id.</param>
/// <param name="TypeVersion">The version of its parameters.</param>
/// <param name="Name">The name its value defines; null for none.</param>
/// <param name="Inputs">The expression parameters, in order.</param>
/// <param name="Choices">The other parameters (options and flags), by key.</param>
/// <param name="Stamp">Changes when the result could change without any input changing.</param>
public sealed record ComponentLine(
    string Region,
    string Plugin,
    string Type,
    int TypeVersion,
    string? Name,
    IReadOnlyList<ComponentLineInput> Inputs,
    IReadOnlyDictionary<string, string> Choices,
    string Stamp);

/// <summary>An expression parameter of a <see cref="ComponentLine"/>.</summary>
public sealed record ComponentLineInput(string Key, string Expression);

/// <summary>What a component is asked to calculate: its parameters, evaluated.</summary>
/// <param name="Values">Each expression parameter that evaluated to a number or quantity, in SI units.</param>
/// <param name="Choices">The other parameters.</param>
/// <param name="InputErrors">Each expression parameter that could not be evaluated, with why.</param>
public sealed record ComponentRequest(
    string Region,
    string Plugin,
    string Type,
    int TypeVersion,
    IReadOnlyDictionary<string, Quantity> Values,
    IReadOnlyDictionary<string, string> Choices,
    IReadOnlyDictionary<string, string> InputErrors)
{
    /// <summary>Each expression parameter as the user wrote it (<c>3 m</c>, <c>L_span</c>), by key; null when not known.</summary>
    public IReadOnlyDictionary<string, string>? Expressions { get; init; }
}

/// <summary>What a component calculated, as far as the worksheet is concerned.</summary>
/// <param name="Value">What the component's name is defined as; null defines it as unknown.</param>
/// <param name="Diagnostics">Errors and warnings to show on the region.</param>
public sealed record ComponentOutcome(Quantity? Value, IReadOnlyList<Diagnostic> Diagnostics)
{
    /// <summary>The host's full result (report, drawings), passed through untouched to whoever shows it.</summary>
    public object? Payload { get; init; }

    /// <summary>The component's plugin is not available: the region is shown as kept, not calculated.</summary>
    public bool Missing { get; init; }

    /// <summary>The calculation written out with its values formatted, for the page and for reports; null when there is none.</summary>
    public ComponentReport? Report { get; init; }
}

/// <summary>
/// A component's calculation as text, ready to show or print: the host formats every value, so
/// whoever shows it needs to know nothing about plugins or units.
/// </summary>
/// <param name="Title">What was calculated.</param>
/// <param name="Status">"passed", "failed", "calculated" or "error".</param>
/// <param name="Summary">One line, e.g. "Utilisation 0.923 — OK (Lateral-torsional buckling, 6.3.2.1(1))".</param>
/// <param name="Sections">The parts of the calculation.</param>
public sealed record ComponentReport(string Title, string Status, string Summary, IReadOnlyList<ComponentReportSection> Sections)
{
    /// <summary>The largest utilisation; null when nothing is checked.</summary>
    public double? Utilization { get; init; }

    /// <summary>The standards followed.</summary>
    public IReadOnlyList<string> Standards { get; init; } = [];

    /// <summary>Assumptions made.</summary>
    public IReadOnlyList<string> Assumptions { get; init; } = [];

    /// <summary>Things the user should look at.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>What the calculation does not cover.</summary>
    public IReadOnlyList<string> Limitations { get; init; } = [];

    /// <summary>Why the input could not be calculated.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>Drawings, as SVG text: show them as images (never inline), so nothing in them runs.</summary>
    public IReadOnlyList<ComponentVisualView> Visuals { get; init; } = [];
}

/// <summary>A titled part of a <see cref="ComponentReport"/>.</summary>
public sealed record ComponentReportSection(string Title, IReadOnlyList<ComponentReportLine> Lines);

/// <summary>
/// A line of a component report. <paramref name="Kind"/> is "text" (only <paramref name="Label"/>),
/// "value" (a given value), "step" (a calculated value with its formula) or "check".
/// </summary>
/// <param name="Value">The value with its unit, e.g. "355 MPa"; for a check, "action ≤ resistance".</param>
/// <param name="Source">The table or clause it comes from; null if none.</param>
public sealed record ComponentReportLine(string Kind, string Label, string Symbol, string Formula, string Value, string? Source)
{
    /// <summary>For a check: action over resistance.</summary>
    public double? Utilization { get; init; }

    /// <summary>For a check: whether it is met.</summary>
    public bool? Passed { get; init; }

    /// <summary>The formula as LaTeX, which the page draws as math (a fraction stacked); null shows <see cref="Formula"/> as text.</summary>
    public string? Latex { get; init; }
}

/// <summary>A drawing of a component.</summary>
public sealed record ComponentVisualView(string Title, string Svg);

/// <summary>Which of a component's parameters are expressions and which are not, with their defaults.</summary>
/// <param name="ExpressionKeys">Quantity and number parameters, in order.</param>
/// <param name="ChoiceKeys">Option and flag parameters.</param>
/// <param name="Defaults">Every parameter's value on a new component.</param>
public sealed record ComponentShape(IReadOnlyList<string> ExpressionKeys, IReadOnlyList<string> ChoiceKeys, IReadOnlyDictionary<string, string> Defaults);

/// <summary>
/// Calculates worksheet components for the engine. The engine knows nothing about plugins:
/// OCP's plugin runtime implements this.
/// </summary>
public interface IComponentHost
{
    /// <summary>The parameters of a component; null when its plugin is not available.</summary>
    ComponentShape? Shape(string plugin, string type);

    /// <summary>Changes whenever a component of the plugin could calculate differently with the same input.</summary>
    string Stamp(string plugin);

    /// <summary>Calculates. Must not throw: failures are diagnostics.</summary>
    ComponentOutcome Calculate(ComponentRequest request);
}
