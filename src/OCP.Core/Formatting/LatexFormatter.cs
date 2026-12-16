using System.Text;

namespace OCP.Core.Formatting;

/// <summary>
/// Writes results as LaTeX for the formula renderer: numbers with \times10^{n} and units
/// in upright type, e.g. <c>112.5\,\mathrm{kN}\cdot\mathrm{m}</c>.
/// </summary>
/// <remarks>
/// Input is limited to EngCal's own number formatting and unit symbols (letters, digits,
/// '*', '/', '^', '(', ')', '-'), so the output cannot carry arbitrary LaTeX.
/// </remarks>
public static class LatexFormatter
{
    public static string Number(double value, NumberFormat? format = null)
    {
        var plain = NumberFormatter.Format(value, (format ?? NumberFormat.Default) with { SuperscriptExponent = false });
        var marker = plain.IndexOf("×10^", StringComparison.Ordinal);
        return marker < 0
            ? plain
            : $"{plain[..marker]}\\times10^{{{plain[(marker + 4)..]}}}";
    }

    /// <summary>
    /// A text value in quotes, as <c>\text{"Weld OK"}</c>: every character that means something
    /// to LaTeX is escaped, so the text shows exactly as written and carries no commands.
    /// </summary>
    public static string Text(string text)
    {
        var latex = new StringBuilder(@"\text{""");
        foreach (var c in text)
        {
            latex.Append(c switch
            {
                '\\' => @"\textbackslash ",
                '{' or '}' or '#' or '$' or '%' or '&' or '_' => $@"\{c}",
                '^' => @"\textasciicircum ",
                '~' => @"\textasciitilde ",
                '"' => "''",
                _ when char.IsControl(c) => " ",
                _ => c.ToString(),
            });
        }
        return latex.Append(@"""}").ToString();
    }

    public static string Quantity(double value, string unitSymbol, NumberFormat? format = null)
    {
        // Mathcad's ways of showing a value: degrees, minutes, seconds; hours, minutes, seconds;
        // feet and inches. The value is in degrees, seconds or feet.
        switch (unitSymbol)
        {
            case "DMS" when double.IsFinite(value):
            {
                var (sign, degrees, minutes, seconds) = Sexagesimal(value, format);
                return $"{sign}{degrees}^{{\\circ}}{minutes}'{seconds}''";
            }
            case "hhmmss" when double.IsFinite(value):
            {
                var (sign, hours, minutes, seconds) = Sexagesimal(value / 3600, format);
                return $"{sign}{hours}:{minutes:00}:{(seconds.Length == 1 || seconds.StartsWith('.') ? "0" : "")}{seconds}";
            }
            case "FIF" when double.IsFinite(value):
            {
                var sign = value < 0 ? "-" : "";
                var feet = Math.Floor(Math.Abs(value));
                var inches = Math.Round((Math.Abs(value) - feet) * 12, 9);
                if (inches >= 12)
                    (feet, inches) = (feet + 1, 0);
                return $"{sign}{feet:0}'\\,{Number(inches, format)}''";
            }
        }
        var number = Number(value, format);
        return unitSymbol.Length == 0 ? number : $"{number}\\,{Unit(unitSymbol)}";
    }

    // A value in units of 60ths: whole units, whole 60ths, and 3600ths as the format writes them.
    private static (string Sign, string Units, int Sixtieths, string Remainder) Sexagesimal(double value, NumberFormat? format)
    {
        var sign = value < 0 ? "-" : "";
        var total = Math.Abs(value);
        var units = Math.Floor(total);
        var sixtieths = (int)Math.Floor((total - units) * 60);
        var rest = Number(((total - units) * 60 - sixtieths) * 60, format);
        // 59.9996 shown as 60 is the next whole sixtieth.
        if (double.TryParse(rest, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var shown) && shown >= 60)
            (sixtieths, rest) = (sixtieths + 1, "0");
        if (sixtieths >= 60)
            (units, sixtieths) = (units + 1, 0);
        return (sign, units.ToString("0", System.Globalization.CultureInfo.InvariantCulture), sixtieths, rest);
    }

    /// <summary>Converts a unit symbol such as <c>kg*m^2/(s^3*A)</c> or <c>m^(1/2)</c> to LaTeX.</summary>
    public static string Unit(string symbol)
    {
        var latex = new StringBuilder();
        var i = 0;
        while (i < symbol.Length)
        {
            var c = symbol[i];
            // A unit's name: letters, then letters, digits, _ (a_0), ° and ¤ (Δ°C, ¤).
            if (char.IsLetter(c) || c is '°' or '¤')
            {
                var start = i;
                while (i < symbol.Length && (char.IsLetterOrDigit(symbol[i]) || symbol[i] is '_' or '°' or '¤'))
                    i++;
                var name = symbol[start..i];
                var subscript = name.IndexOf('_');
                latex.Append(subscript < 0 ? $"\\mathrm{{{name}}}" : $"\\mathrm{{{name[..subscript]}}}_{{\\mathrm{{{name[(subscript + 1)..]}}}}}");
                continue;
            }

            switch (c)
            {
                case '*':
                    latex.Append("\\cdot");
                    i++;
                    break;
                case '^':
                {
                    latex.Append('^');
                    i++;
                    var start = i;
                    if (i < symbol.Length && symbol[i] == '(')
                    {
                        var close = symbol.IndexOf(')', i);
                        if (close < 0)
                            throw new FormatException($"Unbalanced parentheses in unit '{symbol}'.");
                        latex.Append('{').Append(symbol, i + 1, close - i - 1).Append('}');
                        i = close + 1;
                    }
                    else
                    {
                        if (i < symbol.Length && symbol[i] == '-')
                            i++;
                        while (i < symbol.Length && char.IsAsciiDigit(symbol[i]))
                            i++;
                        latex.Append('{').Append(symbol, start, i - start).Append('}');
                    }
                    break;
                }
                case '/' or '(' or ')':
                    latex.Append(c);
                    i++;
                    break;
                default:
                    if (!char.IsAsciiDigit(c))
                        throw new FormatException($"Unexpected character '{c}' in unit '{symbol}'.");
                    latex.Append(c);
                    i++;
                    break;
            }
        }
        return latex.ToString();
    }
}
