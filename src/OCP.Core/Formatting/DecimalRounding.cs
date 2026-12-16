using System.Globalization;

namespace OCP.Core.Formatting;

/// <summary>
/// Rounds a number as it is written, to the 15 significant digits a double holds, not as it is
/// stored in binary: 2.675 is stored as 2.67499999…, and rounded to 2 places is 2.68, as Mathcad,
/// Excel and a person do. (Math.Round on the double gives 2.67 from .NET 11 on, and converting a
/// double to decimal no longer keeps only 15 digits, so neither can be relied on for this.)
/// </summary>
public static class DecimalRounding
{
    /// <summary>
    /// <paramref name="value"/> rounded to <paramref name="places"/> decimal places (negative:
    /// tens, hundreds…), halves away from zero unless another <paramref name="mode"/> is given.
    /// </summary>
    public static double Round(double value, int places, MidpointRounding mode = MidpointRounding.AwayFromZero)
    {
        if (!double.IsFinite(value) || places is < -15 or > 15)
            return value;
        var magnitude = Math.Abs(value);
        if (magnitude >= 1e27)
            return value;   // beyond decimal's range, and whole to well past 15 digits anyway
        if (magnitude < 1e-20)
            return Math.Round(value, Math.Max(places, 0), mode);   // no half to carry: 0
        var written = Written(value);
        if (places >= 0)
            return (double)Math.Round(written, places, mode);
        var scale = (decimal)Math.Pow(10, -places);   // powers of ten up to 10¹⁵ are exact doubles
        return (double)(Math.Round(written / scale, mode) * scale);
    }

    /// <summary>The decimal <paramref name="value"/> is written as with 15 significant digits.</summary>
    public static decimal Written(double value) =>
        decimal.Parse(value.ToString("G15", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
}
