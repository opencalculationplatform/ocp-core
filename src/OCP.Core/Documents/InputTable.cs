using System.Text.RegularExpressions;

namespace OCP.Core.Documents;

/// <summary>
/// A formula that is a column of an input table (Mathcad's table region). It stays a definition
/// like any other, so it calculates and saves as one, and the page draws the formulas of a table
/// as one grid with a column for each.
/// </summary>
/// <param name="Table">Which table of the worksheet.</param>
/// <param name="Index">Its place from the left.</param>
public sealed record InputColumn(string Table, int Index);

/// <summary>Reads a column's name, unit and values from its formula, and writes them back as one.</summary>
public static partial class InputTable
{
    public const int MaxColumns = 50;
    public const int MaxValues = 200;

    /// <summary>The parts of a column, as LaTeX. Unit is empty for a pure number.</summary>
    public sealed record Column(string Name, string Unit, IReadOnlyList<string> Values);

    public static Column Parse(string content)
    {
        var at = content.IndexOf(Define, StringComparison.Ordinal);
        if (at < 0)
            return new Column(content.Trim(), string.Empty, [string.Empty]);
        var name = content[..at].Trim();
        var value = content[(at + Define.Length)..].Trim();
        if (Matrix().Match(value) is { Success: true } matrix)
            return new Column(name, matrix.Groups["unit"].Value.Trim(), matrix.Groups["values"].Value.Split(@"\\").Select(v => v.Trim()).ToList());
        var space = value.IndexOf(@"\,", StringComparison.Ordinal);
        return space < 0
            ? new Column(name, string.Empty, [value])
            : new Column(name, value[(space + 2)..].Trim(), [value[..space].Trim()]);
    }

    /// <summary>The formula for a column. Several values are a vector, the unit applying to each.</summary>
    public static string Formula(Column column)
    {
        var unit = column.Unit.Trim();
        if (column.Values.Count == 1)
            return unit == string.Empty ? $@"{column.Name}\coloneq {column.Values[0]}" : $@"{column.Name}\coloneq {column.Values[0]}\,{unit}";
        var vector = $@"\begin{{bmatrix}}{string.Join(@"\\", column.Values)}\end{{bmatrix}}";
        return unit == string.Empty ? $@"{column.Name}\coloneq {vector}" : $@"{column.Name}\coloneq \left({vector}\right)\cdot 1\,{unit}";
    }

    private const string Define = @"\coloneq";

    [GeneratedRegex(@"^(?:\\left\()?\\begin\{bmatrix\}(?<values>.*)\\end\{bmatrix\}(?:\\right\)\\cdot\s*1\\,(?<unit>.*))?$", RegexOptions.Singleline)]
    private static partial Regex Matrix();
}
