using OCP.Core.Formatting;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OCP.Engine.Interop.Mathcad;

/// <summary>A cell of a sheet as shown. Only cells with something to show are listed.</summary>
/// <param name="Text">What Excel would show, formatted.</param>
/// <param name="Color">The text colour as RRGGBB; null for the default.</param>
/// <param name="Fill">The background as RRGGBB; null for none.</param>
/// <param name="Align">"left", "center" or "right".</param>
public sealed record ExcelViewCell(int Column, int Row, string Address, string Text, bool Bold, bool Italic, string? Color, string? Fill, string Align, double? FontSize, int ColumnSpan, int RowSpan);

/// <summary>A sheet as shown: sizes in pixels, then its cells. Hidden columns and rows have size 0.</summary>
public sealed record ExcelSheetView(string Name, IReadOnlyList<double> ColumnWidths, IReadOnlyList<double> RowHeights, IReadOnlyList<ExcelViewCell> Cells)
{
    /// <summary>The rows of text within a width and height, as a report prints them.</summary>
    public IReadOnlyList<IReadOnlyList<string>> TextWithin(double width, double height)
    {
        int Fit(IReadOnlyList<double> sizes, double room)
        {
            var (count, used) = (0, 0.0);
            while (count < sizes.Count && used + sizes[count] <= room)
                used += sizes[count++];
            return Math.Max(1, count);
        }

        var (columns, rows) = (Fit(ColumnWidths, width), Fit(RowHeights, height));
        var text = new string[rows][];
        for (var r = 0; r < rows; r++)
            text[r] = Enumerable.Repeat(string.Empty, columns).ToArray();
        foreach (var cell in Cells.Where(c => c.Row <= rows && c.Column <= columns))
            text[cell.Row - 1][cell.Column - 1] = cell.Text;

        // Rows that are empty at the end print as nothing.
        var last = rows;
        while (last > 1 && text[last - 1].All(t => t.Length == 0))
            last--;
        return text.Take(last).ToList();
    }
}

/// <summary>A sheet of an Excel region as it stands, and why its values may not be current.</summary>
/// <param name="Active">The sheet Excel last showed.</param>
/// <param name="Note">Why these are the values Excel saved, not calculated with the inputs; null when they are calculated.</param>
public sealed record ExcelRegionView(IReadOnlyList<ExcelSheetView> Sheets, string Active, string? Note)
{
    public ExcelSheetView? ActiveSheet => Sheets.FirstOrDefault(s => s.Name == Active) ?? Sheets.FirstOrDefault();
}

/// <summary>How a cell is drawn, from the workbook's styles.</summary>
internal sealed record ExcelCellStyle(bool Bold, bool Italic, string? Color, string? Fill, string? Align, double? FontSize, string? Format);

/// <summary>What a sheet needs to be shown, beyond its values.</summary>
internal sealed class ExcelSheetLayout
{
    public Dictionary<(int Column, int Row), int> Styles { get; } = [];

    public Dictionary<int, double> Columns { get; } = [];

    public Dictionary<int, double> Rows { get; } = [];

    public HashSet<int> HiddenColumns { get; } = [];

    public HashSet<int> HiddenRows { get; } = [];

    public List<(int FirstColumn, int FirstRow, int LastColumn, int LastRow)> Merges { get; } = [];

    public double DefaultColumn { get; set; } = 64;

    public double DefaultRow { get; set; } = 20;
}

public sealed partial class ExcelWorkbook
{
    private const int MaxViewColumns = 52;
    private const int MaxViewRows = 300;
    private const int MinViewColumns = 8;
    private const int MinViewRows = 16;
    private static readonly XNamespace Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private readonly Dictionary<string, ExcelSheetLayout> _layouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _sheetOrder = [];
    private List<ExcelCellStyle> _styles = [];

    /// <summary>The sheet Excel last showed.</summary>
    public string ActiveSheet => _activeSheet;

    /// <summary>The first sheet's name, in the workbook's order.</summary>
    public IReadOnlyList<string> SheetNames => _sheetOrder;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Lazy<ExcelWorkbook?>> Cache = [];

    /// <summary>The workbook in an .xlsx file's bytes, read once for those bytes; null when they cannot be read.</summary>
    public static ExcelWorkbook? From(byte[] xlsx) => Cache.GetValue(xlsx, bytes => new Lazy<ExcelWorkbook?>(() => FromFile(bytes))).Value;

    private static ExcelWorkbook? FromFile(byte[] xlsx)
    {
        try
        {
            var book = Read(xlsx);
            book.Stamp = Convert.ToHexString(SHA256.HashData(xlsx))[..16];
            return book;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or FormatException or ArgumentException or IndexOutOfRangeException or InvalidOperationException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// A sheet's saved values as text, row by row from its first row and column (numbers written
    /// as a formula would, 0.25; TRUE/FALSE; "" when empty): the active sheet when none is named.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> Texts(string? sheet = null, int maxRows = 100_000)
    {
        var name = sheet is null ? (_sheets.ContainsKey(_activeSheet) ? _activeSheet : _sheetOrder.FirstOrDefault()) : SheetName(sheet);
        if (name is null)
            return [];
        var (columns, rows) = Extent(name);
        var texts = new List<IReadOnlyList<string>>();
        for (var row = 1; row <= Math.Min(rows, maxRows); row++)
        {
            var line = new string[columns];
            for (var column = 1; column <= columns; column++)
            {
                line[column - 1] = Stored(name, column, row) switch
                {
                    double d => d.ToString("G15", System.Globalization.CultureInfo.InvariantCulture),
                    bool b => b ? "TRUE" : "FALSE",
                    null => string.Empty,
                    var other => other.ToString() ?? string.Empty,
                };
            }
            texts.Add(line);
        }
        return texts;
    }

    /// <summary>Says which workbook this is, so what was calculated from another is not used.</summary>
    public string Stamp { get; private set; } = string.Empty;

    /// <summary>The .xlsx file inside a component's embedded file; null when it has none.</summary>
    public static byte[]? PackageOf(byte[] ole)
    {
        try
        {
            return CompoundFile.Stream(ole, "Package");
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A component's embedded file with another workbook in it; null when it cannot hold one.</summary>
    public static byte[]? WithPackage(byte[] ole, byte[] xlsx) => CompoundFile.WithStream(ole, "Package", xlsx);

    /// <summary>
    /// The workbook as Excel should open it. One embedded in Mathcad is saved with its window
    /// hidden, as Mathcad draws it itself: opened as it is, Excel shows nothing.
    /// </summary>
    public static byte[] Shown(byte[] xlsx) => WithWorkbookPart(xlsx, xml => WindowState().Replace(xml, "$1"));

    /// <summary>A workbook Excel saved, with its window as in the workbook it came from.</summary>
    public static byte[] AsEmbedded(byte[] saved, byte[] original)
    {
        if (WindowState().Match(Text(original)) is not { Success: true } state)
            return saved;
        return WithWorkbookPart(saved, xml => BookView().Replace(WindowState().Replace(xml, "$1"), $"$0{state.Groups[2].Value}", 1));

        static string Text(byte[] xlsx)
        {
            using var zip = new ZipArchive(new MemoryStream(xlsx), ZipArchiveMode.Read);
            using var reader = new StreamReader(zip.GetEntry(WorkbookPart)!.Open());
            return reader.ReadToEnd();
        }
    }

    private const string WorkbookPart = "xl/workbook.xml";

    private static byte[] WithWorkbookPart(byte[] xlsx, Func<string, string> change)
    {
        using var output = new MemoryStream();
        using (var from = new ZipArchive(new MemoryStream(xlsx), ZipArchiveMode.Read))
        using (var to = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in from.Entries)
            {
                using var target = to.CreateEntry(entry.FullName, CompressionLevel.Optimal).Open();
                using var source = entry.Open();
                if (entry.FullName == WorkbookPart)
                {
                    using var reader = new StreamReader(source);
                    target.Write(new UTF8Encoding(false).GetBytes(change(reader.ReadToEnd())));
                }
                else
                {
                    source.CopyTo(target);
                }
            }
        }
        return output.ToArray();
    }

    /// <summary>A new workbook with one empty sheet.</summary>
    public static byte[] Blank()
    {
        const string Declaration = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""";
        const string Sheets = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Relations = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string Types = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        (string Name, string Xml)[] parts =
        [
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>"""),
            ("_rels/.rels", $"""<Relationships xmlns="{Relations}"><Relationship Id="rId1" Type="{Types}/officeDocument" Target="xl/workbook.xml"/></Relationships>"""),
            ("xl/workbook.xml", $"""<workbook xmlns="{Sheets}" xmlns:r="{Types}"><sheets><sheet name="Sheet1" sheetId="1" r:id="rId1"/></sheets></workbook>"""),
            ("xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="{Relations}"><Relationship Id="rId1" Type="{Types}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>"""),
            ("xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{Sheets}"><sheetData/></worksheet>"""),
        ];
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, xml) in parts)
            {
                using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                stream.Write(Encoding.UTF8.GetBytes(Declaration + xml));
            }
        }
        return memory.ToArray();
    }

    /// <summary>
    /// Every sheet as it stands with these inputs. With none, or when the workbook cannot be
    /// calculated here, the values are those Excel saved.
    /// </summary>
    internal IReadOnlyList<ExcelSheetView> Views(ExcelCalculation? calculation) =>
        _sheetOrder.Where(_sheets.ContainsKey).Select(name => View(name, calculation)).ToList();

    private ExcelSheetView View(string sheet, ExcelCalculation? calculation)
    {
        var layout = _layouts.GetValueOrDefault(sheet) ?? new ExcelSheetLayout();
        var extent = Extent(sheet);
        var columns = Math.Min(MaxViewColumns, Math.Max(MinViewColumns, Math.Max(extent.Columns, layout.Merges.Select(m => m.LastColumn).DefaultIfEmpty(0).Max())));
        var rows = Math.Min(MaxViewRows, Math.Max(MinViewRows, Math.Max(extent.Rows, layout.Merges.Select(m => m.LastRow).DefaultIfEmpty(0).Max())));

        var widths = Enumerable.Range(1, columns).Select(c => layout.HiddenColumns.Contains(c) ? 0 : layout.Columns.GetValueOrDefault(c, layout.DefaultColumn)).ToList();
        var heights = Enumerable.Range(1, rows).Select(r => layout.HiddenRows.Contains(r) ? 0 : layout.Rows.GetValueOrDefault(r, layout.DefaultRow)).ToList();

        var covered = new HashSet<(int, int)>();
        var spans = new Dictionary<(int, int), (int Columns, int Rows)>();
        foreach (var (firstColumn, firstRow, lastColumn, lastRow) in layout.Merges)
        {
            spans[(firstColumn, firstRow)] = (lastColumn - firstColumn + 1, lastRow - firstRow + 1);
            for (var c = firstColumn; c <= lastColumn; c++)
            {
                for (var r = firstRow; r <= lastRow; r++)
                {
                    if ((c, r) != (firstColumn, firstRow))
                        covered.Add((c, r));
                }
            }
        }

        var cells = new List<ExcelViewCell>();
        for (var row = 1; row <= rows; row++)
        {
            for (var column = 1; column <= columns; column++)
            {
                if (covered.Contains((column, row)))
                    continue;
                var style = layout.Styles.TryGetValue((column, row), out var index) && index >= 0 && index < _styles.Count ? _styles[index] : null;
                var value = Shown(sheet, column, row, calculation);
                var span = spans.TryGetValue((column, row), out var merged) ? merged : (Columns: 1, Rows: 1);
                if (value is null && style?.Fill is null && span == (1, 1))
                    continue;
                cells.Add(new ExcelViewCell(column, row, Name((column, row)), Text(value, style?.Format), style?.Bold ?? false, style?.Italic ?? false,
                    style?.Color, style?.Fill, style?.Align ?? (value is double ? "right" : "left"), style?.FontSize, span.Columns, span.Rows));
            }
        }
        return new ExcelSheetView(sheet, widths, heights, cells);
    }

    private object? Shown(string sheet, int column, int row, ExcelCalculation? calculation)
    {
        if (calculation is null)
            return Stored(sheet, column, row);
        try
        {
            return calculation.Value(sheet, column, row);
        }
        catch (ExcelUnsupportedException)
        {
            return Stored(sheet, column, row);
        }
    }

    private static string Text(object? value, string? format) => value switch
    {
        null => string.Empty,
        double number => Number(number, format),
        bool flag => flag ? "TRUE" : "FALSE",
        ExcelError error => error.Code,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    // The common number formats: decimals, thousands, percent and a literal after the number.
    private static string Number(double number, string? format)
    {
        if (format is null or "General" or "@")
            return General(number);
        var section = format.Split(';')[0];
        var plain = Literals().Replace(section, string.Empty).Replace("\\", string.Empty, StringComparison.Ordinal).Trim();
        if (!plain.Contains('0') && !plain.Contains('#'))
            return General(number);
        if (plain.Contains('E', StringComparison.OrdinalIgnoreCase))
        {
            var mantissa = plain.Split('E', 'e')[0];
            return number.ToString($"{mantissa.Replace(",", "", StringComparison.Ordinal)}E+00", CultureInfo.InvariantCulture);
        }
        var percent = plain.Contains('%');
        var dot = plain.IndexOf('.');
        var decimals = dot < 0 ? 0 : plain[(dot + 1)..].TakeWhile(c => c is '0' or '#').Count();
        var thousands = plain.Contains(',');
        var text = (percent ? number * 100 : number).ToString((thousands ? "N" : "F") + decimals, CultureInfo.InvariantCulture);
        var quoted = string.Concat(Literals().Matches(section).Select(m => m.Value.Trim('"')));
        return text + (percent ? "%" : string.Empty) + quoted;
    }

    private static string General(double number)
    {
        if (number == Math.Floor(number) && Math.Abs(number) < 1e11)
            return number.ToString("0", CultureInfo.InvariantCulture);
        var magnitude = Math.Abs(number);
        return magnitude is >= 1e11 or < 1e-4
            ? number.ToString("0.#####E+00", CultureInfo.InvariantCulture)
            : DecimalRounding.Round(number, Math.Clamp(9 - (int)Math.Floor(Math.Log10(magnitude)), 0, 15)).ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private static ExcelSheetLayout Layout(XDocument? sheet)
    {
        var layout = new ExcelSheetLayout();
        if (sheet?.Root is not { } root)
            return layout;
        if (root.Element(Main + "sheetFormatPr") is { } defaults)
        {
            if (Number(defaults.Attribute("defaultColWidth")) is { } width)
                layout.DefaultColumn = ColumnPixels(width);
            if (Number(defaults.Attribute("defaultRowHeight")) is { } height)
                layout.DefaultRow = height * 4 / 3;
        }
        foreach (var column in root.Element(Main + "cols")?.Elements(Main + "col") ?? [])
        {
            if (!int.TryParse(column.Attribute("min")?.Value, out var min) || !int.TryParse(column.Attribute("max")?.Value, out var max))
                continue;
            for (var c = min; c <= Math.Min(max, MaxViewColumns); c++)
            {
                if (Number(column.Attribute("width")) is { } width)
                    layout.Columns[c] = ColumnPixels(width);
                if (column.Attribute("hidden")?.Value == "1")
                    layout.HiddenColumns.Add(c);
            }
        }
        foreach (var row in root.Element(Main + "sheetData")?.Elements(Main + "row") ?? [])
        {
            if (!int.TryParse(row.Attribute("r")?.Value, out var number) || number > MaxViewRows)
                continue;
            if (Number(row.Attribute("ht")) is { } height)
                layout.Rows[number] = height * 4 / 3;
            if (row.Attribute("hidden")?.Value == "1")
                layout.HiddenRows.Add(number);
        }
        foreach (var cell in root.Descendants(Main + "c"))
        {
            if (ExcelFormulaParser.CellOf(cell.Attribute("r")?.Value ?? string.Empty) is { } at && int.TryParse(cell.Attribute("s")?.Value, out var style))
                layout.Styles[at] = style;
        }
        foreach (var merge in root.Element(Main + "mergeCells")?.Elements(Main + "mergeCell") ?? [])
        {
            var corners = (merge.Attribute("ref")?.Value ?? string.Empty).Split(':');
            if (corners.Length == 2 && ExcelFormulaParser.CellOf(corners[0]) is { } first && ExcelFormulaParser.CellOf(corners[1]) is { } last)
                layout.Merges.Add((first.Column, first.Row, last.Column, last.Row));
        }
        return layout;
    }

    private static double ColumnPixels(double width) => Math.Round(width * 7 + 5);

    private static double? Number(XAttribute? attribute) =>
        double.TryParse(attribute?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static List<ExcelCellStyle> Styles(XDocument? styles, XDocument? theme)
    {
        if (styles?.Root is not { } root)
            return [];

        var palette = theme?.Descendants(Drawing + "clrScheme").FirstOrDefault()?.Elements()
            .Select(e => (e.Element(Drawing + "srgbClr")?.Attribute("val") ?? e.Element(Drawing + "sysClr")?.Attribute("lastClr"))?.Value)
            .ToList() ?? [];
        // A theme's colours come dark first; cells count light first.
        if (palette.Count >= 4)
            (palette[0], palette[1], palette[2], palette[3]) = (palette[1], palette[0], palette[3], palette[2]);

        string? Color(XElement? color)
        {
            if (color is null)
                return null;
            string? rgb = null;
            if (color.Attribute("rgb")?.Value is { Length: 8 } argb)
                rgb = argb[2..];
            else if (int.TryParse(color.Attribute("theme")?.Value, out var index) && index >= 0 && index < palette.Count)
                rgb = palette[index];
            if (rgb is not { Length: 6 })
                return null;
            return Number(color.Attribute("tint")) is { } tint ? Tinted(rgb, tint) : rgb.ToUpperInvariant();
        }

        var formats = (root.Element(Main + "numFmts")?.Elements(Main + "numFmt") ?? [])
            .Where(f => f.Attribute("numFmtId") is not null && f.Attribute("formatCode") is not null)
            .GroupBy(f => f.Attribute("numFmtId")!.Value)
            .ToDictionary(g => g.Key, g => g.First().Attribute("formatCode")!.Value);
        var fonts = root.Element(Main + "fonts")?.Elements(Main + "font").ToList() ?? [];
        var fills = root.Element(Main + "fills")?.Elements(Main + "fill").ToList() ?? [];

        var result = new List<ExcelCellStyle>();
        foreach (var xf in root.Element(Main + "cellXfs")?.Elements(Main + "xf") ?? [])
        {
            var font = int.TryParse(xf.Attribute("fontId")?.Value, out var f) && f >= 0 && f < fonts.Count ? fonts[f] : null;
            var fill = int.TryParse(xf.Attribute("fillId")?.Value, out var g) && g >= 0 && g < fills.Count ? fills[g].Element(Main + "patternFill") : null;
            var id = xf.Attribute("numFmtId")?.Value ?? "0";
            var format = formats.GetValueOrDefault(id) ?? id switch
            {
                "1" => "0",
                "2" => "0.00",
                "3" => "#,##0",
                "4" => "#,##0.00",
                "9" => "0%",
                "10" => "0.00%",
                "11" => "0.00E+00",
                _ => null,
            };
            result.Add(new ExcelCellStyle(
                font?.Element(Main + "b") is not null,
                font?.Element(Main + "i") is not null,
                Color(font?.Element(Main + "color")),
                fill?.Attribute("patternType")?.Value is "solid" ? Color(fill.Element(Main + "fgColor")) : null,
                xf.Element(Main + "alignment")?.Attribute("horizontal")?.Value is { } align and ("left" or "center" or "right") ? align : null,
                Number(font?.Element(Main + "sz")?.Attribute("val")),
                format));
        }
        return result;
    }

    // Excel's tint: towards white when positive, towards black when negative.
    private static string Tinted(string rgb, double tint)
    {
        int Channel(int at)
        {
            var value = int.Parse(rgb.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var tinted = tint >= 0 ? value + (255 - value) * tint : value * (1 + tint);
            return (int)Math.Clamp(Math.Round(tinted), 0, 255);
        }

        return $"{Channel(0):X2}{Channel(2):X2}{Channel(4):X2}";
    }

    [GeneratedRegex("\"[^\"]*\"")]
    private static partial Regex Literals();

    [GeneratedRegex("""(<workbookView\b[^>]*?)(\s+visibility="[^"]*")""")]
    private static partial Regex WindowState();

    [GeneratedRegex(@"<workbookView\b")]
    private static partial Regex BookView();
}
