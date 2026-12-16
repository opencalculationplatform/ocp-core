namespace OCP.Core.Units;

/// <summary>
/// Chooses and writes the unit a result is shown in when the user has not asked for one.
/// Output uses the same syntax as input (e.g. <c>kg*m/s^2</c>), so it can be typed back.
/// </summary>
public static class UnitFormatter
{
    // Conventional order for written units: kg·m/s² rather than m·kg/s².
    private static readonly (string Symbol, Func<Dimension, Rational> Exponent)[] BaseUnits =
    [
        ("kg", d => d.Mass),
        ("m", d => d.Length),
        ("s", d => d.Time),
        ("A", d => d.Current),
        ("K", d => d.Temperature),
        ("mol", d => d.Amount),
        ("cd", d => d.Luminosity),
        ("¤", d => d.Money),
    ];

    // Named units preferred for display. Moments are far more common than energies in
    // structural work, so force × length shows as N*m rather than J, and line loads as N/m.
    private static readonly Unit[] Preferred =
    [
        UnitCatalog.Get("N"),
        UnitCatalog.Get("N").Divide(UnitCatalog.Get("m")),
        UnitCatalog.Get("Pa"),
        UnitCatalog.Get("N").Multiply(UnitCatalog.Get("m")),
        UnitCatalog.Get("W"),
    ];

    /// <summary>The unit a value of <paramref name="dimension"/> is displayed in by default.</summary>
    public static Unit PreferredUnit(Dimension dimension)
    {
        foreach (var unit in Preferred)
        {
            if (unit.Dimension == dimension)
                return unit;
        }
        return new Unit(FormatBase(dimension), 1, dimension);
    }

    /// <summary>Writes a dimension in SI base units, e.g. <c>kg*m^2/(s^2*A)</c>; empty when dimensionless.</summary>
    public static string FormatBase(Dimension dimension)
    {
        var numerator = new List<string>();
        var denominator = new List<string>();

        foreach (var (symbol, exponentOf) in BaseUnits)
        {
            var exponent = exponentOf(dimension);
            if (exponent.IsZero)
                continue;

            var positive = exponent.Numerator > 0 ? exponent : -exponent;
            var factor = positive == Rational.One ? symbol : $"{symbol}^{FormatExponent(positive)}";
            (exponent.Numerator > 0 ? numerator : denominator).Add(factor);
        }

        if (denominator.Count == 0)
            return string.Join("*", numerator);

        var top = numerator.Count == 0 ? "1" : string.Join("*", numerator);
        var bottom = denominator.Count == 1 ? denominator[0] : $"({string.Join("*", denominator)})";
        return $"{top}/{bottom}";
    }

    /// <summary>Integers as-is, fractions in parentheses so <c>m^(1/2)</c> reads unambiguously.</summary>
    public static string FormatExponent(Rational exponent) =>
        exponent.IsInteger ? exponent.ToString() : $"({exponent})";
}
