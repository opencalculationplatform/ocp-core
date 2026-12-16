using System.Text.RegularExpressions;

namespace OCP.Core.Documents;

/// <summary>The shapes a sketch can hold.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<SketchShapeKind>))]
public enum SketchShapeKind
{
    Line,
    Rectangle,
    Circle,
    Arrow,
    Support,
    Dimension,
    Text,
    Triangle,
}

/// <summary>The supports a sketch draws.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<SketchSupport>))]
public enum SketchSupport
{
    /// <summary>A triangle: held in place, free to rotate.</summary>
    Pin,

    /// <summary>A triangle on a line: free to slide.</summary>
    Roller,

    /// <summary>A hatched wall: held and kept from rotating.</summary>
    Fixed,
}

/// <summary>
/// One shape of a sketch. Its geometry is formulas (<see cref="Values"/>, by parameter): a plain
/// number is in the sketch's unit, and a formula may use any name defined above the sketch,
/// so the shape follows the calculation (a beam <c>L</c> long, a load at <c>L/2</c>).
/// </summary>
/// <param name="Kind">What it is.</param>
/// <param name="Values">Its geometry, by parameter (see <see cref="SketchData.Parameters"/>), as LaTeX or plain text.</param>
public sealed record SketchShape(SketchShapeKind Kind, IReadOnlyDictionary<string, string> Values)
{
    /// <summary>For text and dimension labels: what it says. <c>{w}</c> shows the value of w, e.g. "120 kN/m"; a dimension with no text shows its length.</summary>
    public string? Text { get; init; }

    /// <summary>Drawn in the accent colour (loads, what the sketch is about) rather than ink.</summary>
    public bool Accent { get; init; }

    /// <summary>Rectangles, circles and triangles: filled lightly.</summary>
    public bool Filled { get; init; }

    /// <summary>Supports: which.</summary>
    public SketchSupport Support { get; init; }

    /// <summary>
    /// Parameters that follow a point of another shape, as snapped to: the end of a dimension
    /// on a rectangle's corner moves with the corner. Null when none; a linked parameter's
    /// formula is only what it was when linked, kept for readers that know no links.
    /// </summary>
    public IReadOnlyDictionary<string, SketchLink>? Links { get; init; }

    /// <summary>The formula of a parameter; "0" when it has none.</summary>
    public string Value(string parameter) => Values.TryGetValue(parameter, out var value) && !string.IsNullOrWhiteSpace(value) ? value : "0";
}

/// <summary>
/// A parameter that follows another shape: <paramref name="Of"/> of shape <paramref name="Shape"/>
/// (0-based), one of its parameters (<c>x</c>, <c>y1</c>, ...), a far corner of a rectangle
/// (<c>x+w</c>, <c>y+h</c>) or the middle of a line (<c>(x1+x2)/2</c>, <c>(y1+y2)/2</c>).
/// </summary>
public sealed record SketchLink(int Shape, string Of)
{
    /// <summary>The points a shape of this kind can be followed by.</summary>
    public static IEnumerable<string> Points(SketchShapeKind kind) =>
        SketchData.Parameters(kind).Where(p => p != "offset").Concat(kind switch
        {
            SketchShapeKind.Rectangle => ["x+w", "y+h"],
            SketchShapeKind.Line or SketchShapeKind.Arrow or SketchShapeKind.Dimension => ["(x1+x2)/2", "(y1+y2)/2"],
            _ => [],
        });

    /// <summary>The value followed, from the shape's evaluated parameters.</summary>
    public double ValueIn(IReadOnlyDictionary<string, double> values) => Of switch
    {
        "x+w" => values["x"] + values["w"],
        "y+h" => values["y"] + values["h"],
        "(x1+x2)/2" => (values["x1"] + values["x2"]) / 2,
        "(y1+y2)/2" => (values["y1"] + values["y2"]) / 2,
        _ => values[Of],
    };
}

/// <summary>
/// A sketch region: shapes whose geometry and labels are formulas evaluated with the definitions
/// above it, drawn to fit the region and redrawn whenever those change.
/// </summary>
/// <param name="Shapes">The shapes, drawn in this order.</param>
/// <param name="Unit">The unit of plain numbers in the geometry, e.g. "m" or "mm".</param>
public sealed partial record SketchData(IReadOnlyList<SketchShape> Shapes, string Unit = "m")
{
    /// <summary>Whether a grid in round steps of the unit, with the axes through the origin, is drawn behind the shapes.</summary>
    public bool Grid { get; init; }

    public const int MaxShapes = 200;
    public const int MaxExpressionLength = 500;
    public const int MaxTextLength = 200;

    /// <summary>A sketch with nothing in it yet.</summary>
    public static SketchData Empty { get; } = new([]);

    /// <summary>The geometry each kind of shape has: points (x, y), sizes and, for dimensions, the offset of the line in pixels.</summary>
    public static IReadOnlyList<string> Parameters(SketchShapeKind kind) => kind switch
    {
        SketchShapeKind.Line or SketchShapeKind.Arrow => ["x1", "y1", "x2", "y2"],
        SketchShapeKind.Dimension => ["x1", "y1", "x2", "y2", "offset"],
        SketchShapeKind.Rectangle => ["x", "y", "w", "h"],
        SketchShapeKind.Circle => ["x", "y", "r"],
        SketchShapeKind.Triangle => ["x1", "y1", "x2", "y2", "x3", "y3"],
        _ => ["x", "y"],
    };

    [GeneratedRegex(@"^[\p{L}µ°][\p{L}\p{N}µ°]*(\^-?\d+)?([*/][\p{L}µ°][\p{L}\p{N}µ°]*(\^-?\d+)?)*$")]
    private static partial Regex UnitText();

    /// <summary>The problem with this sketch, or null when it is valid.</summary>
    public string? Validate()
    {
        if (Shapes.Count > MaxShapes)
            return $"A sketch has at most {MaxShapes} shapes.";
        if (!UnitText().IsMatch(Unit) || Unit.Length > 20)
            return $"\"{Unit}\" is not a unit for a sketch.";
        foreach (var shape in Shapes)
        {
            if (!Enum.IsDefined(shape.Kind) || !Enum.IsDefined(shape.Support))
                return "A sketch has a shape of an unknown kind.";
            var parameters = Parameters(shape.Kind);
            if (shape.Values.Keys.Any(k => !parameters.Contains(k)))
                return $"A {shape.Kind.ToString().ToLowerInvariant()} has a value it does not take.";
            if (shape.Values.Values.Any(v => v.Length > MaxExpressionLength))
                return $"A sketch value is at most {MaxExpressionLength} characters.";
            if (shape.Text is { Length: > MaxTextLength })
                return $"A sketch text is at most {MaxTextLength} characters.";
            foreach (var (parameter, link) in shape.Links ?? new Dictionary<string, SketchLink>())
            {
                if (parameter == "offset" || !parameters.Contains(parameter))
                    return $"A {shape.Kind.ToString().ToLowerInvariant()} has a link for a value it does not take.";
                if (link.Shape < 0 || link.Shape >= Shapes.Count || !SketchLink.Points(Shapes[link.Shape].Kind).Contains(link.Of))
                    return "A sketch value is linked to a point that is not there.";
            }
        }
        return null;
    }
}
