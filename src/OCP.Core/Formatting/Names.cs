using System.Globalization;
using System.Text;

namespace OCP.Core.Formatting;

/// <summary>
/// How engineering names are written in OCP. A name is letters and digits with an optional
/// subscript after '_'. Two things engineers write are kept in the name itself:
/// commas in a subscript (M_{c,Rd} is the name <c>M_c‚Rd</c>, with <see cref="SubscriptComma"/>,
/// since a plain comma separates arguments) and accents (\bar{\lambda} is λ followed by a
/// combining macron).
/// </summary>
public static class Names
{
    /// <summary>U+201A, which stands for a comma inside a name's subscript.</summary>
    public const char SubscriptComma = '\u201A';

    private static readonly (string Command, char Mark)[] Accents =
    [
        ("bar", '\u0304'), ("overline", '\u0304'), ("hat", '\u0302'), ("widehat", '\u0302'),
        ("tilde", '\u0303'), ("widetilde", '\u0303'), ("dot", '\u0307'), ("ddot", '\u0308'),
    ];

    /// <summary>The combining mark of an accent command (bar, hat, tilde, dot, ddot).</summary>
    public static char Accent(string command) => Accents.First(a => a.Command == command).Mark;

    /// <summary>The name as it is shown to users: commas for the subscript comma.</summary>
    public static string Display(string name) => name.Replace(SubscriptComma, ',');

    /// <summary>
    /// LaTeX for a name, as the formula editor writes it: M_c‚Rd becomes M_{c,Rd}, λ̄_LT becomes
    /// \bar{\lambda}_{LT}, σ becomes \sigma.
    /// </summary>
    public static string Latex(string name)
    {
        var split = name.IndexOf('_');
        var baseName = split > 0 ? name[..split] : name;
        var subscript = split > 0 ? name[(split + 1)..] : null;
        var latex = Part(baseName);
        return subscript is { Length: > 0 } ? $"{latex}_{{{Part(subscript.Replace("_", "\\_"))}}}" : latex;
    }

    private static string Part(string text)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var letter = Greek.TryGetValue(c, out var command) ? $"\\{command} " : c == SubscriptComma ? "," : c.ToString();
            var mark = i + 1 < text.Length && CharUnicodeInfo.GetUnicodeCategory(text[i + 1]) == UnicodeCategory.NonSpacingMark
                ? Accents.FirstOrDefault(a => a.Mark == text[i + 1]).Command
                : null;
            if (mark is not null)
            {
                builder.Append('\\').Append(mark).Append('{').Append(letter.TrimEnd()).Append('}');
                i++;
            }
            else
            {
                builder.Append(letter);
            }
        }
        return builder.ToString().TrimEnd();
    }

    private static readonly Dictionary<char, string> Greek = new()
    {
        ['α'] = "alpha", ['β'] = "beta", ['γ'] = "gamma", ['δ'] = "delta", ['ε'] = "epsilon", ['ζ'] = "zeta", ['η'] = "eta",
        ['θ'] = "theta", ['ι'] = "iota", ['κ'] = "kappa", ['λ'] = "lambda", ['μ'] = "mu", ['ν'] = "nu", ['ξ'] = "xi",
        ['π'] = "pi", ['ρ'] = "rho", ['σ'] = "sigma", ['τ'] = "tau", ['υ'] = "upsilon", ['φ'] = "phi", ['χ'] = "chi",
        ['ψ'] = "psi", ['ω'] = "omega", ['Γ'] = "Gamma", ['Δ'] = "Delta", ['Θ'] = "Theta", ['Λ'] = "Lambda", ['Ξ'] = "Xi",
        ['Π'] = "Pi", ['Σ'] = "Sigma", ['Φ'] = "Phi", ['Ψ'] = "Psi", ['Ω'] = "Omega",
    };
}
