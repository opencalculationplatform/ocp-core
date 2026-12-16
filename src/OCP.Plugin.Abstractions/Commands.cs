namespace OCP.Plugin.Abstractions;

/// <summary>Offers commands, shown on the ribbon's Plugins tab under the plugin's name.</summary>
public interface ICommandProvider : IPluginContribution
{
    /// <summary>The commands. Called once, when the plugin is enabled.</summary>
    IEnumerable<PluginCommand> GetCommands();
}

/// <summary>A command a plugin adds to the ribbon.</summary>
/// <param name="Id">Its id within the plugin, e.g. <c>insert-steel-beam</c>.</param>
/// <param name="Label">The button's text, e.g. "Steel beam".</param>
/// <param name="Description">Its tooltip.</param>
/// <param name="Group">The ribbon group it goes in, e.g. "Steel design".</param>
/// <param name="Execute">What it does, on OCP's user interface thread. Keep it short; exceptions are caught and logged.</param>
public sealed record PluginCommand(string Id, string Label, string Description, string Group, Func<ICommandContext, CancellationToken, ValueTask> Execute)
{
    /// <summary>A Segoe Fluent Icons glyph for the button, e.g. ""; null shows the default.</summary>
    public string? Glyph { get; init; }

    /// <summary>
    /// A drawing for the button (API 1.2), shown instead of <see cref="Glyph"/>; null for none.
    /// OCP draws it in the ribbon's colours, so every plugin's icons look alike.
    /// </summary>
    public PluginIcon? Icon { get; init; }

    /// <summary>
    /// The ribbon tab the command's group goes on (API 1.3), e.g. "Structure": OCP makes the tab,
    /// shared by every plugin that names it, and puts the plugin's library there too. Null puts
    /// it on the Plugins tab. A name of one of OCP's own tabs (Math, Format, …) is not used.
    /// </summary>
    public string? Tab { get; init; }

    /// <summary>The longest a tab's name may be.</summary>
    public const int MaxTabLength = 24;
}

/// <summary>How a part of an icon is drawn; OCP picks the colours.</summary>
public enum IconStyle
{
    /// <summary>A line in the ink colour (open or closed).</summary>
    Line,

    /// <summary>A closed shape filled lightly, outlined in ink: a section, a plate.</summary>
    Shape,

    /// <summary>A shape filled with ink: a support, a bolt head.</summary>
    Solid,

    /// <summary>A line in the accent colour: loads, diagrams, what the command is about.</summary>
    Accent,

    /// <summary>A shape filled with the accent colour: arrowheads.</summary>
    AccentSolid,
}

/// <summary>A part of an icon: path data as in SVG and WPF (M, L, H, V, C, Q, A, Z), on the icon's 32 × 32 grid.</summary>
/// <param name="Data">E.g. <c>M 4 22 H 28</c>.</param>
/// <param name="Style">How it is drawn.</param>
public sealed record IconPath(string Data, IconStyle Style = IconStyle.Line);

/// <summary>
/// A ribbon icon drawn from paths on a 32 × 32 grid (API 1.2): drawn at 32 and 16 pixels, lines
/// about 1.6 units wide, in OCP's ink and accent colours.
/// </summary>
public sealed partial record PluginIcon(IReadOnlyList<IconPath> Paths)
{
    /// <summary>The most paths an icon may have.</summary>
    public const int MaxPaths = 32;

    /// <summary>The longest a path's data may be, in characters.</summary>
    public const int MaxData = 4000;

    /// <summary>An icon of these parts.</summary>
    public static PluginIcon Of(params IconPath[] paths) => new(paths);

    [System.Text.RegularExpressions.GeneratedRegex(@"^[MmLlHhVvCcQqSsTtAaZz0-9 ,.\-eE]+$")]
    private static partial System.Text.RegularExpressions.Regex PathData();

    /// <summary>A problem that keeps OCP from drawing it; null when it can.</summary>
    public string? Validate() =>
        Paths.Count is 0 or > MaxPaths ? $"an icon has 1 to {MaxPaths} paths"
        : Paths.FirstOrDefault(p => string.IsNullOrWhiteSpace(p.Data) || p.Data.Length > MaxData || !PathData().IsMatch(p.Data)) is { } bad
            ? $"the path \"{bad.Data[..Math.Min(bad.Data.Length, 30)]}\" is not path data (M, L, H, V, C, Q, S, T, A, Z and numbers, at most {MaxData} characters)"
        : null;
}

/// <summary>What a command can do in the current worksheet.</summary>
public interface ICommandContext
{
    /// <summary>Whether a worksheet is open to insert into.</summary>
    bool HasWorksheet { get; }

    /// <summary>Inserts one of this plugin's components where the user is working.</summary>
    /// <param name="typeId">The component's <see cref="ComponentDescriptor.TypeId"/>.</param>
    /// <param name="values">Parameter values that differ from the defaults, by key; null keeps the defaults.</param>
    void InsertComponent(string typeId, IReadOnlyDictionary<string, string>? values = null);

    /// <summary>Writes one of this plugin's generated sections where the user is working (API 1.1).</summary>
    /// <param name="typeId">The generator's <see cref="GeneratorDescriptor.TypeId"/>.</param>
    /// <param name="values">Input values (LaTeX) that differ from the defaults, by key; null keeps the defaults.</param>
    void InsertSection(string typeId, IReadOnlyDictionary<string, string>? values = null);

    /// <summary>Inserts one of this plugin's templates.</summary>
    /// <param name="templateId">The template's <see cref="WorksheetTemplate.Id"/>.</param>
    void InsertTemplate(string templateId);

    /// <summary>Shows a message to the user.</summary>
    void ShowMessage(string title, string message);
}

/// <summary>Offers worksheet templates: ready-made sets of text, formulas and components.</summary>
public interface ITemplateProvider : IPluginContribution
{
    /// <summary>The templates. Called once, when the plugin is enabled.</summary>
    IEnumerable<WorksheetTemplate> GetTemplates();
}

/// <summary>A ready-made part of a worksheet.</summary>
/// <param name="Id">Its id within the plugin.</param>
/// <param name="Name">Its name in menus, e.g. "Simply supported beam".</param>
/// <param name="Description">What it sets up.</param>
/// <param name="Category">A heading for menus.</param>
/// <param name="Regions">What it inserts, top to bottom.</param>
public sealed record WorksheetTemplate(string Id, string Name, string Description, string Category, IReadOnlyList<TemplateRegion> Regions);

/// <summary>Something a template inserts.</summary>
public abstract record TemplateRegion;

/// <summary>A text region.</summary>
/// <param name="Text">Its text.</param>
public sealed record TemplateText(string Text) : TemplateRegion;

/// <summary>A formula, in the LaTeX the formula editor writes, e.g. <c>L\coloneq 6\,\mathrm{m}</c>.</summary>
/// <param name="Latex">The formula.</param>
public sealed record TemplateFormula(string Latex) : TemplateRegion;

/// <summary>One of the plugin's generated sections (API 1.1).</summary>
/// <param name="TypeId">The generator's type id.</param>
/// <param name="Values">Input values in LaTeX that differ from the defaults, e.g. <c>L_{beam}</c>; null keeps them.</param>
public sealed record TemplateSection(string TypeId, IReadOnlyDictionary<string, string>? Values = null) : TemplateRegion;

/// <summary>One of the plugin's components.</summary>
/// <param name="TypeId">The component's type id.</param>
/// <param name="Values">Parameter values that differ from the defaults; null keeps them.</param>
/// <param name="Name">The name its result is given; null uses the component's default.</param>
public sealed record TemplateComponent(string TypeId, IReadOnlyDictionary<string, string>? Values = null, string? Name = null) : TemplateRegion;
