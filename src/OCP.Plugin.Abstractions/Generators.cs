using OCP.Core.Units;

namespace OCP.Plugin.Abstractions;

/// <summary>
/// Offers worksheet generators (plugin API 1.1): calculations a plugin writes into the worksheet
/// as ordinary OCP content — headings, text, formulas, drawings, tables — inside a section the
/// user can fold. Nothing on the page belongs to the plugin: the formulas are OCP formulas, the
/// names they define can be used below, and the content stays readable without the plugin.
/// </summary>
public interface IWorksheetGeneratorProvider : IPluginContribution
{
    /// <summary>The generators. Called once, when the plugin is enabled.</summary>
    IEnumerable<IWorksheetGenerator> GetGenerators();
}

/// <summary>
/// Writes a calculation into the worksheet. OCP writes the inputs as formulas the user edits
/// (<c>L ≔ 6 m</c>); whenever one of their values changes, OCP calls <see cref="Generate"/> with
/// the new values and replaces what it wrote before. Write the steps as formulas OCP evaluates
/// (<c>M_{c,Rd} ≔ W_{pl,y}·f_y/γ_{M0} =</c>) so that every value stays live; use the input
/// values only to decide what to write (which clauses apply, which table row).
/// </summary>
public interface IWorksheetGenerator
{
    /// <summary>What it writes and the inputs it takes.</summary>
    GeneratorDescriptor Descriptor { get; }

    /// <summary>The content for these input values. Must be a pure function of them and the settings.</summary>
    GeneratedSection Generate(GeneratorInput input, CancellationToken cancellationToken);
}

/// <summary>What a generator writes, and its inputs.</summary>
/// <param name="TypeId">Its id within the plugin, e.g. <c>steel-beam</c>. Saved in worksheets: never change it.</param>
/// <param name="Version">The version of its inputs, from 1.</param>
/// <param name="DisplayName">Its name in menus and on the section, e.g. "Steel beam".</param>
/// <param name="Description">What it calculates, to which standard.</param>
/// <param name="Category">A heading for menus.</param>
/// <param name="Inputs">The inputs, in the order written.</param>
public sealed record GeneratorDescriptor(string TypeId, int Version, string DisplayName, string Description, string Category, IReadOnlyList<GeneratorInputDefinition> Inputs)
{
    /// <summary>The standards it follows.</summary>
    public IReadOnlyList<string> Standards { get; init; } = [];
}

/// <summary>What kind of value an input takes.</summary>
public enum GeneratorInputKind
{
    /// <summary>A quantity of <see cref="GeneratorInputDefinition.Dimension"/>, e.g. <c>6 m</c>.</summary>
    Quantity,

    /// <summary>A plain number.</summary>
    Number,

    /// <summary>A text, e.g. a section's name <c>"IPE 300"</c>; one of <see cref="GeneratorInputDefinition.Options"/> when given.</summary>
    Text,
}

/// <summary>An input, written by OCP as a formula <c>Name ≔ value</c> the user edits.</summary>
/// <param name="Key">Its id, e.g. <c>span</c>. Saved in worksheets: never change it.</param>
/// <param name="Name">The name the formula defines, in LaTeX as the editor writes it, e.g. <c>L</c> or <c>g_{k}</c>. Steps refer to it by this name.</param>
/// <param name="Label">What it is, written beside it, e.g. "Span".</param>
/// <param name="Kind">What it takes.</param>
/// <param name="DefaultLatex">The value on a new section, in LaTeX: <c>6\,\mathrm{m}</c>, <c>1.5</c>, or <c>\text{"IPE 300"}</c>.</param>
public sealed record GeneratorInputDefinition(string Key, string Name, string Label, GeneratorInputKind Kind, string DefaultLatex)
{
    /// <summary>The dimension of a quantity input.</summary>
    public Dimension Dimension { get; init; }

    /// <summary>The texts a text input accepts; empty for any text.</summary>
    public IReadOnlyList<string> Options { get; init; } = [];

    /// <summary>A hint, e.g. "Design value, positive in compression".</summary>
    public string? Description { get; init; }
}

/// <summary>The inputs' current values, checked by OCP against their definitions.</summary>
/// <param name="Quantities">Quantity and number inputs in SI units, by key.</param>
/// <param name="Texts">Text inputs, by key.</param>
/// <param name="Settings">The plugin's settings.</param>
public sealed record GeneratorInput(IReadOnlyDictionary<string, Quantity> Quantities, IReadOnlyDictionary<string, string> Texts, IPluginSettings Settings)
{
    /// <summary>A quantity input's value in SI units.</summary>
    public double Si(string key) => Quantities[key].Magnitude;

    /// <summary>A text input's value.</summary>
    public string Text(string key) => Texts[key];
}

/// <summary>What a generator writes: items laid out top to bottom, across pages as needed.</summary>
/// <param name="Title">Shown on the section's bar, e.g. "Steel beam IPE 300, S355".</param>
/// <param name="Items">The content.</param>
public sealed record GeneratedSection(string Title, IReadOnlyList<SheetItem> Items)
{
    /// <summary>Why the inputs cannot be used; OCP shows them and writes nothing else.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>A section for inputs that cannot be used.</summary>
    public static GeneratedSection Failure(string title, params string[] errors) => new(title, []) { Errors = errors };
}

/// <summary>Something a generator writes.</summary>
public abstract record SheetItem;

/// <summary>A heading.</summary>
public sealed record SheetHeading(string Text) : SheetItem;

/// <summary>A paragraph of text.</summary>
public sealed record SheetText(string Text) : SheetItem
{
    /// <summary>Shown in red, e.g. a check that is not met.</summary>
    public bool Emphasis { get; init; }
}

/// <summary>
/// An OCP formula in the LaTeX the editor writes: a definition (<c>N_{pl,Rd}\coloneq\frac{A\cdot f_{y}}{\gamma_{M0}}=</c>,
/// ending in <c>=</c> to show its value, or <c>=\mathrm{kN}</c> to show it in a unit), or an evaluation.
/// </summary>
/// <param name="Latex">The formula.</param>
public sealed record SheetFormula(string Latex) : SheetItem
{
    /// <summary>A short note beside it, e.g. its clause "EN 1993-1-1 6.2.3, Eq. (6.6)" or the source of a value.</summary>
    public string? Note { get; init; }
}

/// <summary>A drawing as SVG; shown as a picture (nothing in it runs).</summary>
/// <param name="Title">A caption.</param>
/// <param name="Svg">A complete <c>&lt;svg&gt;</c> with width and height, at most 1 MB.</param>
public sealed record SheetImage(string Title, string Svg) : SheetItem;

/// <summary>
/// A sketch (API 1.4): OCP's own drawing, whose geometry and texts are formulas evaluated with the
/// definitions above it, so it follows the section's inputs (a beam <c>L</c> long, a load at
/// <c>a_{P}</c>) and the user can open it in the sketch editor.
/// </summary>
/// <param name="Sketch">Its shapes and unit.</param>
/// <param name="Width">Its width in pixels (DIP); OCP keeps it within the page.</param>
/// <param name="Height">Its height in pixels (DIP).</param>
public sealed record SheetSketch(OCP.Core.Documents.SketchData Sketch, double Width = 480, double Height = 200) : SheetItem;

/// <summary>
/// A plot (API 1.5): OCP's own chart or diagram (<see cref="OCP.Core.Documents.PlotData.Style"/>)
/// of formulas evaluated with the definitions above it, e.g. a moment diagram of <c>M(x)</c>
/// from 0 to <c>L</c>, so it follows the section's inputs.
/// </summary>
/// <param name="Plot">What it draws and how.</param>
public sealed record SheetPlot(OCP.Core.Documents.PlotData Plot) : SheetItem;

/// <summary>A table of text cells.</summary>
/// <param name="Cells">Rows of cells.</param>
/// <param name="Header">The first row holds column titles.</param>
public sealed record SheetTable(IReadOnlyList<IReadOnlyList<string>> Cells, bool Header) : SheetItem;

/// <summary>A group: a section inside the section, which the user can fold on its own.</summary>
/// <param name="Title">Its title.</param>
/// <param name="Items">Its content.</param>
public sealed record SheetGroup(string Title, IReadOnlyList<SheetItem> Items) : SheetItem
{
    /// <summary>Folded when written.</summary>
    public bool Collapsed { get; init; }
}
