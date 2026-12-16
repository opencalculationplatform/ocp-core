using System.Text;
using System.Text.RegularExpressions;

namespace OCP.Core.Persistence;

/// <summary>
/// A table the user brought in (steel sections, concrete grades, load tables): rows found by
/// their key (the first column, e.g. "IPE 300"), columns by their name, each with a unit. Every
/// worksheet can then ask it for a value: <c>IPE("IPE 300", "A")</c>.
/// </summary>
/// <param name="Name">The name worksheets call it by, e.g. <c>IPE</c>.</param>
/// <param name="KeyHeader">The heading of the key column, e.g. "Section".</param>
/// <param name="Columns">The other columns, in order.</param>
/// <param name="Rows">The rows: each key, with its cells as written (numbers or texts; empty for none).</param>
public sealed record LookupTable(string Name, string KeyHeader, IReadOnlyList<LookupColumn> Columns, IReadOnlyList<LookupRow> Rows);

/// <summary>A column of a <see cref="LookupTable"/>: its name ("A") and its unit as written ("cm^2"), or null for plain numbers and texts.</summary>
public sealed record LookupColumn(string Name, string? Unit);

/// <summary>A row of a <see cref="LookupTable"/>: its key, and its cells in the columns' order.</summary>
public sealed record LookupRow(string Key, IReadOnlyList<string> Cells);

/// <summary>
/// Reads and writes tables as CSV, as Excel saves them: a heading row (the key column's heading,
/// then each column's name with its unit in brackets, <c>A [cm^2]</c> or <c>A (cm²)</c>), then a row
/// per key. Fields are separated by ; , or tab (the heading row tells which); with ; or tab a
/// decimal comma is read as a point.
/// </summary>
public static partial class LookupTableFile
{
    public const string Extension = ".csv";
    public const int MaxRows = 5_000;
    public const int MaxColumns = 100;
    public const int MaxCellLength = 200;

    /// <summary>Whether <paramref name="name"/> can name a table in a formula: a letter, then letters, digits or _.</summary>
    public static bool IsName(string? name) => name is not null && NamePattern().IsMatch(name);

    /// <summary>A table's name from its file's: "IPE sections.csv" → <c>IPE_sections</c>.</summary>
    public static string NameFrom(string fileName)
    {
        var name = new StringBuilder();
        foreach (var c in Path.GetFileNameWithoutExtension(fileName))
        {
            if (char.IsLetterOrDigit(c))
                name.Append(c);
            else if (name.Length > 0 && name[^1] != '_')
                name.Append('_');
            if (name.Length >= 40)
                break;
        }
        var text = name.ToString().Trim('_');
        return text.Length > 0 && char.IsLetter(text[0]) ? text : "Table" + text;
    }

    /// <exception cref="WorksheetFileException">The text is not a table; the message says why.</exception>
    public static LookupTable Read(string name, string text)
    {
        if (!IsName(name))
            throw new WorksheetFileException($"\"{name}\" cannot name a table: a letter, then letters, digits or _.");
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Where(l => l.Trim().Trim(';', ',', '\t').Length > 0).ToList();
        if (lines.Count < 2)
            throw new WorksheetFileException("A table has a heading row and at least one row of values.");
        if (lines.Count - 1 > MaxRows)
            throw new WorksheetFileException($"A table has at most {MaxRows} rows.");
        var separator = new[] { ';', '\t', ',' }.OrderByDescending(s => lines[0].Count(c => c == s)).First();
        var heading = Fields(lines[0], separator);
        if (heading.Count < 2)
            throw new WorksheetFileException("The heading row needs the key column's heading and at least one column, separated by ; , or tab.");
        if (heading.Count - 1 > MaxColumns)
            throw new WorksheetFileException($"A table has at most {MaxColumns} columns.");

        var columns = new List<LookupColumn>();
        foreach (var cell in heading.Skip(1))
        {
            var match = Heading().Match(cell);
            var column = match.Success
                ? new LookupColumn(match.Groups["name"].Value.Trim(), match.Groups["unit"].Value.Trim() is { Length: > 0 } unit ? unit : null)
                : new LookupColumn(cell.Trim(), null);
            if (column.Name.Length == 0)
                throw new WorksheetFileException($"Column {columns.Count + 2} of the heading row has no name.");
            if (columns.Any(c => string.Equals(c.Name, column.Name, StringComparison.OrdinalIgnoreCase)))
                throw new WorksheetFileException($"Two columns are called \"{column.Name}\".");
            columns.Add(column);
        }

        var rows = new List<LookupRow>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < lines.Count; i++)
        {
            var fields = Fields(lines[i], separator);
            var key = fields[0].Trim();
            if (key.Length == 0)
                throw new WorksheetFileException($"Row {i + 1} has no key in its first column.");
            if (!keys.Add(KeyOf(key)))
                throw new WorksheetFileException($"\"{key}\" is the key of two rows.");
            if (fields.Count - 1 > columns.Count)
                throw new WorksheetFileException($"Row {i + 1} (\"{key}\") has more cells than the heading row has columns.");
            var cells = fields.Skip(1).Select(f => f.Trim()).Concat(Enumerable.Repeat(string.Empty, columns.Count - (fields.Count - 1))).ToList();
            if (cells.Any(c => c.Length > MaxCellLength) || key.Length > MaxCellLength)
                throw new WorksheetFileException($"A cell of row {i + 1} is longer than {MaxCellLength} characters.");
            if (separator != ',')
                cells = cells.Select(c => DecimalComma().IsMatch(c) ? c.Replace(',', '.') : c).ToList();
            rows.Add(new LookupRow(key, cells));
        }
        return new LookupTable(name, heading[0].Trim(), columns, rows);
    }

    /// <summary>The table as CSV, with ; between fields: what is kept in the user's tables folder.</summary>
    public static string Write(LookupTable table)
    {
        static string Field(string text) => text.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(';', new[] { Field(table.KeyHeader) }.Concat(table.Columns.Select(c => Field(c.Unit is null ? c.Name : $"{c.Name} [{c.Unit}]")))));
        foreach (var row in table.Rows)
            csv.AppendLine(string.Join(';', new[] { Field(row.Key) }.Concat(row.Cells.Select(Field))));
        return csv.ToString();
    }

    /// <summary>A key as rows are found by: without spaces, in any case ("ipe300" finds "IPE 300").</summary>
    public static string KeyOf(string key) => string.Concat(key.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    // The fields of a CSV line; a field in quotes may hold the separator, "" a quote.
    private static List<string> Fields(string line, char separator)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"' && field.ToString().Trim().Length == 0)
            {
                field.Clear();
                quoted = true;
            }
            else if (c == separator)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(c);
            }
        }
        fields.Add(field.ToString());
        while (fields.Count > 1 && fields[^1].Trim().Length == 0)
            fields.RemoveAt(fields.Count - 1);   // trailing separators, as Excel leaves them
        return fields;
    }

    [GeneratedRegex(@"^\p{L}[\p{L}\p{N}_]{0,40}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^(?<name>.*?)\s*[\[(](?<unit>[^\])]*)[\])]\s*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^-?[0-9]+,[0-9]+$")]
    private static partial Regex DecimalComma();
}
