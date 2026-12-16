using System.Text.Json;
using OCP.Core.Persistence;

namespace OCP.Core.Documents.Editing;

/// <summary>A change the worksheet page asks for. The host applies it through <see cref="WorksheetEditor"/>.</summary>
public abstract record EditIntent;

/// <summary>The page created a region (with its own id) and it now has content.</summary>
/// <param name="Format">The region's format, e.g. a heading style; null for the default.</param>
/// <param name="Table">The cells of a table region; null for other kinds.</param>
public sealed record InsertIntent(RegionId Id, RegionKind Kind, double X, double Y, string Content, RegionFormat? Format = null, TableData? Table = null, PlotData? Plot = null, SolverData? Solver = null, SketchData? Sketch = null) : EditIntent;

/// <summary>A sketch's new shapes or unit.</summary>
public sealed record SketchIntent(RegionId Id, SketchData Sketch) : EditIntent;

/// <summary>New settings for an equation solver.</summary>
public sealed record SolverIntent(RegionId Id, SolverData Solver) : EditIntent;

/// <summary>A new definition for a plot.</summary>
public sealed record PlotIntent(RegionId Id, PlotData Plot) : EditIntent;

/// <summary>A component's values, name or expansion changed on the page.</summary>
public sealed record ComponentIntent(RegionId Id, IReadOnlyDictionary<string, string> Values, string? Name, bool Expanded) : EditIntent;

/// <summary>New cells, name or header setting for a table.</summary>
public sealed record TableIntent(RegionId Id, TableData Table) : EditIntent;

/// <summary>New content for a region being edited.</summary>
public sealed record ContentIntent(RegionId Id, string Content) : EditIntent;

/// <summary>The user left the region: later typing is a new undo step.</summary>
public sealed record EndEditIntent(RegionId Id) : EditIntent;

public sealed record MoveIntent(IReadOnlyList<RegionId> Ids, double Dx, double Dy) : EditIntent;

public sealed record DeleteIntent(IReadOnlyList<RegionId> Ids) : EditIntent;

/// <summary>Blank space removed below a height: what starts below it moves up by <paramref name="Height"/>.</summary>
public sealed record RemoveSpaceIntent(double Y, double Height) : EditIntent;

/// <summary>Blank space added below a height: what starts below it moves down by <paramref name="Height"/>.</summary>
public sealed record InsertSpaceIntent(double Y, double Height) : EditIntent;

/// <summary>A new section at a height; what is below moves down by <paramref name="Room"/>.</summary>
public sealed record SectionIntent(RegionId Id, double Y, double Height, double Room) : EditIntent;

/// <summary>A section collapsed or expanded.</summary>
public sealed record CollapseIntent(RegionId Id, bool Collapsed) : EditIntent;

/// <summary>A new size for an Excel sheet, a picture or a section, in device-independent pixels.</summary>
public sealed record ResizeIntent(RegionId Id, double Width, double Height) : EditIntent;

/// <summary>A column of an input table: an existing formula's id, or a new one the page chose.</summary>
public sealed record InputColumnEdit(RegionId Id, InputTable.Column Column);

/// <summary>An input table as it now stands, new or changed; columns left out are removed.</summary>
public sealed record InputTableIntent(string Table, double X, double Y, IReadOnlyList<InputColumnEdit> Columns) : EditIntent;

/// <summary>The width a formula wraps at, or null for one line.</summary>
public sealed record WrapIntent(RegionId Id, double? Width) : EditIntent;

/// <summary>
/// The page's selection changed: the selected regions (or the one being edited), and where
/// the page would put a new region, which the host uses for pictures it inserts.
/// </summary>
/// <param name="EndY">Below every region: where a wide region goes when the insertion point has no room.</param>
public sealed record SelectIntent(IReadOnlyList<RegionId> Ids, double InsertX, double InsertY, double EndY) : EditIntent;

public sealed record UndoIntent : EditIntent;

public sealed record RedoIntent : EditIntent;

/// <summary>An edit intent with the envelope every page message carries.</summary>
/// <param name="DocumentId">The document the page believes it is showing.</param>
/// <param name="BaseRevision">The revision of the last full state the page received.</param>
public sealed record EditMessage(string DocumentId, long BaseRevision, EditIntent Intent);

/// <summary>
/// Reads edit messages from the worksheet page. The page is a view and its messages are
/// checked like any untrusted input: every field must be present, of the right type and
/// within the same limits as a worksheet file. A message that fails is rejected whole.
/// </summary>
public static class EditMessages
{
    public const int MaxMessageLength = 8 * 1024 * 1024;

    private static readonly HashSet<string> EditTypes = ["insert", "content", "endEdit", "move", "resize", "wrap", "inputTable", "section", "collapse", "delete", "removeSpace", "insertSpace", "select", "table", "plot", "sketch", "solver", "component", "undo", "redo"];

    /// <summary>True for message types this parser handles; other types (ready, log …) belong to the host.</summary>
    public static bool IsEditType(string? type) => type is not null && EditTypes.Contains(type);

    /// <summary>Parses an edit message, or explains why it is invalid.</summary>
    public static bool TryParse(string json, out EditMessage? message, out string? error)
    {
        message = null;
        error = null;
        if (json.Length > MaxMessageLength)
            return Fail("The message is too large.", out error);

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Fail("The message is not an object.", out error);

            var type = String(root, "type");
            var documentId = String(root, "doc");
            if (!root.TryGetProperty("baseRevision", out var revisionElement) || !revisionElement.TryGetInt64(out var baseRevision) || baseRevision < 0)
                return Fail("The message has no valid baseRevision.", out error);

            EditIntent intent = type switch
            {
                "insert" => Insert(root),
                "table" => new TableIntent(Id(root, "id"), Table(root) ?? throw new FormatException("'table' is required.")),
                "plot" => new PlotIntent(Id(root, "id"), Plot(root) ?? throw new FormatException("'plot' is required.")),
                "sketch" => new SketchIntent(Id(root, "id"), Sketch(root) ?? throw new FormatException("'sketch' is required.")),
                "solver" => new SolverIntent(Id(root, "id"), Solver(root) ?? throw new FormatException("'solver' is required.")),
                "component" => ComponentChange(root),
                "select" => new SelectIntent(Ids(root), Coordinate(root, "insertX"), Coordinate(root, "insertY"), Coordinate(root, "endY")),
                "content" => new ContentIntent(Id(root, "id"), Content(root)),
                "endEdit" => new EndEditIntent(Id(root, "id")),
                "move" => new MoveIntent(Ids(root), Offset(root, "dx"), Offset(root, "dy")),
                "resize" => new ResizeIntent(Id(root, "id"), Size(root, "width"), Size(root, "height")),
                "wrap" => new WrapIntent(Id(root, "id"), root.TryGetProperty("width", out var wrap) && wrap.ValueKind != JsonValueKind.Null ? Size(root, "width") : null),
                "inputTable" => InputTableChange(root),
                "section" => new SectionIntent(Id(root, "id"), Coordinate(root, "y"), Size(root, "height"), Coordinate(root, "room")),
                "collapse" => new CollapseIntent(Id(root, "id"), root.TryGetProperty("collapsed", out var collapsed) && collapsed.ValueKind == JsonValueKind.True),
                "delete" => new DeleteIntent(Ids(root)),
                "removeSpace" => new RemoveSpaceIntent(Coordinate(root, "y"), Size(root, "height")),
                "insertSpace" => new InsertSpaceIntent(Coordinate(root, "y"), Size(root, "height")),
                "undo" => new UndoIntent(),
                "redo" => new RedoIntent(),
                _ => throw new FormatException($"Unknown edit type '{type}'."),
            };
            message = new EditMessage(documentId, baseRevision, intent);
            return true;
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return Fail(e.Message, out error);
        }
    }

    private static bool Fail(string reason, out string? error)
    {
        error = reason;
        return false;
    }

    private static string String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new FormatException($"'{name}' must be a string.");

    private static RegionId Id(JsonElement root, string name) => ParseId(String(root, name));

    private static RegionId ParseId(string text) =>
        RegionId.TryParse(text, out var id) ? id : throw new FormatException($"'{text}' is not a region id.");

    private static IReadOnlyList<RegionId> Ids(JsonElement root)
    {
        if (!root.TryGetProperty("ids", out var array) || array.ValueKind != JsonValueKind.Array)
            throw new FormatException("'ids' must be an array.");
        if (array.GetArrayLength() > WorksheetFile.MaxRegions)
            throw new FormatException("Too many region ids.");
        return array.EnumerateArray()
            .Select(e => e.ValueKind == JsonValueKind.String ? ParseId(e.GetString()!) : throw new FormatException("Region ids must be strings."))
            .ToList();
    }

    private static RegionKind Kind(JsonElement root) => String(root, "kind") switch
    {
        "math" => RegionKind.Math,
        "text" => RegionKind.Text,
        "script" => RegionKind.Script,
        "table" => RegionKind.Table,
        "plot" => RegionKind.Plot,
        "sketch" => RegionKind.Sketch,
        "solver" => RegionKind.Solver,
        var other => throw new FormatException($"Unknown region kind '{other}'."),
    };

    // Optional: absent or null is the default format. Every field is checked like a file's.
    // { id, values: { key: text }, name: text|null, expanded: bool }, within a file's limits.
    private static ComponentIntent ComponentChange(JsonElement root)
    {
        if (!root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object)
            throw new FormatException("'values' must be an object.");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in values.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String || map.Count >= ComponentData.MaxValues)
                throw new FormatException("A component value must be text, and there are at most a few hundred.");
            map[property.Name] = property.Value.GetString()!;
        }
        string? name = root.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String ? nameElement.GetString() : null;
        var expanded = !root.TryGetProperty("expanded", out var expandedElement) || expandedElement.ValueKind != JsonValueKind.False;
        return new ComponentIntent(Id(root, "id"), map, name, expanded);
    }

    private static InsertIntent Insert(JsonElement root)
    {
        var kind = Kind(root);
        var table = Table(root);
        if ((kind == RegionKind.Table) != (table is not null))
            throw new FormatException("A table insert, and only a table insert, carries 'table'.");
        var plot = Plot(root);
        if ((kind == RegionKind.Plot) != (plot is not null))
            throw new FormatException("A plot insert, and only a plot insert, carries 'plot'.");
        var solver = Solver(root);
        if ((kind == RegionKind.Solver) != (solver is not null))
            throw new FormatException("A solver insert, and only a solver insert, carries 'solver'.");
        var sketch = Sketch(root);
        if ((kind == RegionKind.Sketch) != (sketch is not null))
            throw new FormatException("A sketch insert, and only a sketch insert, carries 'sketch'.");
        return new InsertIntent(Id(root, "id"), kind, Coordinate(root, "x"), Coordinate(root, "y"), Content(root), Format(root), table, plot, solver, sketch);
    }

    private static SketchData? Sketch(JsonElement root) =>
        root.TryGetProperty("sketch", out var s) && s.ValueKind != JsonValueKind.Null ? SketchJson.FromJson(s) : null;

    // { table, x, y, columns: [{ id, name, unit, values: [..] }] }, checked like a file's.
    private static InputTableIntent InputTableChange(JsonElement root)
    {
        if (!root.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array || columns.GetArrayLength() is < 1 or > InputTable.MaxColumns)
            throw new FormatException($"An input table has 1 to {InputTable.MaxColumns} columns.");
        return new InputTableIntent(TableKey(String(root, "table")), Coordinate(root, "x"), Coordinate(root, "y"), columns.EnumerateArray().Select(column =>
        {
            if (!column.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array || values.GetArrayLength() is < 1 or > InputTable.MaxValues)
                throw new FormatException($"A column has 1 to {InputTable.MaxValues} values.");
            var cells = values.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString()! : throw new FormatException("Values must be strings.")).ToList();
            return new InputColumnEdit(Id(column, "id"), new InputTable.Column(String(column, "name"), String(column, "unit"), cells));
        }).ToList());
    }

    private static string TableKey(string key) =>
        key.Length is >= 1 and <= 64 ? key : throw new FormatException("'table' is not a table.");

    private static SolverData? Solver(JsonElement root) =>
        root.TryGetProperty("solver", out var s) && s.ValueKind != JsonValueKind.Null ? SolverData.Parse(s) : null;

    // Optional: { mode, variable, from, to, samples, xData, series: [{ expression, label }], title, xLabel, yLabel }.
    private static PlotData? Plot(JsonElement root)
    {
        if (!root.TryGetProperty("plot", out var p) || p.ValueKind == JsonValueKind.Null)
            return null;
        if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("series", out var series) || series.ValueKind != JsonValueKind.Array)
            throw new FormatException("'plot' must be an object with 'series'.");
        if (series.GetArrayLength() > PlotData.MaxSeries)
            throw new FormatException($"A plot has at most {PlotData.MaxSeries} series.");

        string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;
        string? Optional(JsonElement e, string name) => Text(e, name) is { Length: > 0 } text ? text : null;

        var mode = Text(p, "mode") switch
        {
            "" or "function" => PlotMode.Function,
            "data" => PlotMode.Data,
            "parametric" => PlotMode.Parametric,
            "surface" => PlotMode.Surface,
            var other => throw new FormatException($"Unknown plot mode '{other}'."),
        };
        var samples = p.TryGetProperty("samples", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var count) ? count : PlotData.DefaultSamples;
        var lines = series.EnumerateArray()
            .Select(s => s.ValueKind == JsonValueKind.Object
                ? new PlotSeries(Text(s, "expression"), Optional(s, "label")) { X = Optional(s, "x"), Style = PlotJson.From<PlotSeriesStyle>(s.TryGetProperty("style", out var st) ? st : null) }
                : throw new FormatException("Plot series must be objects."))
            .ToList();
        var plot = new PlotData(mode, Text(p, "variable"), Text(p, "from"), Text(p, "to"), samples, Text(p, "xData"), lines,
            Optional(p, "title"), Optional(p, "xLabel"), Optional(p, "yLabel"))
        {
            Style = PlotStyles.Parse(Text(p, "style")) ?? throw new FormatException($"Unknown plot style '{Text(p, "style")}'."),
            PositiveBelow = p.TryGetProperty("positiveBelow", out var below) && below.ValueKind == JsonValueKind.True,
            Options = PlotJson.From<PlotOptions>(p.TryGetProperty("options", out var options) ? options : null),
            Variable2 = Optional(p, "variable2"),
            From2 = Optional(p, "from2"),
            To2 = Optional(p, "to2"),
            Samples2 = p.TryGetProperty("samples2", out var n2) && n2.ValueKind == JsonValueKind.Number && n2.TryGetInt32(out var count2) ? count2 : PlotData.DefaultSurfaceSamples,
        };
        return plot.Validate() is { } problem ? throw new FormatException(problem) : plot;
    }

    // Optional: { "name": string|null, "header": bool, "cells": [[string, ...], ...] }, checked like a file's.
    private static TableData? Table(JsonElement root)
    {
        if (!root.TryGetProperty("table", out var t) || t.ValueKind == JsonValueKind.Null)
            return null;
        if (t.ValueKind != JsonValueKind.Object || !t.TryGetProperty("cells", out var cells) || cells.ValueKind != JsonValueKind.Array)
            throw new FormatException("'table' must be an object with 'cells'.");
        if (cells.GetArrayLength() > TableData.MaxRows)
            throw new FormatException($"A table has at most {TableData.MaxRows} rows.");

        var rows = new List<IReadOnlyList<string>>();
        foreach (var row in cells.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() > TableData.MaxColumns)
                throw new FormatException($"Each table row must be an array of at most {TableData.MaxColumns} cells.");
            rows.Add(row.EnumerateArray()
                .Select(cell => cell.ValueKind == JsonValueKind.String ? cell.GetString()! : throw new FormatException("Table cells must be strings."))
                .ToList());
        }
        var name = t.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        if (name is { Length: 0 })
            name = null;
        var header = t.TryGetProperty("header", out var h) && h.ValueKind == JsonValueKind.True;
        var table = new TableData(name, header, rows);
        return table.Validate() is { } problem ? throw new FormatException(problem) : table;
    }

    private static RegionFormat? Format(JsonElement root)
    {
        if (!root.TryGetProperty("format", out var f) || f.ValueKind == JsonValueKind.Null)
            return null;
        if (f.ValueKind != JsonValueKind.Object)
            throw new FormatException("'format' must be an object.");

        double? size = f.TryGetProperty("fontSize", out var s) && s.ValueKind != JsonValueKind.Null ? Number(f, "fontSize") : null;
        bool Flag(string name) => f.TryGetProperty(name, out var v) && v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False or JsonValueKind.Null => false,
            _ => throw new FormatException($"'{name}' must be true or false."),
        };
        string? Text(string name) => f.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? String(f, name) : null;

        var format = new RegionFormat(
            size,
            Flag("bold"),
            Flag("italic"),
            Flag("underline"),
            Text("fontFamily"),
            Text("color"),
            Text("align") switch
            {
                null or "left" => TextAlignment.Left,
                "center" => TextAlignment.Center,
                "right" => TextAlignment.Right,
                var other => throw new FormatException($"Unknown alignment '{other}'."),
            },
            Text("style") switch
            {
                null or "normal" => TextStyle.Normal,
                "heading1" => TextStyle.Heading1,
                "heading2" => TextStyle.Heading2,
                var other => throw new FormatException($"Unknown style '{other}'."),
            },
            Flag("evaluationOff"));
        return format.Validate() is { } problem ? throw new FormatException(problem) : format;
    }

    private static string Content(JsonElement root)
    {
        var content = String(root, "content");
        return content.Length <= WorksheetFile.MaxContentLength
            ? content
            : throw new FormatException($"Content is limited to {WorksheetFile.MaxContentLength} characters.");
    }

    private static double Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)
            ? number
            : throw new FormatException($"'{name}' must be a finite number.");

    private static double Coordinate(JsonElement root, string name)
    {
        var value = Number(root, name);
        return value is >= 0 and <= WorksheetFile.MaxCoordinate ? value : throw new FormatException($"'{name}' is outside the worksheet.");
    }

    private static double Size(JsonElement root, string name)
    {
        var value = Number(root, name);
        return value is >= 1 and <= WorksheetFile.MaxCoordinate ? value : throw new FormatException($"'{name}' is not a size.");
    }

    private static double Offset(JsonElement root, string name)
    {
        var value = Number(root, name);
        return Math.Abs(value) <= WorksheetFile.MaxCoordinate ? value : throw new FormatException($"'{name}' is too large.");
    }
}
