using System.Globalization;
using System.Text.RegularExpressions;
using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>
/// Drop-down lists of values for a definition (<see cref="Region.Options"/>): the values as the
/// user types them (S275, 6 m, 0.85) and as the formula holds them (LaTeX).
/// </summary>
public static partial class DropDowns
{
    [GeneratedRegex(@"^\\text\{""(?<text>.*)""\}$", RegexOptions.Singleline)]
    private static partial Regex QuotedText();

    [GeneratedRegex(@"^(?<number>[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?)\s*(?<unit>.*)$")]
    private static partial Regex NumberWithUnit();

    [GeneratedRegex(@"^\p{L}[\p{L}\p{N}]*(?:_[\p{L}\p{N}]+(?:,[\p{L}\p{N}]+)*)?$")]
    private static partial Regex TypedName();

    /// <summary>
    /// The LaTeX of a value typed for the list: a number, a number with a unit (6 m, 25 kN/m),
    /// or else a text (S275, "simply supported").
    /// </summary>
    public static string ToLatex(string typed)
    {
        var value = typed.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return ChoiceList.Text(value[1..^1]);
        if (NumberWithUnit().Match(value) is { Success: true } match
            && double.TryParse(match.Groups["number"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            var number = match.Groups["number"].Value.TrimStart('+');
            var unit = match.Groups["unit"].Value.Trim();
            if (unit.Length == 0)
                return number;
            if (ExpressionEngine.ParseUnit(unit) is { } parsed)
                return $@"{number}\,{LatexFormatter.Unit(parsed.Symbol)}";
        }
        return ChoiceList.Text(value);
    }

    /// <summary>A value of a list as the user would type it: S275, 6 m.</summary>
    public static string Typed(string latex)
    {
        if (QuotedText().Match(latex) is { Success: true } text)
        {
            // In quotes when it would read back as something else (a text such as "123").
            var plain = text.Groups["text"].Value;
            return ToLatex(plain) == latex ? plain : $"\"{plain}\"";
        }
        return LatexTranslator.Translate(latex).Text?.Trim() ?? latex;
    }

    /// <summary>What a value shows in the list: the text of a text value, the formula of any other.</summary>
    public static string Label(string latex) => QuotedText().Match(latex) is { Success: true } text ? text.Groups["text"].Value : Typed(latex);

    /// <summary>The LaTeX of a name typed for a new list (Material, f_ck, M_c,Rd); null when it is not a name.</summary>
    public static string? NameLatex(string typed)
    {
        var name = typed.Trim();
        if (!TypedName().IsMatch(name))
            return null;
        return Names.Latex(name.Replace(',', Names.SubscriptComma));
    }

    /// <summary>The name a definition defines, in its LaTeX (the part before ≔); null when the formula defines nothing.</summary>
    public static string? DefinedName(string content)
    {
        var at = content.IndexOf(@"\coloneq", StringComparison.Ordinal);
        return at > 0 ? content[..at].Trim() : null;
    }

    /// <summary>The definition of <paramref name="nameLatex"/> as <paramref name="valueLatex"/>.</summary>
    public static string Definition(string nameLatex, string valueLatex) => $@"{nameLatex}\coloneq {valueLatex}";
}
