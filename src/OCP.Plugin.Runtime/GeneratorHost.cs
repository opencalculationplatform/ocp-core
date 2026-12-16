using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Units;
using OCP.Engine.Worksheet;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>
/// Writes plugins' generated sections into worksheets, and writes them again when their inputs
/// change. A generated section is ordinary content: a section region (the fold), the input
/// formulas the user edits, and what the plugin wrote from them — headings, text, formulas
/// with a note beside them, drawings, tables and nested sections — laid out top to bottom
/// and moved to the next page when they would cross the bottom of one.
/// </summary>
public sealed partial class GeneratorHost(PluginManager manager)
{
    // Room for what is written, in device-independent pixels.
    // A section reads as a calculation sheet: formulas on the left, and one reference column at
    // the right margin for the inputs' labels, the clauses and the notes.
    private const double Gap = 4, NoteGap = 12, Indent = 18, NoteColumnWidth = 224;

    // Type, in points: body text a little smaller than the formulas, notes smaller still.
    private const double TextSize = 10, NoteSize = 8.5, HeadingSize = 11.5;

    // Measured on the page: a formula on one line is 35 DIP tall, one with a fraction 42.
    private const double FormulaLine = 35, FractionLine = 42;

    private const string NoteInk = "#6B7280", HeadingInk = "#1F3B63", ErrorInk = "#B3261E", NoticeInk = "#9A3412";

    /// <summary>
    /// A new section of a generator with its inputs (defaults, or the LaTeX values given),
    /// at (<paramref name="x"/>, <paramref name="y"/>). What the plugin writes from the inputs
    /// follows at the next <see cref="Refresh"/>, once the inputs are calculated.
    /// </summary>
    /// <returns>The regions, and the height to make room for.</returns>
    /// <exception cref="ArgumentException">The plugin has no such generator, or a value is not one of its inputs.</exception>
    public (IReadOnlyList<Region> Regions, double Height) NewSection(string pluginId, string typeId, double x, double y, IReadOnlyDictionary<string, string>? values = null)
    {
        var generator = manager.Contributions.Generator(pluginId, typeId)
            ?? throw new ArgumentException($"The plugin {pluginId} has no generator \"{typeId}\".");
        var d = generator.Descriptor;
        foreach (var key in values?.Keys ?? [])
            if (d.Inputs.All(i => i.Key != key))
                throw new ArgumentException($"The generator {typeId} has no input \"{key}\".");
        var section = new Region(RegionId.New(), RegionKind.Section, x, y, d.DisplayName)
        {
            Height = Sections.BarHeight + 40 * d.Inputs.Count + 40,
            Generator = new GeneratorData(pluginId, typeId, d.Version, string.Empty) { PluginVersion = VersionOf(pluginId) },
        };
        var regions = new List<Region> { section };
        var top = y + Sections.BarHeight + Gap;
        foreach (var input in d.Inputs)
        {
            var value = values?.GetValueOrDefault(input.Key) ?? input.DefaultLatex;
            regions.Add(new Region(RegionId.New(), RegionKind.Math, x + Indent, top, $@"{input.Name}\coloneq {value}")
            {
                Generated = new GeneratedTag(section.Id, input.Key),
                Options = OptionsOf(input),
            });
            top += 40;
        }
        return (regions, section.Height!.Value + Gap);
    }

    /// <summary>
    /// Writes again every generated section whose inputs' values changed since it was last
    /// written (or that was never written), each as one undo step. Sections whose plugin is
    /// missing are left as they are.
    /// </summary>
    /// <returns>Whether anything was written.</returns>
    public bool Refresh(WorksheetEditor editor, IReadOnlyDictionary<RegionId, RegionResult> results)
    {
        // Not while a formula is being typed: the half-typed value is no input to write a
        // section from, and rewriting would take the formula from under the user's cursor.
        // The page reports when the user leaves it, and the sections are written then.
        if (editor.ContentEditing is not null)
            return false;
        var changed = false;
        var page = PageGeometry.From(editor.Document.PageSetup);
        foreach (var section in editor.Document.Regions.Where(r => r.Generator is not null).ToList())
        {
            var data = section.Generator!;
            if (manager.Contributions.Generator(data.Plugin, data.Type) is not { } generator)
                continue;
            var inputs = editor.Document.Regions.Where(r => r.Generated is { IsInput: true } tag && tag.Section == section.Id).ToList();
            // Inputs a newer plugin has (or one deleted): added with their defaults under the others,
            // and calculated before the section is written again.
            var missing = generator.Descriptor.Inputs.Where(d => inputs.All(r => r.Generated!.Input != d.Key)).ToList();
            if (missing.Count > 0)
            {
                var x = inputs.Count > 0 ? inputs.Min(r => r.X) : section.X + Indent;
                var y = inputs.Count > 0 ? inputs.Max(r => r.Y) + 40 : section.Y + Sections.BarHeight + Gap;
                changed |= editor.AddGenerated(missing.Select((d, i) => new Region(RegionId.New(), RegionKind.Math, x, y + 40 * i, $@"{d.Name}\coloneq {d.DefaultLatex}")
                {
                    Generated = new GeneratedTag(section.Id, d.Key),
                    Options = OptionsOf(d),
                }).ToList());
                continue;
            }
            var (input, signature, errors) = Read(generator.Descriptor, data.Plugin, inputs, results);
            // The plugin's choices for its inputs, as drop-down lists (written too into sections
            // from before the lists, or from an older plugin).
            var inputOptions = inputs
                .Select(r => (r.Id, Expected: generator.Descriptor.Inputs.FirstOrDefault(i => i.Key == r.Generated!.Input) is { } definition ? OptionsOf(definition) : null, r.Options))
                .Where(o => o.Expected is not null && !Equals(o.Expected, o.Options))
                .ToDictionary(o => o.Id, o => o.Expected);
            if (signature is null || signature == data.Signature && inputOptions.Count == 0)
                continue;   // not calculated yet, or nothing changed

            GeneratedSection written;
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                written = errors.Count > 0 ? GeneratedSection.Failure(generator.Descriptor.DisplayName, [.. errors]) : generator.Generate(input!, CancellationToken.None);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                manager.Log.Write(data.Plugin, PluginLogLevel.Error, "Generator {Type} failed: {Message}", e, data.Type, e.Message);
                written = GeneratedSection.Failure(generator.Descriptor.DisplayName, $"The plugin failed to write this section: {e.Message}");
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }

            var (outputs, bottom) = Layout(section, inputs, generator.Descriptor, written, page);
            var height = Math.Max(bottom + Gap - section.Y, Sections.BarHeight + 20);
            changed |= editor.ReplaceGenerated(section.Id, written.Title, signature, VersionOf(data.Plugin), height, outputs, inputOptions);
        }
        return changed;
    }

    // An input's choices as a drop-down list: its options, as texts; null when it has none.
    private static ChoiceList? OptionsOf(GeneratorInputDefinition input) =>
        input.Kind == GeneratorInputKind.Text && input.Options.Count > 0 ? new ChoiceList(input.Options.Select(ChoiceList.Text)) : null;

    private string? VersionOf(string pluginId) => manager.Plugins.FirstOrDefault(p => p.Id == pluginId && p.Status == PluginStatus.Active)?.Manifest?.Version;

    // The inputs' values as the worksheet calculated them; null signature while any is not calculated.
    private (GeneratorInput? Input, string? Signature, List<string> Errors) Read(GeneratorDescriptor d, string pluginId, List<Region> inputs, IReadOnlyDictionary<RegionId, RegionResult> results)
    {
        var quantities = new Dictionary<string, Quantity>(StringComparer.Ordinal);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var errors = new List<string>();
        var signature = new StringBuilder();
        foreach (var definition in d.Inputs)
        {
            var region = inputs.FirstOrDefault(r => r.Generated!.Input == definition.Key);
            if (region is null)
            {
                errors.Add($"The input \"{definition.Label}\" was deleted: undo, or insert the section again.");
                signature.Append(definition.Key).Append("=deleted;");
                continue;
            }
            if (!results.TryGetValue(region.Id, out var result))
                return (null, null, errors);
            var line = result.Line;
            if (region.Format.EvaluationOff || result.HasErrors || line is null)
            {
                errors.Add($"{definition.Label}: the formula has an error; correct it to update this section.");
                signature.Append(definition.Key).Append("=error:").Append(region.Content).Append(';');
                continue;
            }
            switch (definition.Kind)
            {
                case GeneratorInputKind.Text when line.Text is { } text:
                    if (definition.Options.Count > 0 && !definition.Options.Contains(text))
                        errors.Add($"{definition.Label}: \"{text}\" is not one of {string.Join(", ", definition.Options.Take(12))}{(definition.Options.Count > 12 ? ", …" : string.Empty)}.");
                    texts[definition.Key] = text;
                    signature.Append(definition.Key).Append("=\"").Append(text).Append("\";");
                    break;
                case GeneratorInputKind.Quantity or GeneratorInputKind.Number when line.Value is { } value:
                    var wanted = definition.Kind == GeneratorInputKind.Number ? Dimensions.None : definition.Dimension;
                    if (value.Dimension != wanted)
                        errors.Add($"{definition.Label} must be {(wanted.IsDimensionless ? "a plain number" : $"in {UnitFormatter.PreferredUnit(wanted).Symbol} or a unit of the same kind")}.");
                    quantities[definition.Key] = value;
                    signature.Append(definition.Key).Append('=').Append(value.Magnitude.ToString("R", CultureInfo.InvariantCulture)).Append(' ').Append(value.Dimension).Append(';');
                    break;
                default:
                    errors.Add($"{definition.Label} must be {(definition.Kind == GeneratorInputKind.Text ? "a text in quotes, e.g. \"IPE 300\"" : "a number or a quantity")}.");
                    signature.Append(definition.Key).Append("=wrong;");
                    break;
            }
        }
        var settings = (IPluginSettings?)manager.SettingsOf(pluginId) ?? NoSettings.Instance;
        signature.Append("|plugin ").Append(VersionOf(pluginId)).Append('|').Append(manager.SettingsOf(pluginId)?.Stamp);
        return (new GeneratorInput(quantities, texts, settings), signature.ToString(), errors);
    }

    // Labels beside the inputs, then the plugin's content below them, page by page.
    private static (List<Region> Outputs, double Bottom) Layout(Region section, List<Region> inputs, GeneratorDescriptor d, GeneratedSection written, PageGeometry page)
    {
        var outputs = new List<Region>();
        var tag = new GeneratedTag(section.Id);
        var x = section.X + Indent;
        double bottom = section.Y + Sections.BarHeight;
        foreach (var input in inputs)
        {
            var definition = d.Inputs.FirstOrDefault(i => i.Key == input.Generated!.Input);
            if (definition is null)
                continue;
            var label = definition.Label;   // its choices, if any, are its drop-down list
            var column = NoteColumn(page);
            var labelHeight = Box(NoteHeight(label, page.ContentWidth - column));
            outputs.Add(Note(tag, column, input.Y + (FormulaLine - labelHeight) / 2, label, page));
            bottom = Math.Max(bottom, input.Y + Math.Max(FormulaLine, labelHeight));
        }

        var y = bottom + Gap * 2;
        foreach (var error in written.Errors)
        {
            var text = "✗ " + error;
            outputs.Add(new Region(RegionId.New(), RegionKind.Text, x, y, text) { Generated = tag, Format = new RegionFormat(FontSize: TextSize, Color: ErrorInk), Width = Wrap(page, x) });
            y += TextHeight(text, Wrap(page, x), TextSize) + Gap;
        }
        y = Items(written.Items, x, y, tag, outputs, page);
        return (outputs, y);
    }

    private static double Items(IReadOnlyList<SheetItem> items, double x, double y, GeneratedTag tag, List<Region> outputs, PageGeometry page)
    {
        foreach (var item in items)
        {
            switch (item)
            {
                case SheetHeading heading:
                {
                    var width = Wrap(page, x);
                    var height = Box(TextHeight(heading.Text, width, HeadingSize, bold: true));
                    y = Fit(y + Gap * 2, height + FormulaLine, page);   // kept with the line after it
                    outputs.Add(new Region(RegionId.New(), RegionKind.Text, x, y, heading.Text)
                    {
                        Generated = tag,
                        Width = width,
                        Format = new RegionFormat(FontSize: HeadingSize, Bold: true, Color: HeadingInk, Style: TextStyle.Heading2),
                    });
                    y += height + Gap;
                    break;
                }
                case SheetText text:
                {
                    var width = Wrap(page, x);
                    var height = Box(TextHeight(text.Text, width, TextSize, text.Emphasis));
                    y = Fit(y, height, page);
                    outputs.Add(new Region(RegionId.New(), RegionKind.Text, x, y, text.Text)
                    {
                        Generated = tag,
                        Width = width,
                        Format = text.Emphasis ? new RegionFormat(FontSize: TextSize, Bold: true, Color: NoticeInk) : new RegionFormat(FontSize: TextSize),
                    });
                    y += height + Gap;
                    break;
                }
                case SheetFormula formula:
                {
                    var height = FormulaHeight(formula.Latex);
                    var column = NoteColumn(page);
                    var note = formula.Note is { Length: > 0 } n ? n : null;
                    // Beside the formula in the reference column, or just under it when the formula reaches the column.
                    var beside = note is not null && x + FormulaWidth(formula.Latex) + NoteGap <= column;
                    var noteHeight = note is null ? 0 : NoteHeight(note, page.ContentWidth - (beside ? column : x + Indent));
                    // A region's box is at least a line tall with its content centred in it: a note
                    // beside shares the formula's centre; one below starts where the formula ends.
                    var below = (Box(noteHeight) - noteHeight) / 2;
                    var row = note is null ? height : beside ? Math.Max(height, Box(noteHeight)) : height + noteHeight + 2;
                    y = Fit(y, row, page);
                    outputs.Add(new Region(RegionId.New(), RegionKind.Math, x, y + (beside ? (row - height) / 2 : 0), formula.Latex) { Generated = tag });
                    if (note is not null)
                        outputs.Add(beside
                            ? Note(tag, column, y + (row - Box(noteHeight)) / 2, note, page)
                            : Note(tag, x + Indent, y + height + 2 - below, note, page));
                    y += row + Gap;
                    break;
                }
                case SheetImage image when Svg(image.Svg) is { } svg:
                {
                    var (w, h) = svg.Size;
                    var available = page.ContentWidth - x;
                    if (w > available)
                        (w, h) = (available, h * available / w);
                    var caption = NoteHeight(image.Title, page.ContentWidth - x);
                    y = Fit(y, h + caption, page);
                    outputs.Add(new Region(RegionId.New(), RegionKind.Image, x, y, image.Title) { Generated = tag, Image = svg.Data, Width = w, Height = h });
                    outputs.Add(Note(tag, x, y + h + 2 - (Box(caption) - caption) / 2, image.Title, page));
                    y += h + 2 + caption + Gap * 2;
                    break;
                }
                case SheetSketch drawing when drawing.Sketch.Validate() is null:
                {
                    var width = Math.Clamp(drawing.Width, 80, Math.Max(80, page.ContentWidth - x));
                    var height = Math.Clamp(drawing.Height, 60, page.ContentHeight - 40);
                    y = Fit(y, height, page);
                    outputs.Add(new Region(RegionId.New(), RegionKind.Sketch, x, y, string.Empty) { Generated = tag, Sketch = drawing.Sketch, Width = width, Height = height });
                    y += height + 30 + Gap;   // and its Edit sketch button
                    break;
                }
                case SheetPlot chart when chart.Plot.Validate() is null:
                {
                    var height = (chart.Plot.Style == PlotStyle.Diagram ? 200 : 270) + 30;   // and its Edit plot button
                    y = Fit(y, height, page);
                    outputs.Add(new Region(RegionId.New(), RegionKind.Plot, x, y, string.Empty) { Generated = tag, Plot = chart.Plot });
                    y += height + Gap;
                    break;
                }
                case SheetTable table when Table(table) is { } data:
                {
                    var height = 24 * data.Rows + 8;
                    y = Fit(y, Math.Min(height, page.ContentHeight - 10), page);
                    outputs.Add(new Region(RegionId.New(), RegionKind.Table, x, y, string.Empty) { Generated = tag, Table = data });
                    y += height + Gap;
                    break;
                }
                case SheetGroup group:
                {
                    y = Fit(y + Gap, Sections.BarHeight + FormulaLine, page);
                    var groupRegion = new Region(RegionId.New(), RegionKind.Section, x, y, group.Title) { Generated = tag, Collapsed = group.Collapsed };
                    var end = Items(group.Items, x + Indent, y + Sections.BarHeight + Gap, tag, outputs, page);
                    outputs.Add(groupRegion with { Height = Math.Max(end - y, Sections.BarHeight + 4) });
                    y = end + Gap * 2;
                    break;
                }
            }
        }
        return y;
    }

    // A height on the next page when the item would cross the bottom of this one (and fits on a page).
    private static double Fit(double y, double height, PageGeometry page)
    {
        var pageIndex = page.PageOf(y);
        var pageEnd = (pageIndex + 1) * page.ContentHeight;
        return y + height > pageEnd - 2 && height < page.ContentHeight ? pageEnd + Gap : y;
    }

    // The reference column: its left edge, so that it ends at the right margin.
    private static double NoteColumn(PageGeometry page) => Math.Max(240, page.ContentWidth - NoteColumnWidth);

    // A note wraps at the right margin.
    private static Region Note(GeneratedTag tag, double x, double y, string text, PageGeometry page) =>
        new(RegionId.New(), RegionKind.Text, x, y, text) { Generated = tag, Format = new RegionFormat(FontSize: NoteSize, Color: NoteInk), Width = Math.Max(80, page.ContentWidth - x) };

    // The page draws every region at least a line tall (its content centred).
    private static double Box(double height) => Math.Max(FormulaLine, height);

    private static double NoteHeight(string text, double width) => TextHeight(text, Math.Max(80, width), NoteSize);

    private static double Wrap(PageGeometry page, double x) => Math.Max(200, page.ContentWidth - x);

    // The height of text wrapped in a region of this width (its padding and border take 20 DIP):
    // Segoe UI averages about half an em a character (a little more in bold), and the page sets
    // lines 1.4 em apart.
    private static double TextHeight(string text, double width, double points, bool bold = false)
    {
        var em = points * 96 / 72;
        var perLine = Math.Max(8, Math.Floor((width - 20) / (em * (bold ? 0.56 : 0.52))));
        var lines = text.Split('\n').Sum(line => Math.Max(1, Math.Ceiling(line.Length / perLine)));
        return lines * em * 1.4 + 6;
    }

    [GeneratedRegex(@"\\(?:frac|dfrac)")]
    private static partial Regex Fraction();

    [GeneratedRegex(@"\\[A-Za-z]+|[{}]|\\[,;:! ]")]
    private static partial Regex Markup();

    // A formula's height grows with fractions inside fractions, and with a root inside a
    // fraction (measured on the page: 42 DIP for one fraction, 65 for 1/(Φ + √(…))).
    private static double FormulaHeight(string latex)
    {
        var spans = Fraction().Matches(latex).Select(m => (m.Index, End: FractionEnd(latex, m.Index + m.Length))).ToList();
        if (spans.Count == 0)
            return latex.Contains(@"\sqrt", StringComparison.Ordinal) ? FormulaLine + 4 : FormulaLine;
        var depth = spans.Max(f => spans.Count(o => o.Index < f.Index && f.Index < o.End));
        var rootInside = Regex.Matches(latex, @"\\sqrt").Any(r => spans.Any(f => f.Index < r.Index && r.Index < f.End));
        return FractionLine + 14 * depth + (rootInside ? 24 : latex.Contains(@"\sqrt", StringComparison.Ordinal) ? 4 : 0);
    }

    // Where a fraction's two braced arguments end.
    private static int FractionEnd(string latex, int at)
    {
        for (var argument = 0; argument < 2 && at < latex.Length; argument++)
        {
            while (at < latex.Length && latex[at] != '{')
                at++;
            for (var depth = 0; at < latex.Length; at++)
            {
                depth += latex[at] == '{' ? 1 : latex[at] == '}' ? -1 : 0;
                if (depth == 0)
                {
                    at++;
                    break;
                }
            }
        }
        return at;
    }

    // A rough width: the characters that print, at about 9 px each (fractions counted whole, so generous).
    private static double FormulaWidth(string latex)
    {
        var greek = Regex.Matches(latex, @"\\(?:alpha|beta|gamma|delta|epsilon|eta|lambda|mu|nu|pi|rho|sigma|tau|phi|chi|psi|omega|Delta|cdot|le|ge|sqrt)").Count;
        var visible = Markup().Replace(latex, string.Empty).Length + greek;
        // plus the answer OCP prints after an "=" (a value and its unit)
        var answer = latex.Replace(@"\coloneq", string.Empty, StringComparison.Ordinal).Contains('=') ? 95 : 0;
        return Math.Min(visible * 8 + 24 + answer, 900);
    }

    private sealed record SvgDrawing(ImageData Data, (double Width, double Height) Size);

    [GeneratedRegex(@"<svg\b[^>]*?\bwidth=""(?<w>[\d.]+)""[^>]*?\bheight=""(?<h>[\d.]+)""")]
    private static partial Regex SvgSize();

    private static SvgDrawing? Svg(string svg)
    {
        if (svg.Length > 1024 * 1024)
            return null;
        var bytes = Encoding.UTF8.GetBytes(svg);
        if (ImageData.Detect(bytes) != "image/svg+xml" || SvgSize().Match(svg) is not { Success: true } size)
            return null;
        return new SvgDrawing(new ImageData("image/svg+xml", bytes),
            (double.Parse(size.Groups["w"].Value, CultureInfo.InvariantCulture), double.Parse(size.Groups["h"].Value, CultureInfo.InvariantCulture)));
    }

    private static TableData? Table(SheetTable table)
    {
        if (table.Cells.Count == 0)
            return null;
        var columns = table.Cells.Max(r => r.Count);
        var cells = table.Cells.Take(TableData.MaxRows)
            .Select(r => (IReadOnlyList<string>)r.Concat(Enumerable.Repeat(string.Empty, columns - r.Count)).Take(TableData.MaxColumns)
                .Select(c => c.Length > TableData.MaxCellLength ? c[..TableData.MaxCellLength] : c).ToList())
            .ToList();
        var data = new TableData(null, table.Header, cells);
        return data.Validate() is null ? data : null;
    }

    private sealed class NoSettings : IPluginSettings
    {
        public static NoSettings Instance { get; } = new();

        public string Get(string key) => throw new KeyNotFoundException($"The plugin declares no setting \"{key}\".");

        public IReadOnlyDictionary<string, string> Values { get; } = new Dictionary<string, string>();

        public bool IsChanged(string key) => false;
    }
}
