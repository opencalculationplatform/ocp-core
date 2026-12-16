using OCP.Core.Units;

namespace OCP.Plugin.Abstractions;

/// <summary>Offers worksheet components: calculation blocks the user inserts into a worksheet.</summary>
public interface IWorksheetComponentProvider : IPluginContribution
{
    /// <summary>The components. Called once, when the plugin is enabled.</summary>
    IEnumerable<IWorksheetComponent> GetComponents();
}

/// <summary>
/// A calculation block on a worksheet, such as a steel beam check. The user fills in its
/// parameters (quantities may be expressions using the worksheet's names, e.g. <c>L_span</c>);
/// OCP evaluates them, calls <see cref="Calculate"/> whenever one changes, and shows the
/// report and drawings. A name given to the component defines <see cref="ComponentResult.Value"/>
/// for the formulas below it.
/// </summary>
/// <remarks>
/// <see cref="Calculate"/> must be a pure function of its input: no state between calls, no
/// user interface. It may run on a background thread.
/// </remarks>
public interface IWorksheetComponent
{
    /// <summary>What the component is and what it takes.</summary>
    ComponentDescriptor Descriptor { get; }

    /// <summary>Calculates with the given input.</summary>
    /// <param name="input">The parameters, already checked against <see cref="ComponentDescriptor.Parameters"/>.</param>
    /// <param name="cancellationToken">Cancelled when the result is no longer wanted.</param>
    ComponentResult Calculate(ComponentInput input, CancellationToken cancellationToken);
}

/// <summary>What a worksheet component is and what it takes.</summary>
/// <param name="TypeId">Its id, unique within the plugin, e.g. <c>steel-beam</c>. Saved in worksheets: never change it.</param>
/// <param name="Version">The version of its saved parameters, from 1. Raise it when parameters change meaning.</param>
/// <param name="DisplayName">Its name in menus, e.g. "Steel beam verification".</param>
/// <param name="Description">What it calculates, to which standard, and its scope.</param>
/// <param name="Category">A heading for menus, e.g. "Steel design".</param>
/// <param name="Parameters">Its inputs, in the order shown.</param>
public sealed record ComponentDescriptor(
    string TypeId,
    int Version,
    string DisplayName,
    string Description,
    string Category,
    IReadOnlyList<ComponentParameter> Parameters)
{
    /// <summary>The name the result is given on a new component, e.g. <c>U_beam</c>; null gives none.</summary>
    public string? DefaultName { get; init; }

    /// <summary>The standards it follows, e.g. "EN 1993-1-1:2005+A1:2014".</summary>
    public IReadOnlyList<string> Standards { get; init; } = [];
}

/// <summary>What kind of value a parameter takes.</summary>
public enum ParameterKind
{
    /// <summary>A quantity with the parameter's <see cref="ComponentParameter.Dimension"/>, written as an expression, e.g. <c>6 m</c> or <c>L/2</c>.</summary>
    Quantity,

    /// <summary>A plain number, written as an expression.</summary>
    Number,

    /// <summary>One of <see cref="ComponentParameter.Options"/>.</summary>
    Choice,

    /// <summary>Yes or no.</summary>
    Flag,
}

/// <summary>One of the values a <see cref="ParameterKind.Choice"/> parameter can take.</summary>
/// <param name="Value">What is saved, e.g. <c>S355</c>. Never change it once released.</param>
/// <param name="Label">What is shown, e.g. "S355 (EN 10025-2)".</param>
public sealed record ComponentOption(string Value, string Label);

/// <summary>An input of a worksheet component.</summary>
/// <param name="Key">Its id within the component, e.g. <c>span</c>. Saved in worksheets: never change it.</param>
/// <param name="Label">What it is, e.g. "Span".</param>
/// <param name="Group">The group it is shown in, e.g. "Geometry", "Material", "Loads", "Supports", "Design".</param>
/// <param name="Kind">What it takes.</param>
/// <param name="DefaultValue">Its value on a new component: an expression such as <c>6 m</c>, an option's value, or <c>true</c>/<c>false</c>.</param>
public sealed record ComponentParameter(string Key, string Label, string Group, ParameterKind Kind, string DefaultValue)
{
    /// <summary>Its symbol, e.g. "L"; null shows the label only.</summary>
    public string? Symbol { get; init; }

    /// <summary>The dimension a <see cref="ParameterKind.Quantity"/> must have.</summary>
    public Dimension Dimension { get; init; }

    /// <summary>The values of a <see cref="ParameterKind.Choice"/>.</summary>
    public IReadOnlyList<ComponentOption> Options { get; init; } = [];

    /// <summary>A hint shown with it, e.g. "Design value, positive in compression".</summary>
    public string? Description { get; init; }
}

/// <summary>The parameters of one calculation, checked by OCP against the descriptor.</summary>
/// <param name="Quantities">The values of <see cref="ParameterKind.Quantity"/> and <see cref="ParameterKind.Number"/> parameters, in SI units, by key.</param>
/// <param name="Choices">The values of <see cref="ParameterKind.Choice"/> and <see cref="ParameterKind.Flag"/> parameters, by key.</param>
/// <param name="Settings">The plugin's settings.</param>
public sealed record ComponentInput(
    IReadOnlyDictionary<string, Quantity> Quantities,
    IReadOnlyDictionary<string, string> Choices,
    IPluginSettings Settings)
{
    /// <summary>A quantity parameter's value in SI units.</summary>
    /// <exception cref="KeyNotFoundException">No such parameter.</exception>
    public double Si(string key) => Quantities[key].Magnitude;

    /// <summary>A choice parameter's value.</summary>
    /// <exception cref="KeyNotFoundException">No such parameter.</exception>
    public string Choice(string key) => Choices[key];

    /// <summary>A flag parameter's value.</summary>
    public bool Flag(string key) => Choices.TryGetValue(key, out var value) && value == "true";
}

/// <summary>How a component's checks came out.</summary>
public enum ComponentStatus
{
    /// <summary>Every check is met.</summary>
    Passed,

    /// <summary>At least one check is not met.</summary>
    Failed,

    /// <summary>The calculation ran but checks nothing (e.g. section properties only).</summary>
    Calculated,

    /// <summary>The input cannot be calculated; see <see cref="ComponentResult.Errors"/>.</summary>
    Error,
}

/// <summary>A drawing a component made, as SVG. OCP shows it as an image; scripts in it never run.</summary>
/// <param name="Title">E.g. "Bending moment diagram".</param>
/// <param name="Svg">A complete <c>&lt;svg&gt;</c> element with a <c>viewBox</c>, at most 1 MB.</param>
public sealed record ComponentVisual(string Title, string Svg);

/// <summary>What a component calculated.</summary>
/// <param name="Status">How the checks came out.</param>
/// <param name="Summary">One line for the component's header, e.g. "Utilisation 0.83 (lateral-torsional buckling)".</param>
/// <param name="Report">The calculation written out.</param>
public sealed record ComponentResult(ComponentStatus Status, string Summary, CalculationReport Report)
{
    /// <summary>The largest utilisation of the checks; null when nothing is checked.</summary>
    public double? Utilization { get; init; }

    /// <summary>What a name given to the component is defined as; null defines the utilisation, or nothing.</summary>
    public Quantity? Value { get; init; }

    /// <summary>Drawings, e.g. the cross-section and the bending moment diagram.</summary>
    public IReadOnlyList<ComponentVisual> Visuals { get; init; } = [];

    /// <summary>Why the input cannot be calculated, when <see cref="Status"/> is <see cref="ComponentStatus.Error"/>.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>A result for input that cannot be calculated.</summary>
    public static ComponentResult Failure(string title, params string[] errors) =>
        new(ComponentStatus.Error, errors.Length > 0 ? errors[0] : "Cannot be calculated", new CalculationReport(title, [])) { Errors = errors };
}
