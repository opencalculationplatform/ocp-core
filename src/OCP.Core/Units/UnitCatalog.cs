namespace OCP.Core.Units;

/// <summary>
/// The units EngCal recognises: Mathcad's, with Mathcad's names and values, so worksheets
/// read the same in both. Prefixed units are listed explicitly instead of being derived from
/// prefix rules, so ambiguous names (e.g. "min", "Pa" vs "P·a") cannot arise. Conversion
/// factors are exact by definition unless noted.
/// </summary>
/// <remarks>
/// As in Mathcad, g is the standard gravity and gm the gram. A name is a unit only straight
/// after a number (2 F); on its own, or after '*', it is a name like any other.
/// </remarks>
public static class UnitCatalog
{
    private const double Inch = 0.0254;
    private const double Foot = 0.3048;
    private const double Yard = 3 * Foot;
    private const double Mile = 1760 * Yard;
    private const double Ounce = 0.028349523125;
    private const double PoundMass = 16 * Ounce;
    private const double StandardGravity = 9.80665;
    private const double PoundForce = PoundMass * StandardGravity; // 4.4482216152605 N
    private const double Kip = 1e3 * PoundForce;
    private const double FluidOunce = 29.573531e-6;                // m³, Mathcad's
    private const double Gallon = 128 * FluidOunce;
    private const double Minute = 60;
    private const double Hour = 3600;
    private const double Day = 24 * Hour;
    private const double Atmosphere = 101_325;
    private const double SpeedOfLight = 299_792_458;
    private const double MagneticConstant = 4e-7 * Math.PI;

    private static readonly Dictionary<string, Unit> Units = Build(
    [
        // Length
        new("m", 1, Dimensions.Length),
        new("mm", 1e-3, Dimensions.Length),
        new("cm", 1e-2, Dimensions.Length),
        new("μm", 1e-6, Dimensions.Length),
        new("nm", 1e-9, Dimensions.Length),
        new("km", 1e3, Dimensions.Length),
        new("in", Inch, Dimensions.Length),
        new("ft", Foot, Dimensions.Length),
        new("yd", Yard, Dimensions.Length),
        new("mi", Mile, Dimensions.Length),
        new("nmi", 1852, Dimensions.Length),
        new("mil", 1e-3 * Inch, Dimensions.Length),
        new("cubit", 18 * Inch, Dimensions.Length),
        new("furlong", 220 * Yard, Dimensions.Length),
        new("Smoot", 67 * Inch, Dimensions.Length),
        new("Angstrom", 1e-10, Dimensions.Length),
        new("a_0", 0.5291772108e-10, Dimensions.Length),   // the Bohr radius, Mathcad's value

        // Area and volume
        new("acre", 4840 * Yard * Yard, Dimensions.Area),
        new("hectare", 1e4, Dimensions.Area),
        new("barn", 1e-28, Dimensions.Area),
        new("L", 1e-3, Dimensions.Volume),
        new("mL", 1e-6, Dimensions.Volume),
        new("fl_oz", FluidOunce, Dimensions.Volume),
        new("gal", Gallon, Dimensions.Volume),
        new("galUK", 4.54609e-3, Dimensions.Volume),

        // Mass
        new("kg", 1, Dimensions.Mass),
        new("gm", 1e-3, Dimensions.Mass),
        new("mg", 1e-6, Dimensions.Mass),
        new("tonne", 1e3, Dimensions.Mass),
        new("oz", Ounce, Dimensions.Mass),
        new("lb", PoundMass, Dimensions.Mass),
        new("slug", 14.5939029372064, Dimensions.Mass),
        new("ton", 2000 * PoundMass, Dimensions.Mass),   // the US short ton, as in Mathcad: 907.18474 kg

        // Time
        new("s", 1, Dimensions.Time),
        new("ms", 1e-3, Dimensions.Time),
        new("μs", 1e-6, Dimensions.Time),
        new("ns", 1e-9, Dimensions.Time),
        new("ps", 1e-12, Dimensions.Time),
        new("min", Minute, Dimensions.Time),
        new("hr", Hour, Dimensions.Time),
        new("day", Day, Dimensions.Time),
        new("fortnight", 14 * Day, Dimensions.Time),
        new("yr", 31_556_925.9747, Dimensions.Time),   // Mathcad's year (the tropical year), in s

        // Frequency
        new("Hz", 1, Dimensions.Frequency),
        new("kHz", 1e3, Dimensions.Frequency),
        new("MHz", 1e6, Dimensions.Frequency),
        new("GHz", 1e9, Dimensions.Frequency),
        new("Hza", 2 * Math.PI, Dimensions.Frequency),   // angular hertz
        new("rpm", 2 * Math.PI / Minute, Dimensions.Frequency),

        // Velocity and acceleration
        new("kph", 1e3 / Hour, Dimensions.Velocity),
        new("mph", Mile / Hour, Dimensions.Velocity),
        new("knot", 1852 / Hour, Dimensions.Velocity),
        new("c", SpeedOfLight, Dimensions.Velocity),   // the speed of light
        new("g", StandardGravity, Dimensions.Acceleration),   // standard gravity, as in Mathcad

        // Force
        new("N", 1, Dimensions.Force),
        new("kN", 1e3, Dimensions.Force),
        new("MN", 1e6, Dimensions.Force),
        new("GN", 1e9, Dimensions.Force),
        new("TN", 1e12, Dimensions.Force),
        new("dyne", 1e-5, Dimensions.Force),
        new("lbf", PoundForce, Dimensions.Force),
        new("ozf", Ounce * StandardGravity, Dimensions.Force),
        new("kip", Kip, Dimensions.Force),
        new("tonf", 2000 * PoundForce, Dimensions.Force),   // the US ton-force
        new("kgf", StandardGravity, Dimensions.Force),   // kilogram-force, as Mathcad writes it
        new("tonnef", 1e3 * StandardGravity, Dimensions.Force),   // tonne-force, Mathcad's

        // Force per length and per volume
        new("plf", PoundForce / Foot, Dimensions.ForcePerLength),
        new("klf", Kip / Foot, Dimensions.ForcePerLength),
        new("kpi", Kip / Inch, Dimensions.ForcePerLength),
        new("pcf", PoundForce / (Foot * Foot * Foot), Dimensions.ForceDensity),
        new("pci", PoundForce / (Inch * Inch * Inch), Dimensions.ForceDensity),

        // Pressure and stress
        new("Pa", 1, Dimensions.Pressure),
        new("kPa", 1e3, Dimensions.Pressure),
        new("MPa", 1e6, Dimensions.Pressure),
        new("GPa", 1e9, Dimensions.Pressure),
        new("bar", 1e5, Dimensions.Pressure),
        new("atm", Atmosphere, Dimensions.Pressure),
        new("torr", Atmosphere / 760, Dimensions.Pressure),
        new("in_Hg", 3386.38, Dimensions.Pressure),   // Mathcad's value
        new("psi", PoundForce / (Inch * Inch), Dimensions.Pressure),
        new("ksi", Kip / (Inch * Inch), Dimensions.Pressure),
        new("psf", PoundForce / (Foot * Foot), Dimensions.Pressure),
        new("ksf", Kip / (Foot * Foot), Dimensions.Pressure),

        // Energy
        new("J", 1, Dimensions.Energy),
        new("kJ", 1e3, Dimensions.Energy),
        new("erg", 1e-7, Dimensions.Energy),
        new("cal", 4.1868, Dimensions.Energy),
        new("kcal", 4186.8, Dimensions.Energy),
        new("cal15", 4.1858, Dimensions.Energy),
        new("cal20", 4.1819, Dimensions.Energy),
        new("mcal", 4.19002, Dimensions.Energy),   // the mean calorie
        new("tcal", 4.1840, Dimensions.Energy),    // the thermochemical calorie
        new("dcal", 4185.5, Dimensions.Energy),    // the dietetic calorie
        new("Btu", 1055.05585262, Dimensions.Energy),
        new("BTU15", 1054.80, Dimensions.Energy),
        new("CBTU", 1054.615, Dimensions.Energy),
        new("IBTU", 1054.5, Dimensions.Energy),
        new("mBTU", 1055.87, Dimensions.Energy),
        new("tBTU", 1054.350, Dimensions.Energy),

        // Power
        new("W", 1, Dimensions.Power),
        new("kW", 1e3, Dimensions.Power),
        new("MW", 1e6, Dimensions.Power),
        new("mW", 1e-3, Dimensions.Power),
        new("μW", 1e-6, Dimensions.Power),
        new("nW", 1e-9, Dimensions.Power),
        new("pW", 1e-12, Dimensions.Power),
        new("hp", 550 * Foot * PoundForce, Dimensions.Power),
        new("ehp", 746, Dimensions.Power),
        new("hpUK", 745.7, Dimensions.Power),
        new("bhp", 9809.5, Dimensions.Power),
        new("mhp", 735.49875, Dimensions.Power),
        new("hhp", 746.043, Dimensions.Power),

        // Flow and viscosity
        new("cfm", Foot * Foot * Foot / Minute, Dimensions.FlowRate),
        new("gpm", Gallon / Minute, Dimensions.FlowRate),
        new("mgd", 1e6 * Gallon / Day, Dimensions.FlowRate),
        new("poise", 0.1, Dimensions.DynamicViscosity),
        new("stokes", 1e-4, Dimensions.KinematicViscosity),

        // Electricity and magnetism
        new("A", 1, Dimensions.Current),
        new("kA", 1e3, Dimensions.Current),
        new("mA", 1e-3, Dimensions.Current),
        new("μA", 1e-6, Dimensions.Current),
        new("nA", 1e-9, Dimensions.Current),
        new("pA", 1e-12, Dimensions.Current),
        new("C", 1, Dimensions.Charge),
        new("mC", 1e-3, Dimensions.Charge),
        new("μC", 1e-6, Dimensions.Charge),
        new("nC", 1e-9, Dimensions.Charge),
        new("pC", 1e-12, Dimensions.Charge),
        new("V", 1, Dimensions.Voltage),
        new("kV", 1e3, Dimensions.Voltage),
        new("mV", 1e-3, Dimensions.Voltage),
        new("μV", 1e-6, Dimensions.Voltage),
        new("nV", 1e-9, Dimensions.Voltage),
        new("pV", 1e-12, Dimensions.Voltage),
        new("F", 1, Dimensions.Capacitance),
        new("μF", 1e-6, Dimensions.Capacitance),
        new("nF", 1e-9, Dimensions.Capacitance),
        new("pF", 1e-12, Dimensions.Capacitance),
        new("Ω", 1, Dimensions.Resistance),
        new("kΩ", 1e3, Dimensions.Resistance),
        new("MΩ", 1e6, Dimensions.Resistance),
        new("S", 1, Dimensions.Conductance),
        new("H", 1, Dimensions.Inductance),
        new("mH", 1e-3, Dimensions.Inductance),
        new("μH", 1e-6, Dimensions.Inductance),
        new("Wb", 1, Dimensions.MagneticFlux),
        new("T", 1, Dimensions.MagneticFluxDensity),
        new("G", 1e-4, Dimensions.MagneticFluxDensity),   // the gauss
        new("Oe", 1e3 / (4 * Math.PI), Dimensions.MagneticField),
        new("μ_0", MagneticConstant, Dimensions.Permeability),
        new("ε_0", 1 / (SpeedOfLight * SpeedOfLight * MagneticConstant), Dimensions.Permittivity),

        // Temperature. °C and °F are temperatures on their scales (20 °C is 293.15 K), so they
        // stand alone after a number; a difference of degrees is Δ°C or Δ°F, as in Mathcad.
        new("K", 1, Dimensions.Temperature),
        new("R", 5.0 / 9, Dimensions.Temperature),
        new("°C", 1, Dimensions.Temperature) { Offset = 273.15 },
        new("°F", 5.0 / 9, Dimensions.Temperature) { Offset = 273.15 - 32 * 5.0 / 9 },
        new("Δ°C", 1, Dimensions.Temperature),
        new("Δ°F", 5.0 / 9, Dimensions.Temperature),

        // Amount, light and radiation
        new("mol", 1, Dimensions.Amount),
        new("katal", 1, Dimensions.CatalyticActivity),
        new("cd", 1, Dimensions.Luminosity),
        new("lm", 1, Dimensions.Luminosity),   // candela·steradian; the steradian has no dimension
        new("lx", 1, Dimensions.Illuminance),
        new("Bq", 1, Dimensions.Frequency),
        new("Gy", 1, Dimensions.Dose),
        new("Sv", 1, Dimensions.Dose),
        new("dpi", 1 / Inch, Dimensions.Length.Pow(-1)),

        // Angles are dimensionless; the radian is the coherent unit.
        new("rad", 1, Dimensions.None),
        new("deg", Math.PI / 180, Dimensions.None),
        new("°", Math.PI / 180, Dimensions.None),
        new("gon", Math.PI / 200, Dimensions.None),   // the gradian: a right angle is 100 gon
        new("grad", Math.PI / 200, Dimensions.None),
        new("rev", 2 * Math.PI, Dimensions.None),
        new("sr", 1, Dimensions.None),

        // Money: Mathcad's base currency.
        new("¤", 1, Dimensions.Money),

        // Mathcad's ways of showing a result: degrees, minutes and seconds (12°30′15″), hours,
        // minutes and seconds (1:02:03), feet and inches (5′ 3″). As a unit after a number they
        // are the degree, the second and the foot.
        new("DMS", Math.PI / 180, Dimensions.None),
        new("hhmmss", 1, Dimensions.Time),
        new("FIF", Foot, Dimensions.Length),
    ]);

    // Units added at run time by plugins, by symbol, with the plugin that added each.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (Unit Unit, string Owner)> Added = new(StringComparer.Ordinal);

    /// <summary>OCP's own units.</summary>
    public static IEnumerable<Unit> All => Units.Values;

    /// <summary>The units plugins added, see <see cref="Register"/>.</summary>
    public static IEnumerable<Unit> Extended => Added.Values.Select(entry => entry.Unit);

    public static bool TryGet(string symbol, out Unit unit)
    {
        if (Units.TryGetValue(symbol, out unit!))
            return true;
        if (Added.TryGetValue(symbol, out var added))
        {
            unit = added.Unit;
            return true;
        }
        return false;
    }

    public static bool Contains(string symbol) => Units.ContainsKey(symbol) || Added.ContainsKey(symbol);

    public static Unit Get(string symbol) =>
        TryGet(symbol, out var unit) ? unit : throw new KeyNotFoundException($"Unknown unit '{symbol}'.");

    /// <summary>
    /// Adds a unit on behalf of <paramref name="owner"/> (a plugin id). A symbol that is already
    /// a unit is refused: plugins add units, they never change OCP's or each other's.
    /// </summary>
    /// <returns>Null when added, else why not.</returns>
    public static string? Register(Unit unit, string owner)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (!System.Text.RegularExpressions.Regex.IsMatch(unit.Symbol, @"^\p{L}[\p{L}\p{N}_]{0,31}$"))
            return $"\"{unit.Symbol}\" is not a valid unit symbol: a letter, then letters, digits or _.";
        if (!double.IsFinite(unit.Scale) || unit.Scale <= 0)
            return $"{unit.Symbol} needs a positive, finite scale.";
        if (unit.Offset != 0)
            return $"{unit.Symbol}: units with an offset cannot be added.";
        if (Units.ContainsKey(unit.Symbol))
            return $"{unit.Symbol} is already one of OCP's units.";
        return Added.TryAdd(unit.Symbol, (unit, owner)) ? null : $"{unit.Symbol} was already added by {Added[unit.Symbol].Owner}.";
    }

    /// <summary>Removes the units <paramref name="owner"/> added, e.g. when its plugin is disabled.</summary>
    public static void Unregister(string owner)
    {
        foreach (var (symbol, entry) in Added)
            if (entry.Owner == owner)
                Added.TryRemove(symbol, out _);
    }

    private static Dictionary<string, Unit> Build(Unit[] units)
    {
        // Case-sensitive: "mm" (millimetre) and "Mm" would be different units, as would "K" and "k".
        var map = new Dictionary<string, Unit>(StringComparer.Ordinal);
        foreach (var unit in units)
            map.Add(unit.Symbol, unit);
        return map;
    }
}
