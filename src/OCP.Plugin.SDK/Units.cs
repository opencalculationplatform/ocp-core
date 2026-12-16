using System.Globalization;
using OCP.Core.Units;

namespace OCP.Plugin.SDK;

/// <summary>
/// Quantities from numbers in named units and back, for plugin code that works in SI units
/// internally: <c>Si.Of(355, "MPa")</c> is 355 MPa; <c>Si.In(q, "kN*m")</c> is q in kN·m.
/// Units are OCP's symbols, joined with <c>*</c>, <c>/</c> and <c>^</c>, e.g. <c>kN*m</c>, <c>kN/m^2</c>, <c>mm^4</c>.
/// </summary>
public static class Si
{
    /// <summary>The quantity <paramref name="value"/> <paramref name="unit"/>.</summary>
    /// <exception cref="ArgumentException">The unit is not one OCP knows.</exception>
    public static Quantity Of(double value, string unit)
    {
        var (scale, dimension) = Parse(unit);
        return new Quantity(value * scale, dimension);
    }

    /// <summary>A quantity's value in <paramref name="unit"/>.</summary>
    /// <exception cref="ArgumentException">The unit is unknown, or of another dimension than the quantity.</exception>
    public static double In(Quantity quantity, string unit)
    {
        var (scale, dimension) = Parse(unit);
        if (dimension != quantity.Dimension)
            throw new ArgumentException($"A quantity in {UnitFormatter.PreferredUnit(quantity.Dimension).Symbol} cannot be expressed in {unit}.", nameof(unit));
        return quantity.Magnitude / scale;
    }

    /// <summary>The scale (SI value of one) and dimension of a unit expression such as <c>kN*m/m^2</c>.</summary>
    /// <exception cref="ArgumentException">The unit is not one OCP knows.</exception>
    public static (double Scale, Dimension Dimension) Parse(string unit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        double scale = 1;
        Dimension dimension = default;
        var divide = false;
        var start = 0;
        for (var i = 0; i <= unit.Length; i++)
        {
            if (i < unit.Length && unit[i] is not ('*' or '/' or '·'))
                continue;
            var (s, d) = Factor(unit[start..i].Trim(), unit);
            scale = divide ? scale / s : scale * s;
            dimension = divide ? dimension.Divide(d) : dimension.Multiply(d);
            if (i < unit.Length)
                divide = unit[i] == '/';
            start = i + 1;
        }
        return (scale, dimension);
    }

    private static (double, Dimension) Factor(string factor, string whole)
    {
        var parts = factor.Split('^');
        if (parts.Length > 2 || !UnitCatalog.TryGet(parts[0], out var unit) || unit.Offset != 0)
            throw new ArgumentException($"\"{whole}\" is not a unit OCP knows (in \"{factor}\").", nameof(whole));
        if (parts.Length == 1)
            return (unit.Scale, unit.Dimension);
        if (!int.TryParse(parts[1].Trim('(', ')'), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var power))
            throw new ArgumentException($"\"{factor}\" has an exponent that is not a whole number.", nameof(whole));
        return (Math.Pow(unit.Scale, power), unit.Dimension.Pow(new Rational(power, 1)));
    }
}
