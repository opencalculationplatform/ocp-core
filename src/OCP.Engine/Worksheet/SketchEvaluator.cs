using System.Text;
using System.Text.RegularExpressions;
using OCP.Core.Diagnostics;
using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>A shape as the page draws it: its geometry in the sketch's unit and its text written out; or why it cannot be drawn.</summary>
public sealed record SketchPart(int Index, SketchShapeKind Kind, IReadOnlyDictionary<string, double> Values, string? Text, bool Accent, bool Filled, SketchSupport Support, string? Error);

/// <summary>What a sketch region draws.</summary>
public sealed record SketchResult(IReadOnlyList<SketchPart> Shapes, string Unit)
{
    /// <summary>Whether the grid and axes are drawn.</summary>
    public bool Grid { get; init; }
}

/// <summary>
/// A sketch evaluated: geometry in the sketch's unit, and the values its texts show kept in SI,
/// so a change of display units only writes the texts again.
/// </summary>
public sealed record RawSketch(IReadOnlyList<RawSketchShape> Shapes, string Unit)
{
    public bool Grid { get; init; }

    /// <summary>The sketch with its texts written in these units and number format.</summary>
    public SketchResult ToResult(UnitPreferences preferences, NumberFormat format) =>
        new(Shapes.Select(s => new SketchPart(s.Index, s.Shape.Kind, s.Values, s.Error is null ? s.Text(preferences, format, Unit) : null,
            s.Shape.Accent, s.Shape.Filled, s.Shape.Support, s.Error)).ToList(), Unit) { Grid = Grid };
}

/// <summary>One evaluated shape: its geometry, and its text in parts (text, or a value to write out).</summary>
public sealed record RawSketchShape(int Index, SketchShape Shape, IReadOnlyDictionary<string, double> Values, IReadOnlyList<object> TextParts, string? Error)
{
    internal string? Text(UnitPreferences preferences, NumberFormat format, string unit)
    {
        if (Shape.Kind == SketchShapeKind.Dimension && TextParts.Count == 0)
            return $"{NumberFormatter.Format(Length(), format)} {SketchEvaluator.Pretty(unit)}";   // its length
        if (TextParts.Count == 0)
            return Shape.Text;
        var text = new StringBuilder();
        foreach (var part in TextParts)
            text.Append(part switch
            {
                Quantity q => SketchEvaluator.Write(q, preferences, format),
                (Quantity q, Unit shown) => SketchEvaluator.Write(q, shown, format),
                _ => part.ToString(),
            });
        return text.ToString();
    }

    private double Length() =>
        Math.Sqrt(Math.Pow(Values["x2"] - Values["x1"], 2) + Math.Pow(Values["y2"] - Values["y1"], 2));
}

/// <summary>
/// Evaluates a sketch with the definitions above it: each geometry value is a formula (a plain
/// number in the sketch's unit, or a length), and each text may show values in braces, {w}.
/// A shape whose formulas cannot be evaluated is reported and left out; the others are drawn.
/// </summary>
public static partial class SketchEvaluator
{
    [GeneratedRegex(@"\{([^{}]+)\}")]
    private static partial Regex Placeholder();

    public static (RawSketch? Sketch, IReadOnlyList<Diagnostic> Diagnostics) Evaluate(SketchData sketch, IScope scope)
    {
        if (ExpressionEngine.ParseUnit(sketch.Unit) is not { } unit || unit.Dimension != Dimensions.Length || unit.Offset != 0)
            return (null, [new Diagnostic(DiagnosticCode.InvalidArgument, $"The sketch's unit \"{sketch.Unit}\" is not a length, such as m or mm.", default)]);
        var diagnostics = new List<Diagnostic>();
        // Geometry first, each shape once: a linked value needs the shape it follows, wherever it is.
        var geometry = new (Dictionary<string, double> Values, string? Error)?[sketch.Shapes.Count];
        var busy = new bool[sketch.Shapes.Count];
        (Dictionary<string, double> Values, string? Error) Geometry(int i)
        {
            if (geometry[i] is { } done)
                return done;
            var shape = sketch.Shapes[i];
            if (busy[i])
                return (new(StringComparer.Ordinal), $"{Name(shape.Kind)} {i + 1} follows itself through other shapes");
            busy[i] = true;
            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            string? error = null;
            foreach (var parameter in SketchData.Parameters(shape.Kind))
            {
                if (parameter == "offset")
                {
                    values[parameter] = Number(shape.Value(parameter), scope) ?? 0;   // pixels, not geometry
                    continue;
                }
                if (shape.Links?.GetValueOrDefault(parameter) is { } link)
                {
                    var followed = Geometry(link.Shape);
                    if (followed.Error is not null)
                    {
                        error = $"{Name(shape.Kind)} {i + 1}, {parameter}: it follows {Name(sketch.Shapes[link.Shape].Kind).ToLowerInvariant()} {link.Shape + 1}, which cannot be drawn";
                        break;
                    }
                    values[parameter] = link.ValueIn(followed.Values);
                    continue;
                }
                var (value, problem) = Coordinate(shape.Value(parameter), unit, scope);
                if (problem is not null)
                {
                    error = $"{Name(shape.Kind)} {i + 1}, {parameter}: {problem}";
                    break;
                }
                values[parameter] = value;
            }
            busy[i] = false;
            geometry[i] = (values, error);
            return (values, error);
        }

        var shapes = new List<RawSketchShape>();
        for (var i = 0; i < sketch.Shapes.Count; i++)
        {
            var shape = sketch.Shapes[i];
            var (values, error) = Geometry(i);
            var parts = new List<object>();
            if (error is null && shape.Text is { Length: > 0 } text && shape.Kind is SketchShapeKind.Text or SketchShapeKind.Dimension)
                error = TextParts(text, scope, parts) is { } problem ? $"{Name(shape.Kind)} {i + 1}: {problem}" : null;
            if (error is not null)
                diagnostics.Add(new Diagnostic(DiagnosticCode.InvalidArgument, error, default));
            shapes.Add(new RawSketchShape(i, shape, values, parts, error));
        }
        return (new RawSketch(shapes, sketch.Unit) { Grid = sketch.Grid }, diagnostics);
    }

    private static string Name(SketchShapeKind kind) => kind switch
    {
        SketchShapeKind.Rectangle => "Rectangle",
        _ => kind.ToString(),
    };

    // A geometry value in the sketch's unit: a number as it is, a length converted.
    private static (double Value, string? Problem) Coordinate(string text, Unit unit, IScope scope)
    {
        if (Value(text, scope) is not (ScalarValue { Quantity: var q }, null) result)
            return (0, Value(text, scope).Problem ?? "it must be a single value");
        if (q.Dimension.IsDimensionless)
            return (q.Magnitude, null);
        if (q.Dimension != Dimensions.Length)
            return (0, $"it must be a length or a number, but is in {UnitFormatter.PreferredUnit(q.Dimension).Symbol}");
        return (q.Magnitude / unit.Scale, null);
    }

    private static double? Number(string text, IScope scope) =>
        Value(text, scope) is (ScalarValue { Quantity: { Dimension.IsDimensionless: true } q }, null) ? q.Magnitude : null;

    private static (Value? Value, string? Problem) Value(string text, IScope scope)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (null, "it is empty");
        var translation = LatexTranslator.Translate(text);
        if (translation.Text is not { } engcal)
            return (null, translation.Error!.Message);
        var parsed = Parser.ParseExpression(engcal);
        if (parsed.Node is not { } node)
            return (null, parsed.Error!.Message);
        var result = Evaluator.Evaluate(node, scope);
        return result.Result is { } value ? (value, null) : (null, result.Diagnostics[0].Message);
    }

    // "{w} on {L|m}" → ["", w's value, " on ", (L's value, m)]: text as written, values to write
    // out later, in the worksheet's units or, after a |, in the unit asked for.
    private static string? TextParts(string text, IScope scope, List<object> parts)
    {
        var at = 0;
        foreach (Match match in Placeholder().Matches(text))
        {
            parts.Add(text[at..match.Index]);
            var inside = match.Groups[1].Value;
            var bar = inside.LastIndexOf('|');
            var expression = bar < 0 ? inside : inside[..bar];
            Unit? shown = null;
            if (bar >= 0 && ExpressionEngine.ParseUnit(inside[(bar + 1)..].Trim()) is not { } asked)
                return $"\"{inside[(bar + 1)..].Trim()}\" in {{{inside}}} is not a unit";
            else if (bar >= 0)
                shown = ExpressionEngine.ParseUnit(inside[(bar + 1)..].Trim());
            var (value, problem) = Value(expression, scope);
            switch (value)
            {
                case ScalarValue scalar when shown is not null:
                    if (scalar.Quantity.Dimension != shown.Dimension)
                        return $"{{{inside}}}: {expression.Trim()} is not in {shown.Symbol}";
                    parts.Add((scalar.Quantity, shown));
                    break;
                case ScalarValue scalar:
                    parts.Add(scalar.Quantity);
                    break;
                case TextValue words:
                    parts.Add(words.Text);
                    break;
                default:
                    return $"{{{match.Groups[1].Value}}} {problem ?? "is not a single value"}";
            }
            at = match.Index + match.Length;
        }
        parts.Add(text[at..]);
        return null;
    }

    /// <summary>A value as a label shows it: 120 kN/m, in the worksheet's units and number format.</summary>
    public static string Write(Quantity value, UnitPreferences preferences, NumberFormat format)
    {
        if (value.Dimension.IsDimensionless)
            return NumberFormatter.Format(value.Magnitude, format);
        var unit = preferences.PreferredUnit(value.Dimension);
        return $"{NumberFormatter.Format(value.In(unit), format)} {Pretty(unit.Symbol)}";
    }

    /// <summary>A value as a label shows it in the unit asked for: {L|m} → 6 m.</summary>
    public static string Write(Quantity value, Unit unit, NumberFormat format) =>
        $"{NumberFormatter.Format(value.In(unit), format)} {Pretty(unit.Symbol)}";

    /// <summary>A unit as printed: kN·m, mm².</summary>
    public static string Pretty(string symbol) => symbol
        .Replace("*", "·", StringComparison.Ordinal)
        .Replace("^2", "²", StringComparison.Ordinal).Replace("^3", "³", StringComparison.Ordinal).Replace("^4", "⁴", StringComparison.Ordinal)
        .Replace("^-1", "⁻¹", StringComparison.Ordinal);
}
