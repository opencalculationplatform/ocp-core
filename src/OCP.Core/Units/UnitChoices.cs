namespace OCP.Core.Units;

/// <summary>
/// The units a worksheet's user chose for some quantities, over those of its unit system: by
/// quantity ("length", "stress"), the unit as typed after a result's '=' ("mm", "kN*m").
/// A value, compared by its contents. The Engine reads the units; one it cannot read, or of the
/// wrong dimension, is left out.
/// </summary>
public sealed class UnitChoices : IEquatable<UnitChoices>
{
    public const int MaxCount = 64;
    public const int MaxLength = 64;

    private readonly SortedDictionary<string, string> _units = new(StringComparer.Ordinal);

    public UnitChoices(IEnumerable<KeyValuePair<string, string>> units)
    {
        foreach (var (quantity, unit) in units)
        {
            if (!string.IsNullOrWhiteSpace(quantity) && !string.IsNullOrWhiteSpace(unit))
                _units[quantity.Trim()] = unit.Trim();
        }
    }

    /// <summary>No choices: the unit system's own units throughout.</summary>
    public static UnitChoices None { get; } = new([]);

    /// <summary>What the former "Structural" units showed: mm, kN, kN/m, kN·m and MPa over SI.</summary>
    public static UnitChoices Structural { get; } = new(new Dictionary<string, string>
    {
        ["length"] = "mm",
        ["area"] = "mm^2",
        ["volume"] = "mm^3",
        ["inertia"] = "mm^4",
        ["force"] = "kN",
        ["line"] = "kN/m",
        ["moment"] = "kN*m",
        ["stress"] = "MPa",
    });

    /// <summary>The chosen units, by quantity.</summary>
    public IReadOnlyDictionary<string, string> Units => _units;

    public int Count => _units.Count;

    /// <summary>The unit chosen for a quantity; null when the system's applies.</summary>
    public string? this[string quantity] => _units.GetValueOrDefault(quantity);

    /// <summary>A problem that makes these choices unfit to save or read; null when they are fine.</summary>
    public string? Validate() =>
        _units.Count > MaxCount ? $"more than {MaxCount} unit choices"
        : _units.FirstOrDefault(u => u.Key.Length > MaxLength || u.Value.Length > MaxLength) is { Key: { } key } ? $"the unit chosen for \"{key[..Math.Min(key.Length, 20)]}\" is too long"
        : null;

    public bool Equals(UnitChoices? other) =>
        other is not null && _units.Count == other._units.Count && _units.SequenceEqual(other._units);

    public override bool Equals(object? obj) => Equals(obj as UnitChoices);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var (quantity, unit) in _units)
        {
            hash.Add(quantity);
            hash.Add(unit);
        }
        return hash.ToHashCode();
    }

    public override string ToString() => string.Join(", ", _units.Select(u => $"{u.Key} {u.Value}"));
}
