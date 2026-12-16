using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OCP.Core.Documents;

/// <summary>How a series is traced.</summary>
public enum PlotTrace
{
    /// <summary>A line through the points.</summary>
    Line,

    /// <summary>A marker at each point.</summary>
    Points,

    /// <summary>A line and a marker at each point.</summary>
    LinePoints,

    /// <summary>Steps: level until the next point.</summary>
    Step,

    /// <summary>A stem from the axis to each point, with a marker.</summary>
    Stem,
}

/// <summary>The line's pattern.</summary>
public enum PlotDash
{
    Solid,
    Dashed,
    Dotted,
}

/// <summary>The shape drawn at a point.</summary>
public enum PlotMarker
{
    Circle,
    Square,
    Triangle,
    Diamond,
    Cross,
}

/// <summary>Where the legend goes.</summary>
public enum PlotLegend
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    None,
}

/// <summary>How one series is drawn, and on which y axis. The defaults draw it as before: a line, on the left axis.</summary>
/// <param name="Color">#RRGGBB, or null for the series' place in the palette.</param>
/// <param name="Width">Line width in pixels.</param>
/// <param name="RightAxis">Drawn against the second (right) y axis.</param>
/// <param name="MarkExtremes">Its largest and smallest values marked and written.</param>
/// <param name="Fill">The area between the series and the axis shaded in its colour.</param>
public sealed record PlotSeriesStyle(PlotTrace Trace = PlotTrace.Line, PlotDash Dash = PlotDash.Solid, string? Color = null, double Width = 1.8,
    PlotMarker Marker = PlotMarker.Circle, bool RightAxis = false, bool MarkExtremes = false, bool Fill = false)
{
    public static PlotSeriesStyle Default { get; } = new();
}

/// <summary>
/// An axis's settings, each optional: its limits and tick step as formulas (with units, e.g.
/// "0", "L", "50 kN"), the unit its values are shown in (e.g. "mm"), and a logarithmic scale.
/// </summary>
public sealed record PlotAxis(string? Min = null, string? Max = null, string? Step = null, string? Unit = null, bool Log = false)
{
    public bool IsDefault => Min is null && Max is null && Step is null && Unit is null && !Log;
}

/// <summary>A reference line across the plot at a value: a limit such as f_y or L/250, with an optional label.</summary>
/// <param name="Vertical">At an x value (else at a y value).</param>
/// <param name="Value">A formula, e.g. "f_y" or "L/2".</param>
/// <param name="RightAxis">A horizontal line at a value of the right axis.</param>
public sealed record PlotReference(bool Vertical, string Value, string? Label = null, bool RightAxis = false);

/// <summary>A marked point at formulas (x, y), e.g. the design point (N_Ed, M_Ed), with an optional label.</summary>
public sealed record PlotPoint(string X, string Y, string? Label = null);

/// <summary>A shaded area between series <paramref name="Series"/> and series <paramref name="To"/> (0-based), or the axis when null.</summary>
public sealed record PlotFill(int Series, int? To = null, string? Label = null);

/// <summary>
/// A plot's axes, reference lines, marked points, shaded areas and legend; for bar charts their
/// category names and layout. Null or default parts draw as before.
/// </summary>
public sealed record PlotOptions(PlotAxis? X = null, PlotAxis? Y = null, PlotAxis? Y2 = null, string? Y2Label = null,
    IReadOnlyList<PlotReference>? References = null, IReadOnlyList<PlotPoint>? Points = null, PlotLegend Legend = PlotLegend.TopLeft)
{
    public const int MaxReferences = 10;
    public const int MaxPoints = 20;
    public const int MaxFills = 6;

    public IReadOnlyList<PlotFill>? Fills { get; init; }

    /// <summary>Surfaces: the colour scale's limits, step and unit, as an axis's.</summary>
    public PlotAxis? Z { get; init; }

    /// <summary>Contour maps: how many contour lines (0 for about ten).</summary>
    public int ContourLevels { get; init; }

    /// <summary>3D surfaces: the angle the view is turned round the vertical, in degrees (null for 35).</summary>
    public double? Azimuth { get; init; }

    /// <summary>3D surfaces: the angle the view looks down from, in degrees (null for 30).</summary>
    public double? Elevation { get; init; }
    /// <summary>The band between the largest and smallest of the series at each x shaded (an envelope of load cases).</summary>
    public bool Envelope { get; init; }
    /// <summary>Bar charts: the names of the groups, separated by commas, in place of the x values.</summary>
    public string? Categories { get; init; }
    /// <summary>Bar charts: bars across rather than up.</summary>
    public bool HorizontalBars { get; init; }
    /// <summary>Bar charts: each bar's value written on it.</summary>
    public bool BarLabels { get; init; }

    public static PlotOptions Default { get; } = new();

    public bool IsDefault => (X?.IsDefault ?? true) && (Y?.IsDefault ?? true) && (Y2?.IsDefault ?? true) && Y2Label is null
        && (References?.Count ?? 0) == 0 && (Points?.Count ?? 0) == 0 && Legend == PlotLegend.TopLeft
        && (Fills?.Count ?? 0) == 0 && (Z?.IsDefault ?? true) && ContourLevels == 0 && Azimuth is null && Elevation is null && !Envelope && string.IsNullOrWhiteSpace(Categories) && !HorizontalBars && !BarLabels;
}

/// <summary>The JSON form of the plot's options and series styles: camelCase names and values, defaults left out.</summary>
public static partial class PlotJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    public static JsonElement? ToElement(PlotOptions? options) =>
        options is null || options.IsDefault ? null : JsonSerializer.SerializeToElement(options, Options);

    public static JsonElement? ToElement(PlotSeriesStyle? style) =>
        style is null || style == PlotSeriesStyle.Default ? null : JsonSerializer.SerializeToElement(style, Options);

    /// <exception cref="FormatException">It is not valid.</exception>
    public static T? From<T>(JsonElement? element) where T : class
    {
        if (element is not { } e || e.ValueKind == JsonValueKind.Null)
            return null;
        try
        {
            return e.Deserialize<T>(Options);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"The plot's options are not valid: {ex.Message}");
        }
    }

    /// <summary>A canonical text, for comparing definitions.</summary>
    public static string Key(PlotOptions? options) => ToElement(options)?.GetRawText() ?? string.Empty;

    public static string Key(PlotSeriesStyle? style) => ToElement(style)?.GetRawText() ?? string.Empty;

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    internal static partial Regex Color();
}
