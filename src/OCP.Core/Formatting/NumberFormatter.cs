using System.Globalization;
using System.Text;
using OCP.Core.Documents;

namespace OCP.Core.Formatting;

/// <summary>How results are written.</summary>
/// <param name="SignificantDigits">Digits kept after rounding, 1 to 15.</param>
/// <param name="ScientificAbove">Magnitudes at or above this use ×10ⁿ notation.</param>
/// <param name="ScientificBelow">Non-zero magnitudes below this use ×10ⁿ notation.</param>
/// <param name="SuperscriptExponent">
/// True writes 10⁹; false writes 10^9, which stays legible in fonts whose superscript
/// digits are tiny and matches how unit exponents are written (mm^4).
/// </param>
/// <param name="DecimalPlaces">The decimals of Mathcad's formats (its precision). Set with <see cref="ResultStyle.Significant"/>, it means Mathcad's Decimal.</param>
/// <param name="Style">EngCal's significant digits, or one of Mathcad's formats.</param>
/// <param name="TrailingZeros">Keep the zeros after the last digit: 0.5000 rather than 0.5.</param>
/// <param name="ExponentialThreshold">Mathcad's General: ×10ⁿ for 10^this or more, or under 10^-this.</param>
/// <param name="ZeroThreshold">Magnitudes under 10^-this show as 0; null for none.</param>
public sealed record NumberFormat(
    int SignificantDigits = 6,
    double ScientificAbove = 1e4,
    double ScientificBelow = 1e-3,
    bool SuperscriptExponent = true,
    int? DecimalPlaces = null,
    ResultStyle Style = ResultStyle.Significant,
    bool TrailingZeros = false,
    int ExponentialThreshold = DocumentSettings.DefaultExponentialThreshold,
    int? ZeroThreshold = null)
{
    public static NumberFormat Default { get; } = new();

    /// <summary>Results show their formula with the values put in first (DocumentSettings.ShowValues).</summary>
    public bool ShowValues { get; init; }

    /// <summary>How a worksheet's results are written.</summary>
    public static NumberFormat Of(DocumentSettings settings) => new(
        settings.SignificantDigits,
        DecimalPlaces: settings.DecimalPlaces,
        Style: settings.Style,
        TrailingZeros: settings.TrailingZeros,
        ExponentialThreshold: settings.ExponentialThreshold,
        ZeroThreshold: settings.ZeroThreshold) { ShowValues = settings.ShowValues };
}

/// <summary>
/// Writes numbers for display: plain decimals in a readable range, ×10ⁿ notation
/// outside it (e.g. 3.125×10⁹), always with '.' as the decimal separator.
/// </summary>
public static class NumberFormatter
{
    private const string Superscripts = "⁰¹²³⁴⁵⁶⁷⁸⁹";

    public static string Format(double value, NumberFormat? format = null)
    {
        format ??= NumberFormat.Default;
        if (format.SignificantDigits is < 1 or > 15)
            throw new ArgumentOutOfRangeException(nameof(format), "Significant digits must be between 1 and 15.");

        if (!double.IsFinite(value))
            return value.ToString(CultureInfo.InvariantCulture);
        if (value == 0)
            return "0";

        var magnitude = Math.Abs(value);
        if (format.ZeroThreshold is { } zero && magnitude < Math.Pow(10, -zero))
            return "0";
        var style = format.Style == ResultStyle.Significant && format.DecimalPlaces is not null ? ResultStyle.Decimal : format.Style;
        if (style != ResultStyle.Significant)
            return Mathcad(value, style, Math.Clamp(format.DecimalPlaces ?? DocumentSettings.DefaultPrecision, 0, 15), format);
        if (magnitude >= format.ScientificBelow && magnitude < format.ScientificAbove)
        {
            var exponent = (int)Math.Floor(Math.Log10(magnitude));
            var decimals = format.SignificantDigits - 1 - exponent;
            double rounded;
            if (decimals >= 0)
            {
                decimals = Math.Min(decimals, 15);
                rounded = DecimalRounding.Round(value, decimals);
            }
            else
            {
                // More integer digits than significant digits: 123456 with 4 digits → 123500.
                rounded = DecimalRounding.Round(value, decimals);
                decimals = 0;
            }

            // Rounding can carry past the threshold (9999.99 → 10000); fall through to ×10ⁿ then.
            if (Math.Abs(rounded) < format.ScientificAbove)
                return Trim(rounded.ToString("F" + decimals, CultureInfo.InvariantCulture), format);
        }

        // The mantissa rounded as written (1.2345×10⁻⁴ to 4 digits is 1.235×10⁻⁴, as 1.2345 is
        // 1.235), carrying into the exponent: 9.9996×10⁴ is 1.000×10⁵.
        var places = format.SignificantDigits - 1;
        var power = (int)Math.Floor(Math.Log10(magnitude));
        var scaled = DecimalRounding.Round(value / Math.Pow(10, power), places);
        if (Math.Abs(scaled) >= 10)
        {
            power++;
            scaled = DecimalRounding.Round(value / Math.Pow(10, power), places);
        }
        var mantissa = Trim(scaled.ToString("F" + places, CultureInfo.InvariantCulture), format);
        return power == 0 ? mantissa : $"{mantissa}×10{Exponent(power, format)}";
    }

    // Mathcad's formats: the precision is the number of decimals, in a plain number or in the
    // number before ×10ⁿ.
    private static string Mathcad(double value, ResultStyle style, int places, NumberFormat format)
    {
        var magnitude = Math.Abs(value);
        var plain = style == ResultStyle.Decimal
            || (style == ResultStyle.General && magnitude < Math.Pow(10, format.ExponentialThreshold) && magnitude >= Math.Pow(10, -format.ExponentialThreshold));
        if (plain)
            return Fixed(value, places, format);

        var step = style == ResultStyle.Engineering ? 3 : 1;
        var power = (int)Math.Floor(Math.Log10(magnitude) / step) * step;
        var mantissa = DecimalRounding.Round(value / Math.Pow(10, power), places);
        // Rounding can carry over: 9.9996 is 10.000, so 1.000×10¹.
        if (Math.Abs(mantissa) >= Math.Pow(10, step))
        {
            power += step;
            mantissa = DecimalRounding.Round(value / Math.Pow(10, power), places);
        }
        var number = Fixed(mantissa, places, format);
        return power == 0 ? number : $"{number}×10{Exponent(power, format)}";
    }

    private static string Fixed(double value, int places, NumberFormat format)
    {
        var rounded = DecimalRounding.Round(value, places);
        return Trim((rounded == 0 ? 0 : rounded).ToString("F" + places, CultureInfo.InvariantCulture), format);   // no "-0"
    }

    private static string Exponent(int power, NumberFormat format) =>
        format.SuperscriptExponent ? ToSuperscript(power) : "^" + power.ToString(CultureInfo.InvariantCulture);

    private static string Trim(string number, NumberFormat format) => format.TrailingZeros ? number : TrimZeros(number);

    private static string TrimZeros(string number) =>
        number.Contains('.') ? number.TrimEnd('0').TrimEnd('.') : number;

    private static string ToSuperscript(int power)
    {
        var builder = new StringBuilder();
        if (power < 0)
            builder.Append('⁻');
        foreach (var digit in Math.Abs(power).ToString(CultureInfo.InvariantCulture))
            builder.Append(Superscripts[digit - '0']);
        return builder.ToString();
    }
}
