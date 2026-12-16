using System.Text.RegularExpressions;

namespace OCP.Core.Documents;

public enum PlotMode
{
    /// <summary>Each series is an expression in <see cref="PlotData.Variable"/>, sampled from From to To.</summary>
    Function,

    /// <summary><see cref="PlotData.XData"/> is a vector, and each series a vector of the same length.</summary>
    Data,

    /// <summary>Each series is a curve (x(t), y(t)): <see cref="PlotSeries.X"/> and its expression, both in the variable, sampled from From to To.</summary>
    Parametric,

    /// <summary>
    /// A surface z(x, y): the first series is a formula of two variables, <see cref="PlotData.Variable"/> from From to To
    /// and <see cref="PlotData.Variable2"/> from From2 to To2, sampled on a grid; drawn as a contour map or in 3D.
    /// </summary>
    Surface,
}

/// <summary>How a plot is drawn.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<PlotStyle>))]
public enum PlotStyle
{
    /// <summary>Axes with ticks and a grid, a line per series.</summary>
    Chart,

    /// <summary>
    /// An engineering diagram: a baseline over the range with the area to the curve filled and
    /// its extremes and end values written on it, as shear, moment and deflection diagrams are.
    /// </summary>
    Diagram,

    /// <summary>Bars (columns), a group for each x value or category, one bar per series.</summary>
    Bars,

    /// <summary>A polar plot: x the angle (radians, or degrees with the x axis in deg), y the radius.</summary>
    Polar,

    /// <summary>Surfaces: a colour map of z over x and y, with contour lines and a colour scale.</summary>
    Contour,

    /// <summary>Surfaces: a shaded mesh in 3D, turned by dragging.</summary>
    Surface,
}

/// <summary>The names plot styles have in files and messages.</summary>
public static class PlotStyles
{
    public static string Name(PlotStyle style) => style switch
    {
        PlotStyle.Diagram => "diagram",
        PlotStyle.Bars => "bars",
        PlotStyle.Polar => "polar",
        PlotStyle.Contour => "contour",
        PlotStyle.Surface => "surface",
        _ => "chart",
    };

    /// <summary>The style of a name; null for none known.</summary>
    public static PlotStyle? Parse(string? name) => name switch
    {
        null or "" or "chart" => PlotStyle.Chart,
        "diagram" => PlotStyle.Diagram,
        "bars" => PlotStyle.Bars,
        "polar" => PlotStyle.Polar,
        "contour" => PlotStyle.Contour,
        "surface" => PlotStyle.Surface,
        _ => null,
    };
}

/// <param name="Expression">A formula, as LaTeX or plain text (e.g. "x^2", "M(x)" or a vector name).</param>
/// <param name="Label">The legend entry; null shows the expression.</param>
public sealed record PlotSeries(string Expression, string? Label = null)
{
    /// <summary>Parametric plots: x as a formula of the variable (the expression is y).</summary>
    public string? X { get; init; }

    /// <summary>How it is drawn; null for a line in its palette colour on the left axis.</summary>
    public PlotSeriesStyle? Style { get; init; }
}

/// <summary>
/// What a plot region shows. Its expressions are evaluated with the definitions above the
/// plot, so it updates whenever they change. Expressions are stored as written and checked
/// only when evaluated, like a formula region's content.
/// </summary>
/// <param name="Variable">Function plots: the name each series is a function of, e.g. "x".</param>
/// <param name="From">Function plots: the first value of the variable, e.g. "0" or "0 m".</param>
/// <param name="To">Function plots: the last value, e.g. "L".</param>
/// <param name="Samples">Function plots: how many points each series is evaluated at.</param>
/// <param name="XData">Data plots: the vector of x values, e.g. a named table or a matrix.</param>
public sealed partial record PlotData(
    PlotMode Mode,
    string Variable,
    string From,
    string To,
    int Samples,
    string XData,
    IReadOnlyList<PlotSeries> Series,
    string? Title = null,
    string? XLabel = null,
    string? YLabel = null)
{
    public const int MinSamples = 2;
    public const int MaxSamples = 1000;
    public const int DefaultSamples = 101;
    public const int MaxSeries = 6;
    public const int MaxExpressionLength = 500;
    public const int MaxLabelLength = 100;

    /// <summary>Drawn as a chart or as a diagram.</summary>
    public PlotStyle Style { get; init; }

    /// <summary>Diagrams: positive values drawn below the baseline (sagging moments, deflections).</summary>
    public bool PositiveBelow { get; init; }

    /// <summary>Axes, reference lines, marked points and the legend; null for the defaults.</summary>
    public PlotOptions? Options { get; init; }

    /// <summary>Surface plots: the second variable (along y), e.g. "y".</summary>
    public string? Variable2 { get; init; }

    /// <summary>Surface plots: the second variable's first value.</summary>
    public string? From2 { get; init; }

    /// <summary>Surface plots: the second variable's last value.</summary>
    public string? To2 { get; init; }

    /// <summary>Surface plots: how many values of the second variable (the first has <see cref="Samples"/>).</summary>
    public int Samples2 { get; init; } = DefaultSurfaceSamples;

    public const int DefaultSurfaceSamples = 41;
    public const int MaxSurfaceSamples = 200;

    /// <summary>
    /// Whether exports draw it as a picture: a diagram, or a chart using what a Word chart cannot
    /// show (parametric curves, series styles, axis settings, reference lines, marked points).
    /// </summary>
    public bool NeedsPicture => Style != PlotStyle.Chart || Mode is PlotMode.Parametric or PlotMode.Surface
        || !(Options?.IsDefault ?? true) || Series.Any(s => s.Style is not null && s.Style != PlotSeriesStyle.Default);

    /// <summary>A function plot of x² from 0 to 1, ready to edit.</summary>
    public static PlotData Default { get; } = new(PlotMode.Function, "x", "0", "1", DefaultSamples, string.Empty, [new PlotSeries("x^2")]);

    /// <summary>The problem with this plot definition, or null when it is valid.</summary>
    public string? Validate()
    {
        if (!Enum.IsDefined(Mode))
            return "Unknown plot mode.";
        if (Series.Count is < 1 or > MaxSeries)
            return $"A plot has 1 to {MaxSeries} series.";
        if (Samples is < MinSamples or > MaxSamples)
            return $"A plot is evaluated at {MinSamples} to {MaxSamples} points.";
        if (Mode == PlotMode.Parametric && Series.Any(s => string.IsNullOrWhiteSpace(s.X)))
            return "Each series of a parametric plot needs its x formula.";
        if (Mode == PlotMode.Surface)
        {
            if (Variable2 is null || !Identifier().IsMatch(Variable2) || Variable2 == Variable)
                return "A surface needs a second variable, with a name of its own.";
            if (string.IsNullOrWhiteSpace(From2) || string.IsNullOrWhiteSpace(To2))
                return "A surface needs the range of its second variable.";
            if (Samples > MaxSurfaceSamples || Samples2 is < MinSamples or > MaxSurfaceSamples)
                return $"A surface is evaluated at {MinSamples} to {MaxSurfaceSamples} values of each variable.";
        }
        if (Mode != PlotMode.Data && !Identifier().IsMatch(Variable))
            return $"\"{Variable}\" is not a valid variable name for the plot.";
        var o = Options ?? PlotOptions.Default;
        if (o.References is { Count: > PlotOptions.MaxReferences })
            return $"A plot has at most {PlotOptions.MaxReferences} reference lines.";
        if (o.Points is { Count: > PlotOptions.MaxPoints })
            return $"A plot marks at most {PlotOptions.MaxPoints} points.";
        if (!Enum.IsDefined(o.Legend))
            return "Unknown legend position.";
        if (o.Fills is { Count: > PlotOptions.MaxFills })
            return $"A plot has at most {PlotOptions.MaxFills} shaded areas.";
        if ((o.Fills ?? []).Any(f => f is null || f.Series < 0 || f.Series >= Series.Count || f.To is { } to && (to < 0 || to >= Series.Count || to == f.Series)))
            return "A shaded area is between two different series of the plot, or a series and the axis.";
        if (o.Categories is { Length: > 1000 })
            return "A plot's category names are at most 1000 characters.";
        foreach (var style in Series.Select(s => s.Style).OfType<PlotSeriesStyle>())
        {
            if (!Enum.IsDefined(style.Trace) || !Enum.IsDefined(style.Dash) || !Enum.IsDefined(style.Marker))
                return "Unknown series style.";
            if (style.Color is not null && !PlotJson.Color().IsMatch(style.Color))
                return "A series colour is #RRGGBB.";
            if (style.Width is < 0.5 or > 8 || double.IsNaN(style.Width))
                return "A series' line width is 0.5 to 8 pixels.";
        }
        if (o.ContourLevels is < 0 or > 40)
            return "A contour map has up to 40 contour lines.";
        if (o.Azimuth is { } az && !double.IsFinite(az) || o.Elevation is { } el && (!double.IsFinite(el) || el is < -90 or > 90))
            return "A 3D view's angles are finite, its elevation −90° to 90°.";
        PlotAxis[] axes = [o.X ?? new(), o.Y ?? new(), o.Y2 ?? new(), o.Z ?? new()];
        string?[] expressions = [Variable, From, To, XData, Variable2, From2, To2, .. Series.Select(s => s.Expression), .. Series.Select(s => s.X),
            .. axes.SelectMany(a => new[] { a.Min, a.Max, a.Step, a.Unit }),
            .. (o.References ?? []).Select(r => r?.Value), .. (o.Points ?? []).SelectMany(p => new[] { p?.X, p?.Y })];
        if ((o.References ?? []).Any(r => r is null || string.IsNullOrWhiteSpace(r.Value)) || (o.Points ?? []).Any(p => p is null || string.IsNullOrWhiteSpace(p.X) || string.IsNullOrWhiteSpace(p.Y)))
            return "A reference line needs its value, and a marked point its x and y.";
        if (expressions.Any(e => e is { Length: > MaxExpressionLength }) || new[] { Variable, From, To, XData }.Any(e => e is null) || Series.Any(s => s.Expression is null))
            return $"Plot expressions are at most {MaxExpressionLength} characters.";
        string?[] labels = [Title, XLabel, YLabel, o.Y2Label, .. (o.Fills ?? []).Select(f => f?.Label), .. Series.Select(s => s.Label), .. (o.References ?? []).Select(r => r.Label), .. (o.Points ?? []).Select(p => p.Label)];
        if (labels.Any(l => l is { Length: > MaxLabelLength }))
            return $"Plot titles and labels are at most {MaxLabelLength} characters.";
        return null;
    }

    public bool Equals(PlotData? other) => other is not null && Variable2 == other.Variable2 && From2 == other.From2 && To2 == other.To2 && Samples2 == other.Samples2 && SameAs(other);

    private bool SameAs(PlotData? other) =>
        other is not null && Mode == other.Mode && Variable == other.Variable && From == other.From && To == other.To
        && Samples == other.Samples && XData == other.XData && Series.SequenceEqual(other.Series)
        && Title == other.Title && XLabel == other.XLabel && YLabel == other.YLabel
        && Style == other.Style && PositiveBelow == other.PositiveBelow && PlotJson.Key(Options) == PlotJson.Key(other.Options);

    public override int GetHashCode() => HashCode.Combine(Mode, Variable, From, To, Samples, XData, Series.Count);

    [GeneratedRegex(@"^\p{L}[\p{L}\p{N}_]{0,63}$")]
    private static partial Regex Identifier();
}
