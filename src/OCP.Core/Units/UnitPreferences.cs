namespace OCP.Core.Units;

/// <summary>
/// The units a worksheet shows results in when a line does not name a display unit: those of
/// a unit system (SI, USCS or CGS), with any the user chose instead for some quantities.
/// A dimension not covered falls back to <see cref="UnitFormatter.PreferredUnit"/>.
/// Preferences only affect display: changing them never changes a computed value.
/// </summary>
public sealed class UnitPreferences
{
    public UnitPreferences(string name, IEnumerable<Unit> units)
    {
        Name = name;
        Units = units.ToList();
    }

    private static Unit U(string symbol) => UnitCatalog.Get(symbol);

    /// <summary>The International System: N, Pa, N·m, N/m³ and W, otherwise base units (m, kg, s).</summary>
    public static UnitPreferences Si { get; } = new("SI", [U("N").Divide(U("m").Pow(3))]);

    /// <summary>United States customary units: ft, lb, lbf, lbf/ft, lbf·ft, psi, hp.</summary>
    public static UnitPreferences Uscs { get; } = new("USCS",
    [
        U("ft"), U("ft").Pow(2), U("ft").Pow(3), U("ft").Pow(4),
        U("lb"),
        U("lbf"), U("lbf").Divide(U("ft")), U("lbf").Multiply(U("ft")),
        U("psi"),
        U("lbf").Divide(U("ft").Pow(3)), U("lb").Divide(U("ft").Pow(3)),
        U("ft").Divide(U("s")), U("ft").Divide(U("s").Pow(2)),
        U("hp"),
    ]);

    /// <summary>The centimetre-gram-second system: cm, g, dyne, dyne/cm, erg, dyne/cm².</summary>
    public static UnitPreferences Cgs { get; } = new("CGS",
    [
        U("cm"), U("cm").Pow(2), U("cm").Pow(3), U("cm").Pow(4),
        U("gm"),
        U("dyne"), U("dyne").Divide(U("cm")), U("erg"),
        U("dyne").Divide(U("cm").Pow(2)),
        U("dyne").Divide(U("cm").Pow(3)), U("gm").Divide(U("cm").Pow(3)),
        U("cm").Divide(U("s")), U("cm").Divide(U("s").Pow(2)),
        U("erg").Divide(U("s")),
    ]);

    /// <summary>SI with mm, kN, kN/m, kN·m and MPa: what new worksheets show (see <see cref="UnitChoices.Structural"/>).</summary>
    public static UnitPreferences Structural { get; } = new("SI",
    [
        U("mm"), U("mm").Pow(2), U("mm").Pow(3), U("mm").Pow(4),
        U("kN"), U("kN").Divide(U("m")), U("kN").Multiply(U("m")),
        U("MPa"),
    ]);

    /// <summary>The unit systems a worksheet can use.</summary>
    public static IReadOnlyList<UnitPreferences> Presets { get; } = [Si, Uscs, Cgs];

    /// <summary>The unit system of this name; SI for any other (the former "Structural" was SI).</summary>
    public static UnitPreferences System(string? name) => Presets.FirstOrDefault(p => p.Name == name) ?? Si;

    public string Name { get; }

    public IReadOnlyList<Unit> Units { get; }

    /// <summary>These preferences with <paramref name="chosen"/> taking precedence for their dimensions.</summary>
    public UnitPreferences With(IEnumerable<Unit> chosen) => new(Name, chosen.Concat(Units));

    public Unit PreferredUnit(Dimension dimension)
    {
        foreach (var unit in Units)
        {
            if (unit.Dimension == dimension)
                return unit;
        }
        return UnitFormatter.PreferredUnit(dimension);
    }

    public override string ToString() => Name;
}
