using System.Globalization;
using OCP.Core.Persistence;
using OCP.Core.Units;

namespace OCP.Engine.Evaluation;

/// <summary>
/// A user's table as a function every worksheet can call: <c>IPE("IPE 300", "A")</c> is the value in
/// row "IPE 300", column "A", with the column's unit (53.8 cm²). Rows are found by their key without
/// spaces, in any case; columns by their name, in any case. A cell that is not a number is a text.
/// </summary>
public sealed class TableFunction
{
    private readonly Dictionary<string, int> _rows = new(StringComparer.Ordinal);
    private readonly Value?[][] _cells;

    private TableFunction(LookupTable table, Value?[][] cells)
    {
        Table = table;
        _cells = cells;
        for (var i = 0; i < table.Rows.Count; i++)
            _rows[LookupTableFile.KeyOf(table.Rows[i].Key)] = i;
    }

    public LookupTable Table { get; }

    public string Name => Table.Name;

    /// <summary>How to call it, with its first row and column: <c>IPE("IPE 200", "h")</c>.</summary>
    public string Usage => $"{Name}(\"{Table.Rows[0].Key}\", \"{Table.Columns[0].Name}\")";

    /// <summary>
    /// The name a drop-down of the table's rows defines: its key column's heading as a name
    /// (Section), else the table's name with _row (IPE_row).
    /// </summary>
    public string RowName
    {
        get
        {
            var heading = string.Concat(Table.KeyHeader.Where(char.IsLetterOrDigit));
            return heading.Length is > 0 and <= 30 && char.IsLetter(heading[0]) ? heading : Name + "_row";
        }
    }

    /// <summary>
    /// A drop-down list of the table's rows (the first <see cref="OCP.Core.Documents.ChoiceList.MaxCount"/>):
    /// <c>Section := "IPE 200"</c>, so formulas below ask the table for the row picked: IPE(Section, "A").
    /// </summary>
    public OCP.Core.Documents.Region RowChoice(double x, double y)
    {
        var keys = Table.Rows.Take(OCP.Core.Documents.ChoiceList.MaxCount).Select(r => OCP.Core.Documents.ChoiceList.Text(r.Key)).ToList();
        var name = OCP.Engine.Worksheet.DropDowns.NameLatex(RowName) ?? RowName;
        return new OCP.Core.Documents.Region(OCP.Core.Documents.RegionId.New(), OCP.Core.Documents.RegionKind.Math, x, y, OCP.Engine.Worksheet.DropDowns.Definition(name, keys[0]))
        {
            Options = new OCP.Core.Documents.ChoiceList(keys),
        };
    }

    /// <summary>The table's function, or what is wrong with it (a unit OCP does not know).</summary>
    public static (TableFunction? Function, string? Problem) From(LookupTable table)
    {
        var units = new Unit?[table.Columns.Count];
        for (var c = 0; c < table.Columns.Count; c++)
        {
            if (table.Columns[c].Unit is not { } written)
                continue;
            units[c] = ExpressionEngine.ParseUnit(Written(written));
            if (units[c] is null)
                return (null, $"The unit of column \"{table.Columns[c].Name}\" ({written}) is not one OCP knows; write it as in a formula, e.g. cm^2 or kN/m.");
        }
        var cells = new Value?[table.Rows.Count][];
        for (var r = 0; r < table.Rows.Count; r++)
        {
            cells[r] = new Value?[table.Columns.Count];
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var text = table.Rows[r].Cells[c];
                if (text.Length == 0)
                    continue;
                cells[r][c] = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? new ScalarValue(units[c] is { } unit ? new Quantity(number * unit.Scale, unit.Dimension) : Quantity.Dimensionless(number))
                    : new TextValue(text);
            }
        }
        return (new TableFunction(table, cells), null);
    }

    /// <summary>The value in a row and column; or why there is none, with the argument it is about (0 the row, 1 the column).</summary>
    public (Value? Value, string? Problem, int Argument) Lookup(Value row, Value column)
    {
        var key = row switch
        {
            TextValue text => text.Text,
            ScalarValue { Quantity: { Dimension.IsDimensionless: true } q } => q.Magnitude.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
        if (key is null || !_rows.TryGetValue(LookupTableFile.KeyOf(key), out var r))
        {
            var some = string.Join(", ", Table.Rows.Take(4).Select(x => x.Key)) + (Table.Rows.Count > 4 ? ", …" : string.Empty);
            return (null, key is null ? $"'{Name}' finds a row by its {Table.KeyHeader}, as a text: {Usage}." : $"{Name} has no row \"{key}\" ({Table.KeyHeader}: {some}).", 0);
        }
        if (column is not TextValue name || Table.Columns.Select((c, i) => (c, i)).FirstOrDefault(p => string.Equals(p.c.Name, name.Text.Trim(), StringComparison.OrdinalIgnoreCase)) is not { c: not null } found)
            return (null, $"{Name} has no column {(column is TextValue t ? $"\"{t.Text}\"" : "given as a text")}; its columns are {string.Join(", ", Table.Columns.Select(c => c.Name))}.", 1);
        return _cells[r][found.i] is { } value
            ? (value, null, 0)
            : (null, $"{Name} has no value for \"{Table.Rows[r].Key}\" in column \"{found.c.Name}\".", 1);
    }

    // A unit as written in a heading, as a formula writes it: cm² → cm^2, kN·m → kN*m.
    private static string Written(string unit) => unit
        .Replace("²", "^2", StringComparison.Ordinal).Replace("³", "^3", StringComparison.Ordinal).Replace("⁴", "^4", StringComparison.Ordinal)
        .Replace("⁶", "^6", StringComparison.Ordinal).Replace("·", "*", StringComparison.Ordinal).Replace("⋅", "*", StringComparison.Ordinal);
}

public sealed record TableBinding(TableFunction Table) : Binding;
