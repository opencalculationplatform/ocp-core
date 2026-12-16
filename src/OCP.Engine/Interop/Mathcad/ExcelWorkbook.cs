using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OCP.Engine.Interop.Mathcad;

/// <summary>
/// The workbook inside a Mathcad Excel component: its cells as Excel last calculated them, and
/// its formulas. The component stores an OLE compound file whose "Package" stream is an
/// ordinary .xlsx. Any file that cannot be read gives no workbook rather than an error.
/// </summary>
public sealed partial class ExcelWorkbook
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private readonly Dictionary<string, Dictionary<(int Column, int Row), object>> _sheets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<(int Column, int Row), ExcelCellFormula>> _formulas = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ExcelNode> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Columns, int Rows)> _extents = new(StringComparer.OrdinalIgnoreCase);
    private string _activeSheet = string.Empty;
    private string? _unreadable;

    private ExcelWorkbook()
    {
    }

    /// <summary>The workbook in a component's embedded file; null when it cannot be read.</summary>
    public static ExcelWorkbook? Open(byte[] ole)
    {
        try
        {
            return CompoundFile.Stream(ole, "Package") is { } package ? From(package) : null;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or FormatException or ArgumentException or IndexOutOfRangeException or InvalidOperationException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>A cell, "M1" on the active sheet or "Results!B7": a double, a string, or null when empty.</summary>
    public object? Cell(string reference) =>
        Split(reference) is var (sheet, cell) && ExcelFormulaParser.CellOf(cell) is { } at ? Stored(sheet, at.Column, at.Row) : null;

    internal object? Stored(string sheet, int column, int row) =>
        _sheets.TryGetValue(sheet, out var cells) && cells.TryGetValue((column, row), out var value) ? value : null;

    internal ExcelCellFormula? Formula(string sheet, int column, int row) =>
        _formulas.TryGetValue(sheet, out var cells) && cells.TryGetValue((column, row), out var formula) ? formula : null;

    internal ExcelNode? Name(string name) => _names.GetValueOrDefault(name);

    /// <summary>The sheet's name as the workbook writes it, or null when it has no such sheet.</summary>
    internal string? SheetName(string name) => _sheets.Keys.FirstOrDefault(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The last column and row the sheet uses, where a whole-column range ends.</summary>
    internal (int Columns, int Rows) Extent(string sheet) => _extents.GetValueOrDefault(sheet, (1, 1));

    /// <summary>
    /// Why the workbook cannot be calculated here, or null when it can: every formula, worked
    /// out from the saved inputs, gives what Excel saved. Anything else keeps to the saved
    /// values, so a function that behaves differently here never gives a wrong number.
    /// </summary>
    public string? Problem
    {
        get
        {
            _check ??= new Lazy<string?>(Check);
            return _check.Value;
        }
    }

    private Lazy<string?>? _check;

    private string? Check()
    {
        if (_unreadable is { } unreadable)
            return unreadable;
        var calculation = new ExcelCalculation(this, new Dictionary<(string, int, int), object?>());
        try
        {
            foreach (var (sheet, cells) in _formulas)
            {
                foreach (var (at, _) in cells)
                {
                    var saved = Stored(sheet, at.Column, at.Row);
                    var now = calculation.Value(sheet, at.Column, at.Row);
                    if (!Agree(saved, now))
                        return $"the formula in {sheet}!{Name(at)} gives {now ?? "nothing"} here, but Excel saved {saved ?? "nothing"}";
                }
            }
            return null;
        }
        catch (ExcelUnsupportedException e)
        {
            return e.Message;
        }
    }

    private static string Name((int Column, int Row) at)
    {
        var letters = string.Empty;
        for (var column = at.Column; column > 0; column = (column - 1) / 26)
            letters = (char)('A' + (column - 1) % 26) + letters;
        return letters + at.Row.ToString(CultureInfo.InvariantCulture);
    }

    // As Excel shows them: 15 significant digits. An error is saved as no value.
    private static bool Agree(object? saved, object? now) => (saved, now) switch
    {
        (double a, double b) => Math.Abs(a - b) <= 1e-12 * Math.Max(Math.Abs(a), Math.Abs(b)) || Math.Abs(a - b) < 1e-300,
        (string a, string b) => a == b,
        (bool a, bool b) => a == b,
        (null, ExcelError or null) => true,
        (string { Length: 0 }, null) => true,
        _ => false,
    };

    /// <summary>
    /// The workbook with cells set, as <see cref="ExcelInput"/> says, ready to be read.
    /// </summary>
    internal ExcelCalculation Calculate(IEnumerable<ExcelInput> inputs)
    {
        var given = new Dictionary<(string, int, int), object?>();
        foreach (var input in inputs)
        {
            if (Split(input.Address) is not var (sheet, cell) || ExcelFormulaParser.CellOf(cell.Split(':')[0]) is not { } at || SheetName(sheet) is not { } name)
                throw new ExcelUnsupportedException($"\"{input.Address}\" is not a cell of the workbook");
            for (var row = 0; row < input.Values.GetLength(0); row++)
            {
                for (var column = 0; column < input.Values.GetLength(1); column++)
                    given[(name, at.Column + column, at.Row + row)] = input.Values[row, column];
            }
        }
        return new ExcelCalculation(this, given);
    }

    /// <summary>The block a reference covers: "A1", "Results!B7" or "D9:D12". Null when it is not one.</summary>
    internal ExcelRange? Range(string reference)
    {
        if (Split(reference) is not var (sheet, cells) || SheetName(sheet) is not { } name)
            return null;
        var corners = cells.Split(':');
        if (corners.Length > 2 || ExcelFormulaParser.CellOf(corners[0]) is not { } first || ExcelFormulaParser.CellOf(corners[^1]) is not { } last)
            return null;
        return new ExcelRange(name, first.Column, first.Row, last.Column, last.Row);
    }

    /// <summary>The numbers from a cell downwards, as far as they go; "D9:D{0}" and "D9:D12" start at D9.</summary>
    public IReadOnlyList<double> Column(string range)
    {
        var numbers = new List<double>();
        if (CellName().Match(range.Split(':')[0].Split('!')[^1].Replace("$", "")) is not { Success: true } first)
            return numbers;
        var (column, row) = (first.Groups["column"].Value, int.Parse(first.Groups["row"].Value, CultureInfo.InvariantCulture));
        var sheet = range.Contains('!') ? range[..(range.IndexOf('!') + 1)] : string.Empty;
        while (Cell($"{sheet}{column}{row++}") is double number)
            numbers.Add(number);
        return numbers;
    }

    private (string Sheet, string Cell)? Split(string reference)
    {
        var at = reference.LastIndexOf('!');
        var sheet = at < 0 ? _activeSheet : reference[..at].Trim('\'');
        return (sheet, reference[(at + 1)..].Replace("$", string.Empty).ToUpperInvariant());
    }

    private static ExcelWorkbook Read(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        XDocument? Part(string name) => zip.GetEntry(name) is { } entry && entry.Length <= PackageParts.MaxPartBytes ? PackageParts.LoadXml(Bytes(entry)) : null;

        var workbook = Part("xl/workbook.xml")?.Root ?? throw new InvalidDataException("No workbook.");
        var targets = (Part("xl/_rels/workbook.xml.rels")?.Root?.Elements() ?? [])
            .ToDictionary(r => r.Attribute("Id")?.Value ?? string.Empty, r => r.Attribute("Target")?.Value ?? string.Empty);
        var strings = (Part("xl/sharedStrings.xml")?.Root?.Elements(Main + "si") ?? [])
            .Select(si => string.Concat(si.Descendants(Main + "t").Where(t => t.Parent?.Name != Main + "rPh").Select(t => t.Value))).ToList();

        var book = new ExcelWorkbook();
        book._styles = Styles(Part("xl/styles.xml"), Part("xl/theme/theme1.xml"));
        var names = new List<string>();
        foreach (var sheet in workbook.Element(Main + "sheets")?.Elements(Main + "sheet") ?? [])
        {
            var name = sheet.Attribute("name")?.Value ?? string.Empty;
            names.Add(name);
            if (!targets.TryGetValue(sheet.Attribute(Relationship + "id")?.Value ?? string.Empty, out var target))
                continue;
            var path = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
            var part = Part(path);
            book._sheets[name] = Cells(part, strings);
            book._formulas[name] = book.Formulas(part);
            book._layouts[name] = Layout(part);
            book._sheetOrder.Add(name);
            var used = book._sheets[name].Keys.Concat(book._formulas[name].Keys).ToList();
            book._extents[name] = (used.Select(c => c.Column).DefaultIfEmpty(1).Max(), used.Select(c => c.Row).DefaultIfEmpty(1).Max());
        }
        foreach (var name in workbook.Element(Main + "definedNames")?.Elements(Main + "definedName") ?? [])
        {
            if (name.Attribute("name")?.Value is not { } key || key.StartsWith("_xlnm.", StringComparison.Ordinal) || name.Attribute("localSheetId") is not null)
                continue;
            try
            {
                book._names[key] = ExcelFormulaParser.Parse(name.Value);
            }
            catch (ExcelUnsupportedException e)
            {
                book._unreadable ??= e.Message;
            }
        }
        var active = int.TryParse(workbook.Element(Main + "bookViews")?.Element(Main + "workbookView")?.Attribute("activeTab")?.Value, out var tab) ? tab : 0;
        book._activeSheet = active >= 0 && active < names.Count ? names[active] : names.FirstOrDefault() ?? string.Empty;
        return book;
    }

    // A shared formula is written once, in its first cell; the others say which one it is.
    private Dictionary<(int Column, int Row), ExcelCellFormula> Formulas(XDocument? sheet)
    {
        var formulas = new Dictionary<(int Column, int Row), ExcelCellFormula>();
        var shared = new Dictionary<string, (ExcelNode Node, int Column, int Row)>(StringComparer.Ordinal);
        foreach (var cell in sheet?.Descendants(Main + "c") ?? [])
        {
            if (cell.Element(Main + "f") is not { } formula || ExcelFormulaParser.CellOf(cell.Attribute("r")?.Value ?? string.Empty) is not { } at)
                continue;
            var index = formula.Attribute("t")?.Value == "shared" ? formula.Attribute("si")?.Value : null;
            if (formula.Value.Length == 0 && index is not null && shared.TryGetValue(index, out var first))
            {
                formulas[at] = new ExcelCellFormula(first.Node, at.Column - first.Column, at.Row - first.Row);
                continue;
            }
            try
            {
                var node = ExcelFormulaParser.Parse(formula.Value);
                formulas[at] = new ExcelCellFormula(node, 0, 0);
                if (index is not null)
                    shared[index] = (node, at.Column, at.Row);
            }
            catch (ExcelUnsupportedException e)
            {
                _unreadable ??= e.Message;
            }
        }
        return formulas;
    }

    private static Dictionary<(int Column, int Row), object> Cells(XDocument? sheet, List<string> strings)
    {
        var cells = new Dictionary<(int Column, int Row), object>();
        foreach (var cell in sheet?.Descendants(Main + "c") ?? [])
        {
            if (ExcelFormulaParser.CellOf(cell.Attribute("r")?.Value ?? string.Empty) is not { } reference)
                continue;
            var type = cell.Attribute("t")?.Value;
            var value = cell.Element(Main + "v")?.Value;
            if (type == "inlineStr")
                cells[reference] = string.Concat(cell.Descendants(Main + "t").Select(t => t.Value));
            else if (value is null || type == "e")
                continue;
            else if (type == "s" && int.TryParse(value, out var index) && index >= 0 && index < strings.Count)
                cells[reference] = strings[index];
            else if (type == "str")
                cells[reference] = value;
            else if (type == "b")
                cells[reference] = value == "1";
            else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
                cells[reference] = number;
        }
        return cells;
    }

    private static byte[] Bytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    [GeneratedRegex(@"^(?<column>[A-Za-z]{1,3})(?<row>\d{1,7})$")]
    private static partial Regex CellName();
}

/// <summary>A cell's formula: shared formulas are one parsed text, moved by a shift.</summary>
internal sealed record ExcelCellFormula(ExcelNode Node, int ColumnShift, int RowShift);

/// <summary>Values written to a workbook from a cell downwards and to the right.</summary>
/// <param name="Address">The first cell: "Results!D5" or "B9".</param>
/// <param name="Values">By row and column: doubles, strings, or null for a blank.</param>
internal sealed record ExcelInput(string Address, object?[,] Values);
