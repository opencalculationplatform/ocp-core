using OCP.Core.Formatting;
using System.Globalization;
using OCP.Core.Units;
using OCP.Engine;
using OCP.Engine.Worksheet;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>
/// Writes a plugin's <see cref="ComponentResult"/> as a <see cref="ComponentReport"/>: every value
/// formatted in the unit the plugin asked for, so the page and the Word and PDF reports show the
/// same text without knowing about plugins or units.
/// </summary>
public static class ReportFormatter
{
    /// <summary>Significant digits shown.</summary>
    public const int Digits = 4;

    /// <summary>The largest SVG kept for a visual; larger ones are dropped.</summary>
    public const int MaxSvgLength = 1024 * 1024;

    /// <summary>The report of a result.</summary>
    public static ComponentReport Format(ComponentResult result)
    {
        var report = result.Report;
        var sections = report.Sections.Select(s => new ComponentReportSection(s.Title, s.Items.Select(Line).ToList())).ToList();
        return new ComponentReport(report.Title, Status(result.Status), result.Summary, sections)
        {
            Utilization = result.Utilization,
            Standards = report.Standards,
            Assumptions = report.Assumptions,
            Warnings = report.Warnings,
            Limitations = report.Limitations,
            Errors = result.Errors,
            Visuals = result.Visuals.Where(v => IsSvg(v.Svg)).Select(v => new ComponentVisualView(v.Title, v.Svg)).ToList(),
        };
    }

    /// <summary>"passed", "failed", "calculated" or "error".</summary>
    public static string Status(ComponentStatus status) => status.ToString().ToLowerInvariant();

    private static ComponentReportLine Line(ReportItem item) => item switch
    {
        ReportParagraph p => new ComponentReportLine("text", p.Text, string.Empty, string.Empty, string.Empty, null),
        ReportValue v => new ComponentReportLine("value", v.Label, v.Symbol, string.Empty, Quantity(v.Value), v.Source),
        ReportStep s => new ComponentReportLine("step", s.Label, s.Symbol, s.Substitution is null ? s.Formula : $"{s.Formula} = {s.Substitution}", Quantity(s.Result), s.Clause),
        ReportCheck c => new ComponentReportLine("check", c.Label,
            c.Symbols is { } symbols ? $"{symbols.Action} / {symbols.Resistance}" : string.Empty,
            string.Empty,
            c.Action.Unit is null && c.Resistance.Value.Magnitude == 1 && c.Resistance.Value.Dimension.IsDimensionless
                ? $"{Number(c.Utilization)} ≤ 1"
                : $"{Quantity(c.Action)} {(c.Passed ? "≤" : ">")} {Quantity(c.Resistance)}",
            c.Clause)
        {
            Utilization = c.Utilization,
            Passed = c.Passed,
        },
        _ => new ComponentReportLine("text", item.ToString() ?? string.Empty, string.Empty, string.Empty, string.Empty, null),
    };

    /// <summary>A value in the unit asked for, e.g. "355 MPa"; a plain number when there is no unit and no dimension.</summary>
    public static string Quantity(ReportQuantity quantity)
    {
        var value = quantity.Value;
        if (quantity.Unit is { } symbol && ExpressionEngine.ParseUnit(symbol) is { } unit && unit.Dimension == value.Dimension)
            return $"{Number(value.Magnitude / unit.Scale)} {Pretty(symbol)}";
        if (value.Dimension.IsDimensionless)
            return Number(value.Magnitude);
        var preferred = UnitFormatter.PreferredUnit(value.Dimension);
        return $"{Number(value.Magnitude / preferred.Scale)} {Pretty(preferred.Symbol)}";
    }

    /// <summary>A number to <see cref="Digits"/> significant digits, without exponent between 10⁻³ and 10⁶.</summary>
    public static string Number(double value)
    {
        if (double.IsNaN(value))
            return "—";
        if (double.IsInfinity(value))
            return value > 0 ? "∞" : "−∞";
        if (value == 0)
            return "0";
        var magnitude = Math.Abs(value);
        if (magnitude >= 1e6 || magnitude < 1e-3)
            return value.ToString("0.###E+0", CultureInfo.InvariantCulture).Replace("-", "−");
        var decimals = Math.Max(0, Digits - 1 - (int)Math.Floor(Math.Log10(magnitude)));
        var rounded = DecimalRounding.Round(value, Math.Min(decimals, 15));
        return rounded.ToString("0." + new string('#', Math.Max(decimals, 1)), CultureInfo.InvariantCulture).Replace("-", "−");
    }

    // kN*m → kN·m, mm^4 → mm⁴, m^-1 → m⁻¹.
    private static string Pretty(string symbol)
    {
        var text = symbol.Replace("*", "·");
        var result = new System.Text.StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '^')
            {
                result.Append(text[i]);
                continue;
            }
            i++;
            while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '-'))
            {
                result.Append(text[i] switch { '-' => '⁻', '0' => '⁰', '1' => '¹', '2' => '²', '3' => '³', '4' => '⁴', '5' => '⁵', '6' => '⁶', '7' => '⁷', '8' => '⁸', _ => '⁹' });
                i++;
            }
            i--;
        }
        return result.ToString();
    }

    // Only a complete SVG element of a sane size is passed on; it is shown as an image, where scripts never run.
    private static bool IsSvg(string svg) =>
        svg.Length <= MaxSvgLength && svg.TrimStart().StartsWith("<svg", StringComparison.Ordinal) && svg.TrimEnd().EndsWith("</svg>", StringComparison.Ordinal);
}
