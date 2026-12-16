using System.Text.RegularExpressions;

namespace OCP.Core.Documents;

/// <summary>
/// The cells of a table region, row by row. A table with a <see cref="Name"/> defines a
/// matrix variable of that name from its cells (the header row excluded), at its place in
/// reading order; every cell must then be a number with an optional unit, e.g. "10 kN".
/// </summary>
/// <param name="Name">A variable name, or null for a table that only shows text.</param>
/// <param name="HasHeader">The first row holds column titles, not values.</param>
public sealed partial record TableData(string? Name, bool HasHeader, IReadOnlyList<IReadOnlyList<string>> Cells)
{
    public const int MaxRows = 200;
    public const int MaxColumns = 50;
    public const int MaxCellLength = 200;

    public int Rows => Cells.Count;

    public int Columns => Cells.Count == 0 ? 0 : Cells[0].Count;

    /// <summary>An empty table with a header row, ready to fill in.</summary>
    public static TableData Empty(int rows, int columns) => new(null, true,
        Enumerable.Range(0, rows).Select(_ => (IReadOnlyList<string>)Enumerable.Repeat(string.Empty, columns).ToList()).ToList());

    /// <summary>The problem with this table, or null when it is valid.</summary>
    public string? Validate()
    {
        if (Rows is < 1 or > MaxRows || Columns is < 1 or > MaxColumns)
            return $"A table has 1 to {MaxRows} rows and 1 to {MaxColumns} columns.";
        if (Cells.Any(row => row.Count != Columns))
            return "Every row of a table must have the same number of cells.";
        if (Cells.SelectMany(row => row).Any(cell => cell is null || cell.Length > MaxCellLength))
            return $"A table cell holds at most {MaxCellLength} characters.";
        if (Name is not null && !Identifier().IsMatch(Name))
            return $"\"{Name}\" is not a valid variable name: use letters, digits and '_', starting with a letter.";
        if (HasHeader && Name is not null && Rows < 2)
            return "A named table with a header row needs at least one row of values.";
        return null;
    }

    /// <summary>The cells that hold values: all of them, or all but the header row.</summary>
    public IEnumerable<IReadOnlyList<string>> ValueRows => HasHeader ? Cells.Skip(1) : Cells;

    public bool Equals(TableData? other) =>
        other is not null && Name == other.Name && HasHeader == other.HasHeader
        && Rows == other.Rows && Cells.Zip(other.Cells).All(pair => pair.First.SequenceEqual(pair.Second));

    public override int GetHashCode() => HashCode.Combine(Name, HasHeader, Rows, Columns);

    [GeneratedRegex(@"^\p{L}[\p{L}\p{N}_]{0,63}$")]
    private static partial Regex Identifier();
}
