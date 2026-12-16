using System.Text;
using System.Text.RegularExpressions;
using OCP.Core.Diagnostics;
using OCP.Core.Formatting;
using OCP.Core.Units;

namespace OCP.Engine.Syntax;

/// <summary>The EngCal text for a LaTeX formula, or why there is none.</summary>
public sealed record LatexTranslation(string? Text, Diagnostic? Error)
{
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(Text))]
    public bool IsSuccess => Text is not null;
}

/// <summary>
/// Converts the LaTeX produced by the formula editor into EngCal syntax, which the parser
/// then checks as usual. Only a documented subset is accepted; anything else is
/// reported as unsupported rather than guessed, so a formula never means something
/// other than what it shows.
/// </summary>
/// <remarks>
/// Supported: digits, letters and Greek letters, + - * / = , ( ), \cdot \times \div,
/// ^{…}, _{…}, \frac, \sqrt (with optional index), \left( \right), \left| \right| (abs),
/// \coloneq (:=), \mathrm/\text/\operatorname, \placeholder, spacing commands,
/// \sin \cos \tan \arcsin \arccos \arctan \ln \log \exp \max \min, \pi, \degree and ^{\circ}.
/// Comparisons: &lt; &gt; \le \ge \ne (also \lt \gt \leq \geq \neq, == and !=).
/// Matrices: \begin{bmatrix} a &amp; b \\ c &amp; d \end{bmatrix} (or pmatrix, matrix) becomes
/// [a,b;c,d], and M\left[i,j\right] (or M[i,j]) is an element, counting from 0.
/// Text: \text{"Weld OK"} (the quotes may also be '' and `` or “ ”, as the editor writes them)
/// or "Weld OK" becomes "Weld OK"; TeX escapes such as \_ and \textbackslash are undone.
/// Vectorize: \overrightarrow{x} (or \vec{x}) becomes vectorize(x).
/// Logic: \land \lor \lnot (also \wedge \vee \neg). Conditions: \begin{cases} v_1 &amp; \text{if } c_1
/// \\ v_2 &amp; \text{otherwise} \end{cases} becomes if(c_1,v_1,v_2).
/// Units keep the Engine's rule that they follow a number: 25\frac{kN}{m} becomes 25kN/m
/// when every factor of the fraction is a known unit.
/// </remarks>
public static partial class LatexTranslator
{
    public const int MaxLength = 20_000;
    private const int MaxDepth = 200;

    private static readonly Dictionary<string, string> Greek = new(StringComparer.Ordinal)
    {
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ε", ["varepsilon"] = "ε",
        ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ", ["vartheta"] = "ϑ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π", ["rho"] = "ρ", ["sigma"] = "σ",
        ["tau"] = "τ", ["upsilon"] = "υ", ["phi"] = "φ", ["varphi"] = "φ", ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω",
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ", ["Xi"] = "Ξ", ["Pi"] = "Π",
        ["Sigma"] = "Σ", ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",
    };

    // Operator names that become EngCal function or unit names. A trailing space keeps
    // them from merging with the following letters ("\sin x" must not become "sinx").
    private static readonly Dictionary<string, string> Operators = new(StringComparer.Ordinal)
    {
        ["sin"] = "sin", ["cos"] = "cos", ["tan"] = "tan", ["cot"] = "cot", ["arcsin"] = "asin", ["arccos"] = "acos", ["arctan"] = "atan",
        ["ln"] = "ln", ["log"] = "log", ["exp"] = "exp", ["max"] = "max", ["min"] = "min", ["deg"] = "deg", ["degree"] = "deg",
        ["det"] = "det", ["sec"] = "sec", ["csc"] = "csc", ["arccot"] = "acot", ["sinh"] = "sinh", ["cosh"] = "cosh", ["tanh"] = "tanh", ["coth"] = "coth",
        ["arcsinh"] = "asinh", ["arccosh"] = "acosh", ["arctanh"] = "atanh", ["gcd"] = "gcd",
    };

    private static readonly HashSet<string> Spacing = new(StringComparer.Ordinal)
    {
        ",", ";", ":", "!", " ", "quad", "qquad", "thinspace", "medspace", "thickspace", "enspace",
    };

    private static readonly HashSet<string> TextStyles = new(StringComparer.Ordinal)
    {
        "mathrm", "text", "textrm", "textnormal", "operatorname", "mathit", "mathbf", "mathsf", "textit", "textbf", "mathup",
        "mathrel", "mathbin", "mathord", "mathopen", "mathclose", "mathpunct",
    };

    [GeneratedRegex(@"\G\s*(?:\\mathrm\{(?<scale>[CF])\}|\{(?<scale>[CF])\}|(?<scale>[CF])(?![A-Za-z]))")]
    private static partial Regex DegreeScale();

    public static LatexTranslation Translate(string latex)
    {
        if (latex.Length > MaxLength)
            return Fail(DiagnosticCode.ExpressionTooLong, $"The formula is longer than {MaxLength} characters.");

        try
        {
            var reader = new Reader(latex);
            var text = reader.Sequence(depth: 0, untilCloseBrace: false);
            return new LatexTranslation(text.Trim(), null);
        }
        catch (TranslationError e)
        {
            return new LatexTranslation(null, new Diagnostic(e.Code, e.Message, default));
        }
    }

    private static LatexTranslation Fail(DiagnosticCode code, string message) =>
        new(null, new Diagnostic(code, message, default));

    /// <summary>True when every '*'-separated factor is a known unit with an optional numeric exponent.</summary>
    private static bool IsUnitExpression(string text)
    {
        if (text.Length == 0)
            return false;
        foreach (var factor in text.Split('*'))
        {
            var match = UnitFactor().Match(factor);
            if (!match.Success || !UnitCatalog.Contains(match.Groups["name"].Value))
                return false;
        }
        return true;
    }

    /// <summary>True for a number followed by a unit, such as "5kN" or "9.81m/s^2".</summary>
    private static bool IsQuantityLiteral(string text)
    {
        var match = QuantityLiteral().Match(text);
        return match.Success && IsUnitExpression(match.Groups["unit"].Value.Replace('/', '*'));
    }

    [GeneratedRegex(@"^(?<name>\p{L}+)(\^-?\d+(\.\d+)?)?$")]
    private static partial Regex UnitFactor();

    [GeneratedRegex(@"^\d*\.?\d+(e[+-]?\d+)?(?<unit>\p{L}.*)$")]
    private static partial Regex QuantityLiteral();

    [GeneratedRegex(@"^[+-]?\d*\.?\d+$")]
    private static partial Regex SignedNumber();

    // Letters and digits, in parts separated by commas as engineers write them: M_{c,Rd}, W_{pl,y}.
    [GeneratedRegex(@"^[\p{L}\p{N}\p{Mn}]+(,[\p{L}\p{N}\p{Mn}]+)*$")]
    private static partial Regex Subscript();

    // The word "if" that opens the condition of a \begin{cases} row: \text{if }, \mathrm{if} or a bare if.
    [GeneratedRegex(@"^\s*(?:\\(?:text|textrm|mathrm|operatorname)\{\s*if\s*\}|if(?![a-zA-Z]))")]
    private static partial Regex CaseCondition();

    // The condition of the last \begin{cases} row, the one that applies when no other does.
    [GeneratedRegex(@"^\s*(?:\\(?:text|textrm|mathrm|operatorname)\{\s*(?:otherwise|else)\s*\}|otherwise|else)?\s*$")]
    private static partial Regex Otherwise();

    [GeneratedRegex(@"^(?<name>[\p{L}\p{N}]+)(?<call>\(.*\))$")]
    private static partial Regex SubscriptedCall();

    // The differential that closes an integral: \mathrm{d}x (or \operatorname{d}, \differentialD),
    // or a plain d after a space; x may be a letter, a Greek letter or a subscripted name, and
    // may itself be upright (\mathrm{d}\mathrm{x}). The formula editor also writes \mathrm{dx}
    // when the variable is typed straight after the template's upright d.
    [GeneratedRegex(@"(?:\\mathrm\{d\}|\\operatorname\{d\}|\\differentialD|(?:\\[,;:! ]|\s)+d)\s*(?:\\mathrm\{(?<variable>[a-zA-Z])\}|(?<variable>\\[a-zA-Z]+|[a-zA-Z](?:_\{[a-zA-Z0-9]+\}|_[a-zA-Z0-9])?))|\\(?:mathrm|operatorname)\{d\s*(?<variable>[a-zA-Z])\}")]
    private static partial Regex Differential();

    private sealed class TranslationError(DiagnosticCode code, string message) : Exception(message)
    {
        public DiagnosticCode Code { get; } = code;
    }

    private sealed class Reader(string latex)
    {
        private int _position;

        private bool AtEnd => _position >= latex.Length;

        private char Current => latex[_position];

        public string Sequence(int depth, bool untilCloseBrace)
        {
            if (depth > MaxDepth)
                throw new TranslationError(DiagnosticCode.ExpressionTooDeep, $"The formula is nested more than {MaxDepth} levels deep.");

            var output = new StringBuilder();
            while (!AtEnd)
            {
                var c = Current;
                switch (c)
                {
                    case '}' when untilCloseBrace:
                        _position++;
                        return output.ToString();
                    case '}':
                        throw Unsupported("an unmatched '}'");
                    case '{':
                    {
                        _position++;
                        var inner = Sequence(depth + 1, untilCloseBrace: true);
                        output.Append(inner == "," ? "." : inner); // "{,}" is a decimal comma
                        break;
                    }
                    case '^':
                        _position++;
                        Superscript(output, depth);
                        break;
                    case '_':
                    {
                        _position++;
                        var subscript = Argument(depth).Trim();
                        TrimEnd(output);
                        if (Subscript().IsMatch(subscript))
                        {
                            output.Append('_').Append(subscript.Replace(',', Names.SubscriptComma));
                            break;
                        }
                        // The editor keeps typing inside a subscript until the caret leaves it, so
                        // "I_rect(b,h)" often arrives as I_{rect(b,h)}: a name followed by a call.
                        var call = SubscriptedCall().Match(subscript);
                        if (!call.Success)
                            throw Unsupported($"the subscript '{subscript}'; subscripts may only contain letters and digits");
                        output.Append('_').Append(call.Groups["name"].Value).Append(call.Groups["call"].Value);
                        break;
                    }
                    case '\\':
                        Command(output, depth);
                        break;
                    case '|':
                        throw Unsupported("'|'; write abs(x) for an absolute value");
                    case '"':
                    {
                        // "text" typed straight into the formula.
                        var close = latex.IndexOf('"', _position + 1);
                        if (close < 0)
                            throw Unsupported("a text without its closing '\"'");
                        output.Append('"').Append(PlainText(latex[(_position + 1)..close])).Append('"');
                        _position = close + 1;
                        break;
                    }
                    case '!' when _position + 1 < latex.Length && latex[_position + 1] == '=':
                        output.Append("!=");
                        _position += 2;
                        break;
                    default:
                        if (char.IsWhiteSpace(c))
                        {
                            _position++;
                            break;
                        }
                        // [ ] index a matrix (M[i] or M[i,j]); < > compare; ° and ¤ are in unit names (Δ°C, ¤).
                        if (char.IsLetterOrDigit(c) || "+-*/=,.():[]<>∧∨¬°¤".Contains(c))
                        {
                            output.Append(c);
                            _position++;
                            break;
                        }
                        throw Unsupported($"the character '{c}'");
                }
            }

            if (untilCloseBrace)
                throw Unsupported("a '{' without a matching '}'");
            return output.ToString();
        }

        private void Superscript(StringBuilder output, int depth)
        {
            SkipSpaces();
            if (IsCircle())
            {
                DegreeSign(output);
                return;
            }

            var exponent = Argument(depth).Trim();
            if (exponent.Length == 0)
                throw Unsupported("an empty exponent");
            TrimEnd(output);
            // Plain numbers stay bare so unit exponents keep working: m^2, m^-1.
            output.Append(SignedNumber().IsMatch(exponent) ? $"^{exponent}" : $"^({exponent})");
        }

        // A degree sign: °C or °F when C or F follows (20 °C is a temperature), else degrees.
        private void DegreeSign(StringBuilder output)
        {
            if (DegreeScale().Match(latex, _position) is { Success: true } scale)
            {
                _position += scale.Length;
                TrimEnd(output);
                output.Append('°').Append(scale.Groups["scale"].Value);
                return;
            }
            output.Append(" deg ");
        }

        // ^\circ or ^{\circ}: the degree sign.
        private bool IsCircle()
        {
            foreach (var form in (string[])["\\circ", "{\\circ}"])
            {
                if (string.CompareOrdinal(latex, _position, form, 0, form.Length) == 0)
                {
                    _position += form.Length;
                    return true;
                }
            }
            return false;
        }

        private void Command(StringBuilder output, int depth)
        {
            var name = CommandName();

            if (Spacing.Contains(name))
                return;

            switch (name)
            {
                case "cdot" or "times" or "ast":
                    output.Append('*');
                    return;
                case "%":
                    output.Append('%');   // 10\% is 10 percent
                    return;
                case "div":
                    output.Append('/');
                    return;
                case "lim":
                    Limit(output, depth);
                    return;
                case "infty" when _inLimit:
                    output.Append(" infinity ");   // only where a limit goes to
                    return;
                case "rightarrow" or "to" or "longrightarrow" or "Rightarrow":
                    output.Append('→');   // symbolic evaluation, as Mathcad's
                    return;
                case "equiv":
                    output.Append('≡');   // a global definition, as Mathcad's
                    return;
                case "coloneq" or "coloneqq" or "colonequals":
                    output.Append(":=");
                    return;
                case "pi":
                    output.Append('π');
                    return;
                case "left":
                    output.Append(Delimiter(opening: true));
                    return;
                case "right":
                    TrimEnd(output);
                    output.Append(Delimiter(opening: false));
                    return;
                case "lvert":
                    output.Append("abs(");
                    return;
                case "rvert":
                    output.Append(')');
                    return;
                case "frac" or "dfrac" or "tfrac":
                    Fraction(output, depth);
                    return;
                case "sqrt":
                {
                    var index = OptionalArgument(depth);
                    var radicand = Argument(depth);
                    output.Append(index is null ? $"sqrt({radicand})" : $"(({radicand})^(1/({index})))");
                    return;
                }
                case "placeholder":
                    OptionalArgument(depth);
                    output.Append(Argument(depth));
                    return;
                case "lt":
                    output.Append('<');
                    return;
                case "gt":
                    output.Append('>');
                    return;
                case "le" or "leq" or "leqslant":
                    output.Append("<=");
                    return;
                case "ge" or "geq" or "geqslant":
                    output.Append(">=");
                    return;
                case "ne" or "neq":
                    output.Append("!=");
                    return;
                case "land" or "wedge":
                    output.Append('∧');
                    return;
                case "lor" or "vee":
                    output.Append('∨');
                    return;
                case "lnot" or "neg":
                    output.Append('¬');
                    return;
                case "begin":
                    Matrix(output, depth);
                    return;
                case "sum":
                    Sum(output, depth);
                    return;
                case "bar" or "overline" or "hat" or "widehat" or "tilde" or "widetilde" or "dot" or "ddot":
                {
                    // An accented letter is a name of its own: \bar{\lambda} is λ̄, written λ and a combining mark.
                    var accented = Argument(depth).Trim();
                    if (accented.Length != 1 || !char.IsLetter(accented[0]))
                        throw Unsupported($"\\{name} over '{accented}'; an accent goes over one letter, e.g. \\bar{{\\lambda}}");
                    output.Append(accented).Append(Names.Accent(name));
                    return;
                }
                case "overrightarrow" or "vec":
                    // Mathcad's vectorize arrow: the expression under it, element by element.
                    output.Append("vectorize(").Append(Argument(depth)).Append(')');
                    return;
                case "int":
                    Integral(output, depth);
                    return;
            }

            if (TextStyles.Contains(name))
            {
                if (name is "text" or "textrm" or "textnormal" or "mathrm" && QuotedText() is { } quoted)
                    output.Append('"').Append(quoted).Append('"');
                else
                    output.Append(Argument(depth));
                return;
            }

            if (Greek.TryGetValue(name, out var letter))
            {
                output.Append(letter);
                return;
            }

            if (name == "degree")
            {
                DegreeSign(output);
                return;
            }

            if (name == "log" && LogBase(depth) is { } logarithm)
            {
                output.Append(logarithm);
                return;
            }

            if (Operators.TryGetValue(name, out var operatorName))
            {
                output.Append(' ').Append(operatorName).Append(' ');
                return;
            }

            throw Unsupported($"'\\{name}'");
        }

        // The text of \text{"Weld OK"}, when the group is one quoted text; otherwise null and
        // nothing is read.
        private string? QuotedText()
        {
            var start = _position;
            SkipSpaces();
            if (AtEnd || Current != '{')
            {
                _position = start;
                return null;
            }
            // The group, to its matching brace; escaped braces \{ \} do not count.
            var depth = 0;
            var end = _position;
            for (; end < latex.Length; end++)
            {
                if (latex[end] == '\\')
                    end++;
                else if (latex[end] == '{')
                    depth++;
                else if (latex[end] == '}' && --depth == 0)
                    break;
            }
            if (end >= latex.Length)
            {
                _position = start;
                return null;
            }
            var group = latex[(_position + 1)..end].Trim();
            var open = Array.Find(OpeningQuotes, q => group.StartsWith(q, StringComparison.Ordinal));
            var close = Array.Find(ClosingQuotes, q => group.EndsWith(q, StringComparison.Ordinal));
            if (open is null || close is null || group.Length < open.Length + close.Length)
            {
                _position = start;
                return null;
            }
            _position = end + 1;
            return PlainText(group[open.Length..^close.Length]);
        }

        private static readonly string[] OpeningQuotes = ["''", "``", "\"", "“"];
        private static readonly string[] ClosingQuotes = ["''", "\"", "”"];

        // The characters of a text written in TeX: escapes undone, braces dropped. A text
        // may not contain a quote, and any other command is refused rather than guessed.
        private static string PlainText(string tex)
        {
            var text = new StringBuilder();
            for (var i = 0; i < tex.Length; i++)
            {
                var c = tex[i];
                if (c is '{' or '}')
                    continue;
                if (c == '~')
                {
                    text.Append(' ');
                    continue;
                }
                if (c is '"' or '“' or '”' || (c is '\'' or '`' && i + 1 < tex.Length && tex[i + 1] == c))
                    throw Unsupported("a quote inside a text");
                if (c != '\\')
                {
                    text.Append(char.IsControl(c) ? ' ' : c);
                    continue;
                }
                if (++i >= tex.Length)
                    throw Unsupported("a '\\' at the end of a text");
                if (!char.IsAsciiLetter(tex[i]))
                {
                    // \{ \} \# \$ \% \& \_ are the characters, as is \!, which is how the editor
                    // writes "!" in a text; \  \, \; \: are spaces.
                    text.Append(tex[i] is ' ' or ',' or ';' or ':' ? ' ' : tex[i]);
                    continue;
                }
                var start = i;
                while (i < tex.Length && char.IsAsciiLetter(tex[i]))
                    i++;
                var command = tex[start..i];
                if (i < tex.Length && tex[i] == ' ')
                    i++;   // TeX takes the space after a command word as its end
                i--;
                text.Append(command switch
                {
                    "textbackslash" => "\\",
                    "textasciicircum" => "^",
                    "textasciitilde" => "~",
                    "quad" or "qquad" or "space" => " ",
                    _ => throw Unsupported($"'\\{command}' inside a text"),
                });
            }
            return text.ToString();
        }

        // \sum_{i=1}^{n} body becomes sum(i,1,n,(body)); the body runs to the end of the term.
        private void Sum(StringBuilder output, int depth)
        {
            var (lower, upper) = Limits(depth, "a sum");
            var equals = lower.IndexOf('=');
            if (equals <= 0)
                throw Unsupported("a sum without an index, e.g. \\sum_{i=1}^{n}");
            var index = lower[..equals].Trim();
            var first = lower[(equals + 1)..].Trim();
            if (!Subscript().IsMatch(index.Replace("_", string.Empty)) || first.Length == 0)
                throw Unsupported($"the sum index '{lower}'; write it as i=1");

            var body = Translate(TermLatex(stopAtSigns: true), depth, "the sum");
            output.Append($"sum({index},{first},{upper},({body}))");
        }

        // \lim_{x\to a} f becomes limit(x,(a),(f)): f to the end of the term.
        private bool _inLimit;

        private void Limit(StringBuilder output, int depth)
        {
            SkipSpaces();
            if (AtEnd || Current != '_')
                throw Unsupported("a limit without its approach; write \\lim_{x\\to a}");
            _position++;
            _inLimit = true;
            string approach;
            try
            {
                approach = Argument(depth);
            }
            finally
            {
                _inLimit = false;
            }
            var arrow = approach.IndexOf('→');
            if (arrow <= 0)
                throw Unsupported($"the limit '{approach}'; write it as x→a below lim");
            var variable = approach[..arrow].Trim();
            var target = approach[(arrow + 1)..].Trim();
            if (!Subscript().IsMatch(variable.Replace("_", string.Empty)) || target.Length == 0)
                throw Unsupported($"the limit '{approach}'; write it as x→a below lim");
            var body = Translate(TermLatex(stopAtSigns: true), depth, "the limit");
            output.Append($"limit({variable},({target}),({body}))");
        }

        // \int_{a}^{b} f \,\mathrm{d}x becomes integral(x,a,b,(f)).
        private void Integral(StringBuilder output, int depth)
        {
            SkipSpaces();
            var definite = !AtEnd && Current is '_' or '^';
            var (from, to) = definite ? Limits(depth, "an integral") : (string.Empty, string.Empty);
            var start = _position;
            var match = Differential().Match(latex, _position);
            // The differential must close the integral at the same nesting level.
            while (match.Success && Depth(latex, start, match.Index) != 0)
                match = match.NextMatch();
            if (!match.Success)
                throw new TranslationError(DiagnosticCode.UnsupportedNotation,
                    "The integral has no differential: end it with d and the variable, e.g. \\int_0^1 x^2\\,\\mathrm{d}x (the Integral template does).");

            var integrand = latex[start..match.Index];
            _position = match.Index + match.Length;
            var variable = new Reader(match.Groups["variable"].Value).Sequence(depth + 1, untilCloseBrace: false).Trim();
            var body = Translate(integrand, depth, "the integral");
            output.Append(definite ? $"integral({variable},{from},{to},({body}))" : $"antiderivative({variable},({body}))");
        }

        // _{lower}^{upper} in either order; both are required.
        private (string Lower, string Upper) Limits(int depth, string what)
        {
            string? lower = null, upper = null;
            for (var i = 0; i < 2; i++)
            {
                SkipSpaces();
                if (AtEnd)
                    break;
                if (Current == '_' && lower is null)
                {
                    _position++;
                    lower = Argument(depth).Trim();
                }
                else if (Current == '^' && upper is null)
                {
                    _position++;
                    upper = Argument(depth).Trim();
                }
            }
            if (string.IsNullOrEmpty(lower) || string.IsNullOrEmpty(upper))
                throw Unsupported($"{what} without both its limits");
            return (lower, upper);
        }

        private static string Translate(string body, int depth, string what)
        {
            var text = new Reader(body).Sequence(depth + 1, untilCloseBrace: false).Trim();
            return text.Length > 0 ? text : throw Unsupported($"{what} with nothing to add up");
        }

        // The LaTeX of the rest of the current term: up to a '+', '-', '=', comparison or
        // ',' at this nesting level, or the end of the enclosing group.
        private string TermLatex(bool stopAtSigns)
        {
            SkipSpaces();
            var start = _position;
            var depth = 0;
            while (!AtEnd)
            {
                var c = Current;
                if (c == '{')
                    depth++;
                else if (c == '}')
                {
                    if (depth == 0)
                        break;
                    depth--;
                }
                else if (c == '\\')
                {
                    var name = PeekCommand();
                    if (name == "left")
                        depth++;
                    else if (name == "right")
                    {
                        if (depth == 0)
                            break;
                        depth--;
                    }
                    else if (depth == 0 && name is "le" or "leq" or "ge" or "geq" or "ne" or "neq" or "lt" or "gt" or "coloneq" or "\\"
                             or "land" or "lor" or "wedge" or "vee" or "rightarrow" or "to" or "longrightarrow" or "Rightarrow" or "equiv")
                        break;
                    _position += 1 + Math.Max(1, name.Length);
                    continue;
                }
                else if (depth == 0 && _position > start && ((stopAtSigns && c is '+' or '-') || c is '=' or '<' or '>' or ',' or '&'))
                    break;
                _position++;
            }
            return latex[start.._position];
        }

        private string PeekCommand()
        {
            var i = _position + 1;
            if (i >= latex.Length)
                return string.Empty;
            if (!char.IsAsciiLetter(latex[i]))
                return latex[i].ToString();
            var end = i;
            while (end < latex.Length && char.IsAsciiLetter(latex[end]))
                end++;
            return latex[i..end];
        }

        // Brace and \left/\right nesting of latex[from..to].
        private static int Depth(string latex, int from, int to)
        {
            var depth = 0;
            for (var i = from; i < to; i++)
            {
                if (latex[i] == '{')
                    depth++;
                else if (latex[i] == '}')
                    depth--;
                else if (string.CompareOrdinal(latex, i, @"\left", 0, 5) == 0)
                    depth++;
                else if (string.CompareOrdinal(latex, i, @"\right", 0, 6) == 0)
                    depth--;
            }
            return depth;
        }

        // \begin{bmatrix} a & b \\ c & d \end{bmatrix} (also pmatrix and matrix) becomes [a,b;c,d].
        private void Matrix(StringBuilder output, int depth)
        {
            var environment = Argument(depth).Trim();
            if (environment == "cases")
            {
                Cases(output, depth);
                return;
            }
            if (environment is not ("bmatrix" or "pmatrix" or "matrix" or "Bmatrix"))
                throw Unsupported($"the '{environment}' environment");

            var end = $@"\end{{{environment}}}";
            var close = latex.IndexOf(end, _position, StringComparison.Ordinal);
            if (close < 0)
                throw Unsupported($"a matrix without '{end}'");
            var body = latex[_position..close];
            _position = close + end.Length;
            if (body.Contains(@"\begin", StringComparison.Ordinal))
                throw Unsupported("a matrix inside a matrix");

            var rows = SplitTopLevel(body, @"\\").Where(row => row.Trim().Length > 0).ToList();
            if (rows.Count == 0)
                throw Unsupported("an empty matrix");
            output.Append('[');
            for (var r = 0; r < rows.Count; r++)
            {
                if (r > 0)
                    output.Append(';');
                var cells = SplitTopLevel(rows[r], "&");
                for (var c = 0; c < cells.Count; c++)
                {
                    var cell = new Reader(cells[c]).Sequence(depth + 1, untilCloseBrace: false).Trim();
                    if (cell.Length == 0)
                        throw Unsupported("an empty matrix element");
                    if (c > 0)
                        output.Append(',');
                    output.Append(cell);
                }
            }
            output.Append(']');
        }

        // \begin{cases} value & \text{if } condition \\ … \\ value & \text{otherwise} \end{cases}
        // becomes if((condition),(value),…,(value)). A row without a condition (or with
        // "otherwise" or "else") gives the value when no condition holds, and must come last.
        private void Cases(StringBuilder output, int depth)
        {
            const string end = @"\end{cases}";
            var close = EnvironmentEnd(_position, "cases");
            if (close < 0)
                throw Unsupported($"a condition without '{end}'");
            var body = latex[_position..close];
            _position = close + end.Length;

            var rows = SplitTopLevel(body, @"\\").Where(row => row.Trim().Length > 0).ToList();
            if (rows.Count == 0)
                throw Unsupported("an empty condition");
            var parts = new List<string>();
            for (var r = 0; r < rows.Count; r++)
            {
                var cells = SplitTopLevel(rows[r], "&");
                if (cells.Count > 2)
                    throw Unsupported("a condition row with more than a value and a condition");
                var value = new Reader(cells[0]).Sequence(depth + 1, untilCloseBrace: false).Trim();
                if (value.Length == 0)
                    throw Unsupported("a condition row without a value");
                var test = cells.Count == 2 ? CaseCondition().Replace(cells[1], string.Empty, 1) : string.Empty;
                if (Otherwise().IsMatch(test))
                {
                    if (r != rows.Count - 1)
                        throw Unsupported("an 'otherwise' row before the last row");
                    if (r == 0)
                        throw Unsupported("a condition with only an 'otherwise' row");
                    parts.Add($"({value})");
                    continue;
                }
                var condition = new Reader(test).Sequence(depth + 1, untilCloseBrace: false).Trim();
                parts.Add($"({condition}),({value})");
            }
            output.Append("if(").Append(string.Join(",", parts)).Append(')');
        }

        // Where \end{environment} closes the environment that starts before start, skipping
        // environments nested inside it; -1 when it is not closed.
        private int EnvironmentEnd(int start, string environment)
        {
            var nested = 0;
            for (var i = start; i < latex.Length; i++)
            {
                if (string.CompareOrdinal(latex, i, @"\begin{", 0, 7) == 0)
                    nested++;
                else if (string.CompareOrdinal(latex, i, @"\end{", 0, 5) == 0)
                {
                    if (nested == 0)
                        return string.CompareOrdinal(latex, i, $@"\end{{{environment}}}", 0, environment.Length + 6) == 0 ? i : -1;
                    nested--;
                }
            }
            return -1;
        }

        // Splits at a separator that is not inside braces or a nested environment.
        private static List<string> SplitTopLevel(string text, string separator)
        {
            var parts = new List<string>();
            var depth = 0;
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (string.CompareOrdinal(text, i, @"\begin{", 0, 7) == 0)
                    depth++;
                else if (string.CompareOrdinal(text, i, @"\end{", 0, 5) == 0)
                    depth--;
                if (text[i] == '\\' && string.CompareOrdinal(text, i, separator, 0, separator.Length) != 0)
                {
                    i++;   // skip the escaped character, e.g. \{ or the letter after \
                    continue;
                }
                if (text[i] == '{')
                    depth++;
                else if (text[i] == '}')
                    depth--;
                else if (depth == 0 && string.CompareOrdinal(text, i, separator, 0, separator.Length) == 0)
                {
                    parts.Add(text[start..i]);
                    i += separator.Length - 1;
                    start = i + 1;
                }
            }
            parts.Add(text[start..]);
            return parts;
        }

        private void Fraction(StringBuilder output, int depth)
        {
            var numerator = Argument(depth).Trim();
            var denominator = Argument(depth).Trim();
            if (numerator.Length == 0 || denominator.Length == 0)
                throw Unsupported("a fraction with an empty part");

            // d/dx, the derivative operator: what follows, to the end of the term, differentiated.
            if (numerator == "d" && denominator.Length > 1 && denominator[0] == 'd'
                && Subscript().IsMatch(denominator[1..].Replace("_", string.Empty)) && char.IsLetter(denominator[1]))
            {
                var body = Translate(TermLatex(stopAtSigns: true), depth, "the derivative");
                output.Append($"derivative({denominator[1..]},({body}))");
                return;
            }

            // 25\frac{kN}{m} and \frac{5kN}{m^2} are quantities, and r=\frac{kN}{m} asks for a
            // display unit: keep the unit tight so the Engine reads it as a unit, writing
            // kN/(m*s) as kN/m/s.
            var before = output.ToString().TrimEnd();
            var precededByNumber = before.Length > 0 && char.IsAsciiDigit(before[^1]);
            var inDisplayUnit = before.EndsWith('=') && !(before.Length > 1 && ":<>=!".Contains(before[^2]));
            var unitDenominator = IsUnitExpression(denominator);
            if (unitDenominator && (IsQuantityLiteral(numerator) || ((precededByNumber || inDisplayUnit) && IsUnitExpression(numerator))))
            {
                TrimEnd(output);
                output.Append(numerator).Append('/').Append(denominator.Replace('*', '/'));
                return;
            }

            output.Append('(').Append(numerator).Append(")/(").Append(denominator).Append(')');
        }

        private string Delimiter(bool opening)
        {
            SkipSpaces();
            if (AtEnd)
                throw Unsupported(opening ? "'\\left' without a delimiter" : "'\\right' without a delimiter");

            if (Current == '\\')
            {
                var name = CommandName();
                return name switch
                {
                    "vert" or "lvert" or "rvert" => opening ? "abs(" : ")",
                    // v[i] as the formula editor writes it when typed.
                    "lbrack" when opening => "[",
                    "rbrack" when !opening => "]",
                    _ => throw Unsupported($"the delimiter '\\{name}'"),
                };
            }

            var c = latex[_position++];
            return c switch
            {
                '(' when opening => "(",
                ')' when !opening => ")",
                '[' when opening => "[",
                ']' when !opening => "]",
                '|' => opening ? "abs(" : ")",
                '.' => string.Empty,
                _ => throw Unsupported($"the delimiter '{c}'; use parentheses"),
            };
        }

        private string CommandName()
        {
            _position++; // backslash
            if (AtEnd)
                throw Unsupported("a '\\' at the end");

            if (!char.IsAsciiLetter(Current))
                return latex[_position++].ToString();

            var start = _position;
            while (!AtEnd && char.IsAsciiLetter(Current))
                _position++;
            return latex[start.._position];
        }

        /// <summary>
        /// A logarithm with its base written below, \log_{2}\left(8\right) or \log_2 8, as
        /// log(8, 2); null, reading nothing, when no base follows \log.
        /// </summary>
        private string? LogBase(int depth)
        {
            var start = _position;
            SkipSpaces();
            if (AtEnd || Current != '_')
            {
                _position = start;
                return null;
            }
            _position++;
            var logBase = Argument(depth).Trim();
            if (logBase.Length == 0)
                throw Unsupported("a logarithm with an empty base; write the base below log, e.g. log₂(8), or leave it out for base 10");
            SkipSpaces();
            if (AtEnd)
                throw Unsupported("a logarithm without its argument");
            string argument;
            if (string.CompareOrdinal(latex, _position, @"\left(", 0, 6) == 0)
            {
                // Up to the \right) that closes this \left(, past any pairs inside.
                var open = _position + 6;
                var level = 0;
                var at = open;
                while (true)
                {
                    var next = latex.IndexOf('\\', at);
                    if (next < 0)
                        throw Unsupported(@"a '\left(' without its '\right)'");
                    if (string.CompareOrdinal(latex, next, @"\left", 0, 5) == 0 && (next + 5 >= latex.Length || !char.IsAsciiLetter(latex[next + 5])))
                        level++;
                    else if (string.CompareOrdinal(latex, next, @"\right", 0, 6) == 0 && (next + 6 >= latex.Length || !char.IsAsciiLetter(latex[next + 6])))
                    {
                        if (level == 0)
                        {
                            if (next + 6 >= latex.Length || latex[next + 6] != ')')
                                throw Unsupported(@"a logarithm's '\left(' closed by something other than ')'");
                            argument = new Reader(latex[open..next]).Sequence(depth + 1, untilCloseBrace: false).Trim();
                            _position = next + 7;
                            break;
                        }
                        level--;
                    }
                    at = next + 1;
                }
            }
            else if (Current is '{' or '\\')
                argument = Argument(depth).Trim();
            else
            {
                // A bare number or name: log_2 64, log_b x.
                var from = _position;
                while (!AtEnd && (char.IsLetterOrDigit(Current) || Current == '.'))
                    _position++;
                if (_position == from)
                    throw Unsupported("a logarithm without its argument");
                argument = latex[from.._position];
            }
            if (argument.Length == 0)
                throw Unsupported("a logarithm without its argument");
            return $" log({argument},{logBase}) ";
        }

        /// <summary>A braced group, a single command, or a single character.</summary>
        private string Argument(int depth)
        {
            SkipSpaces();
            if (AtEnd)
                throw Unsupported("a command without its argument");

            if (Current == '{')
            {
                _position++;
                return Sequence(depth + 1, untilCloseBrace: true);
            }

            if (Current == '\\')
            {
                var single = new StringBuilder();
                Command(single, depth + 1);
                return single.ToString();
            }

            return latex[_position++].ToString();
        }

        private string? OptionalArgument(int depth)
        {
            SkipSpaces();
            if (AtEnd || Current != '[')
                return null;

            var close = latex.IndexOf(']', _position);
            if (close < 0)
                throw Unsupported("a '[' without a matching ']'");
            var inner = latex[(_position + 1)..close];
            _position = close + 1;
            return new Reader(inner).Sequence(depth + 1, untilCloseBrace: false).Trim();
        }

        private void SkipSpaces()
        {
            while (!AtEnd && char.IsWhiteSpace(Current))
                _position++;
        }

        private static void TrimEnd(StringBuilder output)
        {
            while (output.Length > 0 && output[^1] == ' ')
                output.Length--;
        }

        private static TranslationError Unsupported(string what) =>
            new(DiagnosticCode.UnsupportedNotation, $"The formula contains {what}, which OCP does not support.");
    }
}
