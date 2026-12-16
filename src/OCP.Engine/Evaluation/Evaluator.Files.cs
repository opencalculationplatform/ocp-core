using System.Globalization;
using System.Text;
using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Interop.Mathcad;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

// Mathcad's READEXCEL, READPRN and READCSV: a table of plain numbers and texts from a file,
// read only, through the worksheet's IDataFiles (see DiskDataFiles for what may be read).
public sealed partial class Evaluator
{
    private static readonly string[] ExcelExtensions = [".xlsx", ".xlsm"];
    private static readonly string[] TextExtensions = [".csv", ".txt", ".prn", ".dat", ".tsv"];

    private Value CallFileFunction(FunctionCall call, Value[] arguments, IScope scope)
    {
        var excel = call.Name == "READEXCEL";
        if (!Count(call, arguments, 1, excel ? 3 : 2))
            return Failed;
        if (TextArgument(call, arguments, 0) is not { } path)
            return Failed;
        // An empty cell becomes this: 0 unless given, as a value or a text.
        Value empty = Quantity.Dimensionless(0);
        var fillAt = excel ? 2 : 1;
        if (arguments.Length > fillAt)
        {
            if (arguments[fillAt] is not (ScalarValue or TextValue))
                return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' fills empty cells with a single value or a text.", call.Arguments[fillAt].Span);
            empty = arguments[fillAt];
        }
        if (scope.Lookup(DataFilesBinding.ScopeName) is not DataFilesBinding { Files: var files })
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' cannot read files here.", call.Span);

        try
        {
            var bytes = files.Read(path, excel ? ExcelExtensions : TextExtensions);
            List<List<Value>> rows;
            if (excel)
            {
                string? range = null;
                if (arguments.Length > 1)
                {
                    if (TextArgument(call, arguments, 1) is not { } given)
                        return Failed;
                    range = given;
                }
                rows = ExcelRows(bytes, range, empty);
            }
            else
                rows = TextRows(Decode(bytes), csv: call.Name == "READCSV" || Path.GetExtension(path.Trim().Trim('"')).Equals(".csv", StringComparison.OrdinalIgnoreCase), empty);
            return Table(call, rows, empty);
        }
        catch (DataFileException e)
        {
            return Fail(DiagnosticCode.InvalidArgument, e.Message, call.Span);
        }
    }

    // Rows of cells into one value: a single cell, or a matrix (short rows filled with the empty value).
    private Value Table(FunctionCall call, List<List<Value>> rows, Value empty)
    {
        while (rows.Count > 0 && rows[^1].Count == 0)
            rows.RemoveAt(rows.Count - 1);
        if (rows.Count == 0)
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' found no data.", call.Span);
        var columns = rows.Max(r => r.Count);
        if ((long)rows.Count * columns > MatrixValue.MaxElements)
            return Fail(DiagnosticCode.InvalidArgument, $"The data has {rows.Count} × {columns} cells; at most {MatrixValue.MaxElements:N0} fit in a table. Read part of it.", call.Span);
        _steps += rows.Count * columns;
        if (rows.Count == 1 && columns == 1)
            return rows[0][0];
        return MatrixValue.FromCells(rows.Count, columns, rows.SelectMany(r => r.Concat(Enumerable.Repeat(empty, columns - r.Count))));
    }

    // The cells Excel saved (formulas as last calculated); the whole first sheet when no range is given.
    private static List<List<Value>> ExcelRows(byte[] bytes, string? reference, Value empty)
    {
        var book = ExcelWorkbook.From(bytes) ?? throw new DataFileException("The file is not an Excel workbook OCP can read (.xlsx or .xlsm).");
        ExcelRange range;
        if (reference is null || !reference.Contains('!') && book.SheetName(reference.Trim().Trim('\'')) is not null)
        {
            var sheet = reference is null ? book.ActiveSheet : book.SheetName(reference.Trim().Trim('\''))!;
            var (lastColumn, lastRow) = book.Extent(sheet);
            range = new ExcelRange(sheet, 1, 1, lastColumn, lastRow);
        }
        else
            range = book.Range(reference) ?? throw new DataFileException($"\"{reference}\" is not a cell or range of the workbook, e.g. \"Sheet1!A2:C20\".");
        if ((long)range.Rows * range.Columns > MatrixValue.MaxElements)
            throw new DataFileException($"The range has {range.Rows} × {range.Columns} cells; at most {MatrixValue.MaxElements:N0} fit in a table.");

        var rows = new List<List<Value>>();
        for (var row = range.FirstRow; row <= range.LastRow; row++)
        {
            var cells = new List<Value>();
            for (var column = range.FirstColumn; column <= range.LastColumn; column++)
            {
                cells.Add(book.Stored(range.Sheet, column, row) switch
                {
                    double number => Quantity.Dimensionless(number),
                    bool flag => Quantity.Dimensionless(flag ? 1 : 0),
                    string { Length: > 0 } text => new TextValue(text),
                    _ => empty,
                });
            }
            rows.Add(cells);
        }
        return rows;
    }

    private static string Decode(byte[] bytes)
    {
        // UTF-8 (with or without its mark), else the Windows code page Excel writes CSV in.
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    // READCSV: fields separated by commas (or semicolons, as European Excel writes them, where a
    // decimal comma is read too), in quotes when they hold one. READPRN: fields separated by
    // spaces or tabs. A number reads as a value, anything else as a text.
    private static List<List<Value>> TextRows(string text, bool csv, Value empty)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var separator = ',';
        if (csv)
        {
            // Semicolons (or tabs) on every line separate the fields: commas there are decimal commas.
            var sample = lines.Where(l => l.Trim().Length > 0).Take(5).ToList();
            if (sample.Count > 0 && sample.All(l => l.Contains(';')))
                separator = ';';
            else if (sample.Count > 0 && sample.All(l => l.Contains('\t')))
                separator = '\t';
        }
        var rows = new List<List<Value>>();
        foreach (var line in lines)
        {
            var fields = csv ? SplitCsv(line, separator) : line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).ToList();
            if (fields.Count == 0 || fields.All(f => f.Length == 0))
            {
                rows.Add([]);
                continue;
            }
            rows.Add(fields.Select(f => Field(f, separator != ',', empty)).ToList());
        }
        return rows;
    }

    private static Value Field(string field, bool decimalComma, Value empty)
    {
        var text = field.Trim();
        if (text.Length == 0)
            return empty;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            || decimalComma && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            return Quantity.Dimensionless(number);
        return new TextValue(text);
    }

    private static List<string> SplitCsv(string line, char separator)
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
                    quoted = false;
                else
                    field.Append(c);
            }
            else if (c == '"')
                quoted = true;
            else if (c == separator)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
                field.Append(c);
        }
        fields.Add(field.ToString());
        return fields;
    }
}
