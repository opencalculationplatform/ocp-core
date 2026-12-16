using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OCP.Core.Documents;
using OCP.Core.Units;

namespace OCP.Core.Persistence;

/// <summary>A worksheet file could not be read or written. The message is meant for the user.</summary>
public sealed class WorksheetFileException(string message, Exception? inner = null) : Exception(message, inner);

/// <param name="Warnings">Problems that were repaired while loading, e.g. an unknown unit preset.</param>
public sealed record WorksheetLoadResult(WorksheetDocument Document, IReadOnlyList<string> Warnings);

/// <summary>
/// Reads and writes OCP worksheet files (<c>.ocp</c>, and <c>.engcal</c> from before OCP was named): : a ZIP archive holding
/// <c>manifest.json</c> (format name and version), <c>worksheet.json</c> (settings and
/// regions) and, since version 3, one <c>images/&lt;region id&gt;.png|jpg|gif</c> entry per
/// picture. Results are never stored; they are recomputed on open. See docs/FILE-FORMAT.md.
/// </summary>
/// <remarks>
/// Files may come from anyone, so loading treats them as untrusted: only the known entries
/// (and the pictures the regions name) are read, never extracted to disk; sizes are capped while reading (ZIP headers
/// can lie); and every field is validated before a document is built.
/// </remarks>
public static class WorksheetFile
{
    /// <summary>The extension OCP saves worksheets with.</summary>
    public const string Extension = ".ocp";

    /// <summary>The extension of worksheets saved before the product was named OCP; the format is the same and still opens.</summary>
    public const string LegacyExtension = ".engcal";

    /// <summary>
    /// The format's name in <c>manifest.json</c>. It keeps the name it had before OCP so that
    /// every existing worksheet, and every earlier version of the program, still recognises it.
    /// </summary>
    public const string FormatId = "engcal-worksheet";

    /// <summary>Whether the path names an OCP worksheet by its extension, new or legacy.</summary>
    public static bool IsWorksheetPath(string path) =>
        path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) || path.EndsWith(LegacyExtension, StringComparison.OrdinalIgnoreCase);
    public const int CurrentVersion = 30;

    public const string ManifestEntry = "manifest.json";
    public const string WorksheetEntry = "worksheet.json";

    public const int MaxEntryBytes = 32 * 1024 * 1024;
    public const int MaxImages = 500;
    public const int MaxWorkbooks = 100;
    public const int MaxEntries = 2 + MaxImages + MaxWorkbooks + 8;
    public const long MaxTotalImageBytes = 200L * 1024 * 1024;
    public const int MaxRegions = 5_000;
    public const int MaxContentLength = 20_000;
    public const double MaxCoordinate = 1_000_000;

    // A fixed timestamp makes saving the same worksheet produce identical bytes.
    private static readonly DateTimeOffset EntryTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Upgrades older files, one version at a time: entry N turns version N into N + 1.
    /// When the format changes, raise <see cref="CurrentVersion"/> and add the step here,
    /// so files from every earlier version keep opening.
    /// </summary>
    private static readonly Dictionary<int, Action<JsonObject>> Migrations = new()
    {
        // 1 → 2: pages and region size and format were added. Version 1 measured positions
        // from the top-left of an unbounded canvas; version 2 measures them from the top-left
        // of the page content area, so the same numbers keep regions where they were.
        // Version 1 worksheets were laid out without paper, so they get the default page.
        [1] = content => content["page"] ??= JsonSerializer.SerializeToNode(ToDto(PageSetup.Default), Json),

        // 2 → 3: pictures and more formatting (font, underline, colour, alignment, style)
        // were added. Version 2 regions have none of them, which is what their defaults mean.
        [2] = _ => { },

        // 3 → 4: table and page break regions were added; version 3 files have neither.
        [3] = _ => { },

        // 4 → 5: plot regions were added; version 4 files have none.
        [4] = _ => { },

        // 5 → 6: equation solver regions were added; version 5 files have none.
        [5] = _ => { },

        // 6 → 7: foreign (Mathcad Prime) regions were added; version 6 files have none.
        [6] = _ => { },

        // 7 → 8: settings gained decimal places and the array origin; version 7 files use
        // significant digits and count from 0, which is what their absence means.
        [7] = _ => { },

        // 8 → 9: Mathcad programs became regions of their own. Earlier files have none.
        [8] = _ => { },

        // 9 → 10: Excel sheets, with their workbooks kept in the file. Earlier files have none.
        [9] = _ => { },

        // 10 → 11: sections. Earlier files have none.
        [10] = _ => { },

        // 11 -> 12: input tables. Earlier files have none.
        [11] = _ => { },

        // 12 -> 13: plugin components. Earlier files have none.
        [12] = _ => { },

        // 13 -> 14: sections written by plugins, and SVG pictures. Earlier files have neither.
        [13] = _ => { },

        // 14 -> 15: unit systems (SI, USCS, CGS) with units chosen per quantity. "Structural"
        // was SI with mm, kN, kN/m, kN·m and MPa; "SI" had no choices.
        [14] = content =>
        {
            if (content["settings"] is not JsonObject settings)
                return;
            var preset = settings["unitPreset"] is JsonValue value && value.TryGetValue<string>(out var name) ? name : "Structural";
            if (preset is not ("SI" or "Structural"))
                return;   // not a preset these versions had: reading it warns
            settings["unitPreset"] = "SI";
            var choices = new JsonObject();
            if (preset == "Structural")
            {
                foreach (var (quantity, unit) in UnitChoices.Structural.Units)
                    choices[quantity] = unit;
            }
            settings["unitChoices"] = choices;
        },

        // 15 -> 16: drop-down lists on formulas. Earlier files have none.
        [15] = _ => { },

        // 16 -> 17: sketches. Earlier files have none.
        [16] = _ => { },

        // 17 -> 18: plots drawn as diagrams. Earlier plots are charts.
        [17] = _ => { },

        // 18 → 19: plots gained parametric curves, series styles, axis settings, reference
        // lines, marked points and the legend's place; version 18 plots have none of them.
        [18] = _ => { },

        // 19 → 20: bar and polar plots, shaded areas, envelopes and bar categories; version 19
        // plots have none of them.
        [19] = _ => { },

        // 20 → 21: surface plots z(x, y), drawn as contour maps or in 3D; version 20 has none.
        [20] = _ => { },

        // 21 → 22: solvers that optimize (objective, constraints, choices) or fit by least squares; version 21 has none.
        [21] = _ => { },

        // 22 → 23: solver sweeps and sensitivity; version 22 has none.
        [22] = _ => { },

        // 23 → 24: highlighted regions and right-to-left text; version 23 has neither.
        [23] = _ => { },

        // 24 → 25: sliders and check boxes on definitions; version 24 has none.
        [24] = _ => { },

        // 25 → 26: a list's values shown as radio buttons or a list box; version 25 has drop-down lists only.
        [25] = _ => { },

        // 26 → 27: settings.showValues (results with their values in the formula); older files have it off.
        [26] = _ => { },

        // 27 → 28: a section's `locked` (protected); older files have none.
        [27] = _ => { },

        // 28 → 29: a region's `link` (Ctrl+click follows it); older files have none.
        [28] = _ => { },

        // 29 → 30: Python script regions (kind "script"); older files have none.
        [29] = _ => { },
    };

    public static void Save(WorksheetDocument document, Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8);
        WriteEntry(archive, ManifestEntry, JsonSerializer.Serialize(new ManifestDto(FormatId, CurrentVersion, "OCP"), Json));
        WriteEntry(archive, WorksheetEntry, SerializeContent(document));
        foreach (var region in document.InEvaluationOrder().Where(r => r.Image is not null))
            WriteEntry(archive, ImageEntry(region.Id, region.Image!), region.Image!.Bytes);
        foreach (var region in document.InEvaluationOrder().Where(r => r.Workbook is not null))
            WriteEntry(archive, WorkbookEntry(region.Id), region.Workbook!.Workbook);
    }

    private static string WorkbookEntry(RegionId id) => $"excel/{id}.xlsx";

    private static string ImageEntry(RegionId id, ImageData image) => $"images/{id}{image.Extension}";

    /// <summary>The worksheet.json text for a document: deterministic, so it also serves as a change snapshot.</summary>
    public static string SerializeContent(WorksheetDocument document)
    {
        var t = document.TitleBlock;
        var dto = new WorksheetDto(
            ToDto(document.Settings),
            t == TitleBlock.Empty ? null : new TitleBlockDto(t.Project, t.Title, t.Reference, t.Engineer, t.Checker, t.Revision, t.Date),
            ToDto(document.PageSetup),
            document.InEvaluationOrder().Select(ToDto).ToList());
        return JsonSerializer.Serialize(dto, Json);
    }

    private static PageDto ToDto(PageSetup page) =>
        new(page.WidthMm, page.HeightMm, new MarginsDto(page.MarginTopMm, page.MarginBottomMm, page.MarginLeftMm, page.MarginRightMm));

    // Optional fields are left out when they hold their defaults, so plain worksheets stay short.
    private static RegionDto? ToDto(Region region) => new(
        region.Id.ToString(),
        KindName(region.Kind),
        region.X,
        region.Y,
        region.Width,
        region.Height,
        region.Format == RegionFormat.Default ? null : ToDto(region.Format),
        region.Image is { } image ? ImageEntry(region.Id, image) : null,
        region.Plot is { } plot ? ToDto(plot) : null,
        region.Solver is { } solver ? ToDto(solver) : null,
        region.Foreign is { } foreign ? new ForeignDto(foreign.Format, foreign.Xml, foreign.Preview, foreign.Name, foreign.Value, foreign.Live) : null,
        region.Table is { } table ? new TableDto(table.Name, table.HasHeader ? true : null, table.Cells.Select(row => (List<string?>?)row.Select(cell => (string?)cell).ToList()).ToList()) : null,
        region.Content,
        region.Excel is { } row ? new ExcelRowDto(row.Component, row.Saved, row.Imported) : null,
        // Its hash, as worksheet.json is also what tells that the worksheet changed.
        region.Workbook is { } workbook ? new WorkbookDto(WorkbookEntry(region.Id), workbook.Component, Convert.ToHexString(SHA256.HashData(workbook.Workbook))) : null,
        region.Collapsed ? true : null,
        region.Input is { } input ? new InputDto(input.Table, input.Index) : null,
        region.Component is { } component ? ToDto(component) : null,
        region.Generator is { } g ? new GeneratorDto(g.Plugin, g.Type, g.TypeVersion, g.PluginVersion, g.Signature) : null,
        region.Generated is { } tag ? new GeneratedDto(tag.Section.ToString(), tag.Input) : null,
        region.Options is { } options ? [.. options.Values] : null,
        region.Sketch is { } sketch ? SketchJson.ToDto(sketch) : null,
        region.Options?.Style switch { ChoiceStyle.RadioButtons => "radioButtons", ChoiceStyle.ListBox => "listBox", _ => null },
        region.Control is { } control ? new ControlDto(control.Kind == ControlKind.CheckBox ? "checkBox" : "slider",
            control.Kind == ControlKind.Slider ? control.Min : null, control.Kind == ControlKind.Slider ? control.Max : null,
            control.Kind == ControlKind.Slider ? control.Step : null, control.Unit.Length == 0 ? null : control.Unit) : null,
        region.Kind == RegionKind.Section && region.Locked ? true : null,
        region.Link);

    // Keys in order, so the same component always serialises the same way.
    private static ComponentDto ToDto(ComponentData c) =>
        new(c.Plugin, c.Type, c.TypeVersion, c.PluginVersion, c.Name, c.Expanded ? null : true,
            c.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal))
        {
            Unknown = c.Unknown?.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
        };

    private static FormatDto ToDto(RegionFormat f) => new(
        f.FontSize,
        f.Bold ? true : null,
        f.Italic ? true : null,
        f.Underline ? true : null,
        f.FontFamily,
        f.Color,
        f.Alignment == TextAlignment.Left ? null : f.Alignment.ToString().ToLowerInvariant(),
        f.Style switch { TextStyle.Heading1 => "heading1", TextStyle.Heading2 => "heading2", _ => null },
        f.EvaluationOff ? true : null,
        f.Background,
        f.Direction switch { TextDirection.RightToLeft => "rtl", TextDirection.LeftToRight => "ltr", _ => null });

    public static WorksheetLoadResult Load(Stream stream)
    {
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8);
        }
        catch (InvalidDataException e)
        {
            throw new WorksheetFileException("The file is not an OCP worksheet (it is not a valid archive).", e);
        }

        using (archive)
        {
            if (archive.Entries.Count > MaxEntries)
                throw new WorksheetFileException($"The file has {archive.Entries.Count} parts; an OCP worksheet has at most {MaxEntries}.");

            var manifest = Deserialize<ManifestDto>(ReadEntry(archive, ManifestEntry), ManifestEntry);
            if (manifest.Format != FormatId)
                throw new WorksheetFileException("The file is not an OCP worksheet.");
            if (manifest.Version > CurrentVersion)
                throw new WorksheetFileException($"The worksheet was saved by a newer version of OCP (format version {manifest.Version}); this version reads up to {CurrentVersion}. Update OCP to open it.");
            if (manifest.Version < 1)
                throw new WorksheetFileException($"The worksheet has an invalid format version ({manifest.Version}).");

            JsonObject content;
            try
            {
                content = JsonNode.Parse(ReadEntry(archive, WorksheetEntry)) as JsonObject
                    ?? throw new WorksheetFileException($"{WorksheetEntry} does not contain a worksheet.");
            }
            catch (JsonException e)
            {
                throw new WorksheetFileException($"{WorksheetEntry} is damaged: {e.Message}", e);
            }

            for (var version = manifest.Version; version < CurrentVersion; version++)
                Migrations[version](content);

            var worksheet = Deserialize<WorksheetDto>(content.ToJsonString(), WorksheetEntry);
            return ToDocument(worksheet, archive);
        }
    }

    /// <summary>
    /// Saves to <paramref name="path"/> without ever leaving a half-written file: the new
    /// content goes to a temporary file next to it, which then replaces the original.
    /// </summary>
    public static void SaveToFile(WorksheetDocument document, string path)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                Save(document, stream);

            if (File.Exists(fullPath))
            {
                try
                {
                    File.Replace(temporary, fullPath, destinationBackupFileName: null);
                }
                catch (IOException)
                {
                    // Some file systems (e.g. network shares) do not support Replace.
                    File.Move(temporary, fullPath, overwrite: true);
                }
            }
            else
            {
                File.Move(temporary, fullPath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new WorksheetFileException($"Could not save \"{fullPath}\": {e.Message}", e);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static WorksheetLoadResult LoadFromFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Load(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new WorksheetFileException($"Could not open \"{path}\": {e.Message}", e);
        }
    }

    private static WorksheetLoadResult ToDocument(WorksheetDto worksheet, ZipArchive archive)
    {
        long imageBytes = 0;
        var warnings = new List<string>();
        var regions = worksheet.Regions ?? throw new WorksheetFileException("The worksheet has no list of regions.");
        if (regions.Count > MaxRegions)
            throw new WorksheetFileException($"The worksheet has {regions.Count} regions; at most {MaxRegions} are supported.");

        var converted = new List<Region>(regions.Count);
        for (var i = 0; i < regions.Count; i++)
        {
            var dto = regions[i] ?? throw Invalid(i, "is empty");
            if (!RegionId.TryParse(dto.Id, out var id))
                throw Invalid(i, "has an invalid id");
            RegionKind kind = dto.Kind switch
            {
                "math" => RegionKind.Math,
                "text" => RegionKind.Text,
                "image" => RegionKind.Image,
                "table" => RegionKind.Table,
                "pagebreak" => RegionKind.PageBreak,
                "plot" => RegionKind.Plot,
                "sketch" => RegionKind.Sketch,
                "solver" => RegionKind.Solver,
                "foreign" => RegionKind.Foreign,
                "program" => RegionKind.Program,
                "script" => RegionKind.Script,
                "excel" => RegionKind.Excel,
                "section" => RegionKind.Section,
                "component" => RegionKind.Component,
                _ => throw Invalid(i, $"has an unknown kind '{dto.Kind}'"),
            };
            if (dto.X is < 0 or > MaxCoordinate || dto.Y is < 0 or > MaxCoordinate || !double.IsFinite(dto.X) || !double.IsFinite(dto.Y))
                throw Invalid(i, "is positioned outside the page");
            if (dto.Content is null)
                throw Invalid(i, "has no content");
            if (dto.Content.Length > MaxContentLength)
                throw Invalid(i, $"is longer than {MaxContentLength} characters");
            if (!IsValidSize(dto.Width) || !IsValidSize(dto.Height))
                throw Invalid(i, $"has a size that is not between 1 and {MaxCoordinate}");

            var format = RegionFormat.Default;
            if (dto.Format is { } f)
            {
                var alignment = f.Align switch
                {
                    null or "left" => TextAlignment.Left,
                    "center" => TextAlignment.Center,
                    "right" => TextAlignment.Right,
                    _ => throw Invalid(i, $"has an unknown alignment '{f.Align}'"),
                };
                var style = f.Style switch
                {
                    null or "normal" => TextStyle.Normal,
                    "heading1" => TextStyle.Heading1,
                    "heading2" => TextStyle.Heading2,
                    _ => throw Invalid(i, $"has an unknown style '{f.Style}'"),
                };
                var direction = f.Direction switch
                {
                    null => TextDirection.Auto,
                    "rtl" => TextDirection.RightToLeft,
                    "ltr" => TextDirection.LeftToRight,
                    _ => throw Invalid(i, $"has an unknown text direction '{f.Direction}'"),
                };
                format = new RegionFormat(f.FontSize, f.Bold ?? false, f.Italic ?? false, f.Underline ?? false, f.FontFamily, f.Color, alignment, style, f.EvaluationOff ?? false, f.Background, direction);
                if (format.Validate() is { } problem)
                    throw Invalid(i, $"has invalid formatting: {problem}");
            }

            ImageData? image = null;
            if (kind == RegionKind.Image)
            {
                if (dto.Image is null)
                    throw Invalid(i, "is a picture but names no image");
                if (converted.Count(r => r.Kind == RegionKind.Image) >= MaxImages)
                    throw new WorksheetFileException($"The worksheet has more than {MaxImages} pictures.");
                if (dto.Width is null || dto.Height is null)
                    throw Invalid(i, "is a picture without a size");
                var bytes = ReadBinaryEntry(archive, dto.Image, ImageData.MaxBytes);
                var mediaType = ImageData.Detect(bytes) ?? throw Invalid(i, "has a picture that is not a PNG, JPEG, GIF or SVG");
                image = new ImageData(mediaType, bytes);
                // Each picture is stored under its own region, so the name is checked against that.
                if (dto.Image != ImageEntry(id, image))
                    throw Invalid(i, "names an image that does not belong to it");
                imageBytes += bytes.Length;
                if (imageBytes > MaxTotalImageBytes)
                    throw new WorksheetFileException($"The pictures in the worksheet take more than {MaxTotalImageBytes / (1024 * 1024)} MB.");
            }
            TableData? table = null;
            if (kind == RegionKind.Table)
            {
                if (dto.Table?.Cells is not { } cells || cells.Any(row => row is null))
                    throw Invalid(i, "is a table without cells");
                table = new TableData(dto.Table!.Name, dto.Table.Header ?? false, cells.Select(row => (IReadOnlyList<string>)row!.Select(cell => cell ?? string.Empty).ToList()).ToList());
                if (table.Validate() is { } problem)
                    throw Invalid(i, $"is an invalid table: {problem}");
            }
            else if (dto.Table is not null)
            {
                throw Invalid(i, "has table cells but is not a table");
            }

            PlotData? plot = null;
            if (kind == RegionKind.Plot)
            {
                plot = dto.Plot is { } plotDto ? FromDto(plotDto) : throw Invalid(i, "is a plot without its definition");
                if (plot?.Validate() is { } problem)
                    throw Invalid(i, $"is an invalid plot: {problem}");
                if (plot is null)
                    throw Invalid(i, "is a plot with an unknown mode");
            }
            else if (dto.Plot is not null)
            {
                throw Invalid(i, "has a plot definition but is not a plot");
            }

            SketchData? sketch = null;
            if (kind == RegionKind.Sketch)
            {
                try
                {
                    sketch = SketchJson.FromDto(dto.Sketch);
                }
                catch (FormatException e)
                {
                    throw Invalid(i, $"is an invalid sketch: {e.Message}");
                }
                if (dto.Width is null || dto.Height is null)
                    throw Invalid(i, "is a sketch without its size");
            }
            else if (dto.Sketch is not null)
            {
                throw Invalid(i, "has a sketch but is not a sketch");
            }

            SolverData? solver = null;
            if (kind == RegionKind.Solver)
            {
                solver = dto.Solver is { } solverDto ? FromDto(solverDto) : throw Invalid(i, "is an equation solver without its settings");
                if (solver is null)
                    throw Invalid(i, "is an equation solver with an unknown mode or method");
                if (solver.Validate() is { } problem)
                    throw Invalid(i, $"is an invalid equation solver: {problem}");
            }
            else if (dto.Solver is not null)
            {
                throw Invalid(i, "has solver settings but is not an equation solver");
            }

            ForeignData? foreign = null;
            if (kind == RegionKind.Foreign)
            {
                foreign = dto.Foreign is { } foreignDto
                    ? new ForeignData(foreignDto.Format ?? string.Empty, foreignDto.Xml ?? string.Empty, foreignDto.Preview ?? string.Empty, foreignDto.Name, foreignDto.Value) { Live = foreignDto.Live }
                    : throw Invalid(i, "is a foreign region without its content");
                if (foreign.Validate() is { } problem)
                    throw Invalid(i, $"is an invalid foreign region: {problem}");
            }
            else if (dto.Foreign is not null)
            {
                throw Invalid(i, "has foreign content but is not a foreign region");
            }

            ComponentData? component = null;
            if (kind == RegionKind.Component)
            {
                if (dto.Component is not { } c)
                    throw Invalid(i, "is a component without its data");
                component = new ComponentData(c.Plugin ?? string.Empty, c.Type ?? string.Empty, c.Version ?? 1, c.Values ?? [])
                {
                    Name = c.Name,
                    PluginVersion = c.PluginVersion,
                    Expanded = c.Collapsed != true,
                    Unknown = c.Unknown is { Count: > 0 } unknown ? unknown : null,
                };
                if (component.Validate() is { } problem)
                    throw Invalid(i, $"is an invalid component: {problem}");
            }
            else if (dto.Component is not null)
            {
                throw Invalid(i, "has component data but is not a component");
            }

            GeneratorData? generator = null;
            if (dto.Generator is { } g)
            {
                if (kind != RegionKind.Section)
                    throw Invalid(i, "has generator data but is not a section");
                generator = new GeneratorData(g.Plugin ?? string.Empty, g.Type ?? string.Empty, g.Version ?? 1, g.Signature ?? string.Empty) { PluginVersion = g.PluginVersion };
                if (generator.Validate() is { } problem)
                    throw Invalid(i, $"is an invalid generated section: {problem}");
            }
            GeneratedTag? generated = null;
            if (dto.Generated is { } tag)
            {
                if (!RegionId.TryParse(tag.Section, out var owner) || tag.Input is { } input && !ComponentData.TypeId().IsMatch(input))
                    throw Invalid(i, "names an invalid generated section or input");
                generated = new GeneratedTag(owner, tag.Input);
            }
            InputControl? control = null;
            if (dto.Control is { } controlDto)
            {
                if (kind != RegionKind.Math)
                    throw Invalid(i, "has a slider or check box but is not a formula");
                control = controlDto.Kind switch
                {
                    "checkBox" => InputControl.CheckBox,
                    "slider" => new InputControl(ControlKind.Slider, controlDto.Min ?? 0, controlDto.Max ?? 10, controlDto.Step ?? 1, controlDto.Unit ?? string.Empty),
                    _ => throw Invalid(i, $"has an unknown control '{controlDto.Kind}'"),
                };
                if (control.Validate() is { } problem)
                    throw Invalid(i, $"has an invalid control: {problem}");
            }
            ChoiceList? options = null;
            if (dto.Options is { } values)
            {
                if (kind != RegionKind.Math)
                    throw Invalid(i, "has a drop-down list but is not a formula");
                options = new ChoiceList(values.Select(v => v ?? string.Empty), dto.OptionsStyle switch
                {
                    null or "dropDown" => ChoiceStyle.DropDown,
                    "radioButtons" => ChoiceStyle.RadioButtons,
                    "listBox" => ChoiceStyle.ListBox,
                    _ => throw Invalid(i, $"shows its list in an unknown way, '{dto.OptionsStyle}'"),
                });
                if (options.Validate() is { } problem)
                    throw Invalid(i, $"has an invalid drop-down list: {problem}");
            }

            if (dto.Image is not null && kind != RegionKind.Image)
            {
                throw Invalid(i, "names an image but is not a picture");
            }

            if (kind == RegionKind.Section && dto.Height is null)
                throw Invalid(i, "is a section without a height");

            ExcelData? workbook = null;
            if (kind == RegionKind.Excel)
            {
                if (dto.Workbook is not { File: { } entry, Component: { Length: > 0 } bookComponent })
                    throw Invalid(i, "is an Excel sheet without its workbook");
                if (entry != WorkbookEntry(id))
                    throw Invalid(i, "names a workbook that does not belong to it");
                if (converted.Count(r => r.Kind == RegionKind.Excel) >= MaxWorkbooks)
                    throw new WorksheetFileException($"The worksheet has more than {MaxWorkbooks} Excel sheets.");
                workbook = new ExcelData(bookComponent, ReadBinaryEntry(archive, entry, ExcelData.MaxBytes));
            }
            else if (dto.Workbook is not null)
            {
                throw Invalid(i, "has a workbook but is not an Excel sheet");
            }

            converted.Add(new Region(id, kind, dto.X, dto.Y, dto.Content) { Width = dto.Width, Height = dto.Height, Format = format, Image = image, Table = table, Plot = plot, Solver = solver, Foreign = foreign, Component = component, Generator = generator, Generated = generated, Workbook = workbook, Collapsed = kind == RegionKind.Section && dto.Collapsed == true, Locked = kind == RegionKind.Section && dto.Locked == true, Link = dto.Link is { Length: > 0 and <= Hyperlinks.MaxLength } link ? link : null, Excel = dto.Excel is { Component: { } rowComponent } row ? new ExcelRow(rowComponent, row.Saved, row.Imported ?? string.Empty) : null, Input = kind == RegionKind.Math && dto.Input is { Table: { } inputTable } column ? new InputColumn(inputTable, column.Index) : null, Options = options, Sketch = sketch, Control = control });
        }

        var page = PageSetup.Default;
        if (worksheet.Page is { } p)
        {
            var m = p.Margins;
            var read = new PageSetup(
                p.WidthMm ?? page.WidthMm, p.HeightMm ?? page.HeightMm,
                m?.TopMm ?? page.MarginTopMm, m?.BottomMm ?? page.MarginBottomMm,
                m?.LeftMm ?? page.MarginLeftMm, m?.RightMm ?? page.MarginRightMm);
            if (read.Validate() is { } problem)
                warnings.Add($"The page setup could not be used ({problem}); using A4 with 20 mm margins instead.");
            else
                page = read;
        }

        var settings = DocumentSettings.Default;
        if (worksheet.Settings is { } saved)
        {
            var preset = saved.UnitPreset ?? settings.UnitPreset;
            if (UnitPreferences.Presets.All(p => p.Name != preset))
            {
                warnings.Add($"Unknown unit system \"{preset}\"; using {settings.UnitPreset} instead.");
                preset = settings.UnitPreset;
            }
            var choices = saved.UnitChoices is null ? settings.UnitChoices : new UnitChoices(saved.UnitChoices);
            if (choices.Validate() is { } invalid)
            {
                warnings.Add($"The units chosen per quantity could not be used ({invalid}); using the unit system's own.");
                choices = UnitChoices.None;
            }
            var digits = saved.SignificantDigits ?? settings.SignificantDigits;
            if (digits is < 1 or > 15)
            {
                warnings.Add($"Invalid number of significant digits ({digits}); using {settings.SignificantDigits} instead.");
                digits = settings.SignificantDigits;
            }
            var places = saved.DecimalPlaces;
            if (places is < 0 or > DocumentSettings.MaxDecimalPlaces)
            {
                warnings.Add($"Invalid number of decimal places ({places}); using significant digits instead.");
                places = null;
            }
            var origin = saved.ArrayOrigin ?? 0;
            if (origin is not (0 or 1))
            {
                warnings.Add($"Invalid array origin ({origin}); counting from 0 instead.");
                origin = 0;
            }
            settings = new DocumentSettings(preset, digits, places, origin) { UnitChoices = choices };
            settings = ResultFormatFrom(saved, settings, warnings);
        }

        var titleBlock = TitleBlock.Empty;
        if (worksheet.TitleBlock is { } tb)
        {
            string Field(string? value, string name)
            {
                if (value is null)
                    return string.Empty;
                if (value.Length > TitleBlock.MaxFieldLength)
                    throw new WorksheetFileException($"The title block field \"{name}\" is longer than {TitleBlock.MaxFieldLength} characters.");
                return value;
            }
            titleBlock = new TitleBlock(
                Field(tb.Project, "project"), Field(tb.Title, "title"), Field(tb.Reference, "reference"),
                Field(tb.Engineer, "engineer"), Field(tb.Checker, "checker"), Field(tb.Revision, "revision"), Field(tb.Date, "date"));
        }

        try
        {
            return new WorksheetLoadResult(new WorksheetDocument(converted, settings) { TitleBlock = titleBlock, PageSetup = page }, warnings);
        }
        catch (ArgumentException e)
        {
            throw new WorksheetFileException("The worksheet contains the same region twice.", e);
        }
    }

    private static bool IsValidSize(double? size) =>
        size is null || (double.IsFinite(size.Value) && size.Value >= 1 && size.Value <= MaxCoordinate);

    private static WorksheetFileException Invalid(int index, string problem) =>
        new($"Region {index + 1} of the worksheet {problem}.");

    private static void WriteEntry(ZipArchive archive, string name, byte[] content)
    {
        // Pictures are already compressed; storing them avoids wasted work.
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = EntryTimestamp;
        using var output = entry.Open();
        output.Write(content);
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = EntryTimestamp;
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    // Reads at most MaxEntryBytes, whatever size the archive claims, so a crafted file
    // cannot exhaust memory.
    private static string ReadEntry(ZipArchive archive, string name)
    {
        var bytes = ReadBinaryEntry(archive, name, MaxEntryBytes, missingMeansNotAWorksheet: true);
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException e)
        {
            throw new WorksheetFileException($"{name} is damaged.", e);
        }
    }

    private static byte[] ReadBinaryEntry(ZipArchive archive, string name, int maxBytes, bool missingMeansNotAWorksheet = false)
    {
        var matches = archive.Entries.Where(e => e.FullName == name).ToList();
        if (matches.Count == 0)
            throw new WorksheetFileException(missingMeansNotAWorksheet
                ? $"The file is not an OCP worksheet ({name} is missing)."
                : $"The worksheet is damaged: {name} is missing.");
        if (matches.Count > 1)
            throw new WorksheetFileException($"The file contains {name} more than once.");
        var entry = matches[0];
        if (entry.Length > maxBytes)
            throw new WorksheetFileException($"{name} is larger than {maxBytes / (1024 * 1024)} MB.");

        try
        {
            using var input = entry.Open();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                    throw new WorksheetFileException($"{name} is larger than {maxBytes / (1024 * 1024)} MB.");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (InvalidDataException e)
        {
            throw new WorksheetFileException($"{name} is damaged.", e);
        }
    }

    private static T Deserialize<T>(string json, string name) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json) ?? throw new WorksheetFileException($"{name} is empty.");
        }
        catch (JsonException e)
        {
            throw new WorksheetFileException($"{name} is damaged: {e.Message}", e);
        }
    }

    private sealed record ManifestDto(string? Format, int Version, string? Generator);

    private sealed record WorksheetDto(SettingsDto? Settings, TitleBlockDto? TitleBlock, PageDto? Page, List<RegionDto?>? Regions);

    private sealed record PageDto(double? WidthMm, double? HeightMm, MarginsDto? Margins);

    private sealed record MarginsDto(double? TopMm, double? BottomMm, double? LeftMm, double? RightMm);

    private sealed record FormatDto(double? FontSize, bool? Bold, bool? Italic, bool? Underline, string? FontFamily, string? Color, string? Align, string? Style, bool? EvaluationOff = null,
        string? Background = null, string? Direction = null);

    private sealed record TitleBlockDto(string? Project, string? Title, string? Reference, string? Engineer, string? Checker, string? Revision, string? Date);

    // Each result format setting only when it is not the default, so older files read as before.
    private sealed record SettingsDto(string? UnitPreset, int? SignificantDigits, int? DecimalPlaces = null, int? ArrayOrigin = null,
        string? ResultStyle = null, bool? TrailingZeros = null, int? ExponentialThreshold = null, int? ZeroThreshold = null,
        Dictionary<string, string>? UnitChoices = null, bool? ShowValues = null);

    private static SettingsDto ToDto(DocumentSettings s) => new(s.UnitPreset, s.SignificantDigits, s.DecimalPlaces, s.ArrayOrigin == 0 ? null : s.ArrayOrigin,
        s.DecimalPlaces is not null && s.DecimalStyle != Documents.ResultStyle.Decimal ? StyleName(s.DecimalStyle) : null,
        s.TrailingZeros ? true : null,
        s.ExponentialThreshold == DocumentSettings.DefaultExponentialThreshold ? null : s.ExponentialThreshold,
        s.ZeroThreshold == DocumentSettings.DefaultZeroThreshold ? null : s.ZeroThreshold,
        new Dictionary<string, string>(s.UnitChoices.Units, StringComparer.Ordinal),   // always written: none differs from the default
        s.ShowValues ? true : null);

    private static string StyleName(ResultStyle style) => style.ToString().ToLowerInvariant();

    // Mathcad's format with decimals: Decimal when the file names none, as files before it did.
    private static DocumentSettings ResultFormatFrom(SettingsDto saved, DocumentSettings settings, List<string> warnings)
    {
        var style = ResultStyle.Decimal;
        if (saved.ResultStyle is { } name)
        {
            if (Enum.TryParse<ResultStyle>(name, ignoreCase: true, out var parsed) && parsed != ResultStyle.Significant && Enum.IsDefined(parsed))
                style = parsed;
            else
                warnings.Add($"Unknown result format \"{name}\"; using Decimal instead.");
        }
        var exponential = saved.ExponentialThreshold ?? DocumentSettings.DefaultExponentialThreshold;
        if (exponential is < 0 or > DocumentSettings.MaxExponentialThreshold)
        {
            warnings.Add($"Invalid exponential threshold ({exponential}); using {DocumentSettings.DefaultExponentialThreshold} instead.");
            exponential = DocumentSettings.DefaultExponentialThreshold;
        }
        var zero = saved.ZeroThreshold ?? DocumentSettings.DefaultZeroThreshold;
        if (zero is < 0 or > DocumentSettings.MaxZeroThreshold)
        {
            warnings.Add($"Invalid zero threshold ({zero}); using {DocumentSettings.DefaultZeroThreshold} instead.");
            zero = DocumentSettings.DefaultZeroThreshold;
        }
        return settings with { DecimalStyle = style, TrailingZeros = saved.TrailingZeros ?? false, ExponentialThreshold = exponential, ZeroThreshold = zero,
            ShowValues = saved.ShowValues ?? false };
    }

    private sealed record RegionDto(string? Id, string? Kind, double X, double Y, double? Width, double? Height, FormatDto? Format, string? Image, PlotDto? Plot, SolverDto? Solver, ForeignDto? Foreign, TableDto? Table, string? Content, ExcelRowDto? Excel = null, WorkbookDto? Workbook = null, bool? Collapsed = null, InputDto? Input = null, ComponentDto? Component = null, GeneratorDto? Generator = null, GeneratedDto? Generated = null, string?[]? Options = null, SketchDto? Sketch = null, string? OptionsStyle = null, ControlDto? Control = null, bool? Locked = null, string? Link = null);

    private sealed record ControlDto(string? Kind, double? Min, double? Max, double? Step, string? Unit);

    private sealed record GeneratorDto(string? Plugin, string? Type, int? Version, string? PluginVersion, string? Signature);

    private sealed record GeneratedDto(string? Section, string? Input);

    // Fields this version does not know are kept in Unknown and written back as they were.
    private sealed record ComponentDto(string? Plugin, string? Type, int? Version, string? PluginVersion, string? Name, bool? Collapsed, Dictionary<string, string>? Values)
    {
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    private sealed record InputDto(string? Table, int Index);

    private sealed record ExcelRowDto(string? Component, string? Saved, string? Imported);

    private sealed record WorkbookDto(string? File, string? Component, string? Hash);

    private sealed record ForeignDto(string? Format, string? Xml, string? Preview, string? Name, string? Value, string? Live = null);

    private sealed record SolverDto(string? Equation, string? Variable, string? ResultName, string? Mode, string? Method,
        string? Guess, string? SecondGuess, string? Lower, string? Upper, double? Tolerance, int? MaxIterations, string? DisplayUnit = null,
        string? Objective = null, bool? Maximize = null, string? Constraints = null, string? Choices = null,
        string? SweepName = null, string? SweepFrom = null, string? SweepTo = null, int? SweepSteps = null, bool? Sensitivity = null);

    private static SolverDto ToDto(SolverData s) => new(
        s.Equation, s.Variable, s.ResultName, SolverData.Name(s.Mode), SolverData.Name(s.Method),
        Empty(s.Guess), Empty(s.SecondGuess), Empty(s.Lower), Empty(s.Upper),
        s.Tolerance == SolverData.DefaultTolerance ? null : s.Tolerance,
        s.MaxIterations == SolverData.DefaultMaxIterations ? null : s.MaxIterations, Empty(s.DisplayUnit),
        Empty(s.Objective), s.Maximize ? true : null, Empty(s.Constraints), Empty(s.Choices),
        Empty(s.SweepName), Empty(s.SweepFrom), Empty(s.SweepTo), s.HasSweep ? s.SweepSteps : null, s.Sensitivity ? true : null);

    private static string? Empty(string text) => text.Length == 0 ? null : text;

    // Null for an unknown mode or method; other fields are checked by SolverData.Validate.
    private static SolverData? FromDto(SolverDto s) =>
        SolverData.ParseMode(s.Mode) is { } mode && SolverData.ParseMethod(s.Method) is { } method
            ? new SolverData(s.Equation ?? string.Empty, s.Variable ?? string.Empty, s.ResultName is { Length: > 0 } name ? name : null, mode, method,
                s.Guess ?? string.Empty, s.SecondGuess ?? string.Empty, s.Lower ?? string.Empty, s.Upper ?? string.Empty,
                s.Tolerance ?? SolverData.DefaultTolerance, s.MaxIterations ?? SolverData.DefaultMaxIterations)
            {
                DisplayUnit = s.DisplayUnit ?? string.Empty,
                Objective = s.Objective ?? string.Empty,
                Maximize = s.Maximize == true,
                Constraints = s.Constraints ?? string.Empty,
                Choices = s.Choices ?? string.Empty,
                SweepName = s.SweepName ?? string.Empty,
                SweepFrom = s.SweepFrom ?? string.Empty,
                SweepTo = s.SweepTo ?? string.Empty,
                SweepSteps = s.SweepSteps ?? SolverData.DefaultSweepSteps,
                Sensitivity = s.Sensitivity == true,
            }
            : null;

    private sealed record PlotDto(string? Mode, string? Variable, string? From, string? To, int? Samples, string? XData, List<SeriesDto?>? Series, string? Title, string? XLabel, string? YLabel,
        string? Style = null, bool? PositiveBelow = null, JsonElement? Options = null,
        string? Variable2 = null, string? From2 = null, string? To2 = null, int? Samples2 = null);

    private sealed record SeriesDto(string? Expression, string? Label, string? X = null, JsonElement? Style = null);

    private static PlotDto ToDto(PlotData p) => new(
        p.Mode switch { PlotMode.Data => "data", PlotMode.Parametric => "parametric", PlotMode.Surface => "surface", _ => "function" },
        p.Variable, p.From, p.To, p.Samples, p.XData.Length == 0 ? null : p.XData,
        p.Series.Select(s => (SeriesDto?)new SeriesDto(s.Expression, s.Label, s.X, PlotJson.ToElement(s.Style))).ToList(),
        p.Title, p.XLabel, p.YLabel,
        p.Style == PlotStyle.Chart ? null : PlotStyles.Name(p.Style), p.PositiveBelow ? true : null, PlotJson.ToElement(p.Options),
        p.Mode == PlotMode.Surface ? p.Variable2 : null, p.Mode == PlotMode.Surface ? p.From2 : null, p.Mode == PlotMode.Surface ? p.To2 : null,
        p.Mode == PlotMode.Surface ? p.Samples2 : null);

    // Null for an unknown mode; other fields are checked by PlotData.Validate.
    private static PlotData? FromDto(PlotDto p)
    {
        PlotMode? mode = p.Mode switch { null or "function" => PlotMode.Function, "data" => PlotMode.Data, "parametric" => PlotMode.Parametric, "surface" => PlotMode.Surface, _ => null };
        if (mode is null)
            return null;
        PlotOptions? options;
        List<PlotSeries> series;
        try
        {
            options = PlotJson.From<PlotOptions>(p.Options);
            series = (p.Series ?? []).Select(s => new PlotSeries(s?.Expression ?? string.Empty, s?.Label) { X = s?.X, Style = PlotJson.From<PlotSeriesStyle>(s?.Style) }).ToList();
        }
        catch (FormatException)
        {
            return null;
        }
        if (PlotStyles.Parse(p.Style) is null)
            return null;
        return new PlotData(mode.Value, p.Variable ?? string.Empty, p.From ?? string.Empty, p.To ?? string.Empty,
            p.Samples ?? PlotData.DefaultSamples, p.XData ?? string.Empty, series, p.Title, p.XLabel, p.YLabel)
        {
            Style = PlotStyles.Parse(p.Style) ?? PlotStyle.Chart,
            PositiveBelow = p.PositiveBelow == true,
            Options = options,
            Variable2 = p.Variable2,
            From2 = p.From2,
            To2 = p.To2,
            Samples2 = p.Samples2 ?? PlotData.DefaultSurfaceSamples,
        };
    }

    private sealed record TableDto(string? Name, bool? Header, List<List<string?>?>? Cells);

    private static string KindName(RegionKind kind) => kind switch
    {
        RegionKind.Math => "math",
        RegionKind.Text => "text",
        RegionKind.Image => "image",
        RegionKind.Table => "table",
        RegionKind.Plot => "plot",
        RegionKind.Sketch => "sketch",
        RegionKind.Solver => "solver",
        RegionKind.Foreign => "foreign",
        RegionKind.Program => "program",
        RegionKind.Script => "script",
        RegionKind.Excel => "excel",
        RegionKind.Section => "section",
        RegionKind.Component => "component",
        _ => "pagebreak",
    };
}
