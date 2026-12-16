using System.Text.Json;

namespace OCP.Core.Documents;

/// <summary>A sketch shape as JSON: in the file, and between the host and the worksheet page.</summary>
public sealed record SketchShapeDto(string? Kind, Dictionary<string, string>? Values, string? Text = null, bool? Accent = null, bool? Filled = null, string? Support = null, Dictionary<string, SketchLinkDto>? Links = null);

/// <summary>A linked value as JSON: <c>{ "shape": 0, "of": "x+w" }</c>.</summary>
public sealed record SketchLinkDto(int Shape, string? Of);

/// <summary>A sketch as JSON: <c>{ "unit": "m", "shapes": [ { "kind": "line", "values": { "x1": "0", … } } ] }</c>.</summary>
public sealed record SketchDto(string? Unit, List<SketchShapeDto>? Shapes, bool? Grid = null);

/// <summary>Reads and writes <see cref="SketchData"/> as <see cref="SketchDto"/>.</summary>
public static class SketchJson
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>The JSON form of a sketch; defaults are left out.</summary>
    public static SketchDto ToDto(SketchData sketch) => new(sketch.Unit, sketch.Shapes.Select(s => new SketchShapeDto(
        s.Kind.ToString().ToLowerInvariant(),
        new Dictionary<string, string>(s.Values, StringComparer.Ordinal),
        s.Text,
        s.Accent ? true : null,
        s.Filled ? true : null,
        s.Kind == SketchShapeKind.Support ? s.Support.ToString().ToLowerInvariant() : null,
        s.Links is { Count: > 0 } links ? links.ToDictionary(l => l.Key, l => new SketchLinkDto(l.Value.Shape, l.Value.Of), StringComparer.Ordinal) : null)).ToList(), sketch.Grid ? true : null);

    /// <summary>The sketch a JSON form describes.</summary>
    /// <exception cref="FormatException">It is not a valid sketch; the message says why.</exception>
    public static SketchData FromDto(SketchDto? dto)
    {
        if (dto is null)
            throw new FormatException("A sketch region needs its sketch.");
        var shapes = (dto.Shapes ?? []).Select(s =>
        {
            if (s is null || !Enum.TryParse<SketchShapeKind>(s.Kind, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
                throw new FormatException($"\"{s?.Kind}\" is not a kind of sketch shape.");
            var support = SketchSupport.Pin;
            if (s.Support is { } name && (!Enum.TryParse(name, ignoreCase: true, out support) || !Enum.IsDefined(support)))
                throw new FormatException($"\"{name}\" is not a kind of support.");
            return new SketchShape(kind, new Dictionary<string, string>(s.Values ?? [], StringComparer.Ordinal))
            {
                Text = string.IsNullOrEmpty(s.Text) ? null : s.Text,
                Accent = s.Accent == true,
                Filled = s.Filled == true,
                Support = support,
                Links = s.Links is { Count: > 0 } links
                    ? links.ToDictionary(l => l.Key, l => new SketchLink(l.Value?.Shape ?? -1, l.Value?.Of ?? string.Empty), StringComparer.Ordinal)
                    : null,
            };
        }).ToList();
        var sketch = new SketchData(shapes, string.IsNullOrWhiteSpace(dto.Unit) ? "m" : dto.Unit.Trim()) { Grid = dto.Grid == true };
        return sketch.Validate() is { } problem ? throw new FormatException(problem) : sketch;
    }

    /// <summary>The sketch in a message's JSON element.</summary>
    /// <exception cref="FormatException">It is not a valid sketch.</exception>
    public static SketchData FromJson(JsonElement element)
    {
        try
        {
            return FromDto(element.Deserialize<SketchDto>(Web));
        }
        catch (JsonException e)
        {
            throw new FormatException($"The sketch is not valid JSON: {e.Message}");
        }
    }
}
