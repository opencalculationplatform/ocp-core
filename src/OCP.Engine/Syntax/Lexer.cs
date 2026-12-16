using System.Globalization;
using OCP.Core.Diagnostics;
using OCP.Core.Formatting;

namespace OCP.Engine.Syntax;

/// <summary>
/// Splits expression text into tokens. Numbers always use '.' as the decimal separator,
/// independent of the current culture, so worksheets mean the same thing on every machine.
/// </summary>
public static class Lexer
{
    /// <summary>
    /// Tokenizes <paramref name="text"/>. Returns false and sets <paramref name="error"/> on
    /// the first invalid character or number; the token list always ends with EndOfInput on success.
    /// </summary>
    public static bool TryTokenize(string text, out IReadOnlyList<Token> tokens, out Diagnostic? error)
    {
        var result = new List<Token>();
        tokens = result;
        error = null;

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])))
            {
                if (!TryReadNumber(text, ref i, out var token, out error))
                    return false;
                result.Add(token);
                continue;
            }

            // "text": everything up to the next quote, which it may not contain.
            if (c == '"')
            {
                var close = text.IndexOf('"', i + 1);
                if (close < 0)
                {
                    error = new Diagnostic(DiagnosticCode.UnexpectedCharacter, "This text has no closing '\"'.", TextSpan.FromBounds(i, text.Length));
                    return false;
                }
                result.Add(new Token(TokenKind.Text, text[(i + 1)..close], TextSpan.FromBounds(i, close + 1)));
                i = close + 1;
                continue;
            }

            if (IsIdentifierStart(c))
            {
                var start = i;
                while (i < text.Length && IsIdentifierPart(text[i]))
                    i++;
                result.Add(new Token(TokenKind.Identifier, text[start..i], TextSpan.FromBounds(start, i)));
                continue;
            }

            // ≡ defines as := does, for the whole worksheet (see Statement.Global).
            if (c == '≡')
            {
                result.Add(new Token(TokenKind.ColonEquals, "≡", new TextSpan(i, 1)));
                i++;
                continue;
            }

            if (c == ':' && i + 1 < text.Length && text[i + 1] == '=')
            {
                result.Add(new Token(TokenKind.ColonEquals, ":=", new TextSpan(i, 2)));
                i += 2;
                continue;
            }

            // Two-character comparisons: <= >= == !=
            TokenKind? pair = i + 1 < text.Length && text[i + 1] == '=' ? c switch
            {
                '<' => TokenKind.LessEqual,
                '>' => TokenKind.GreaterEqual,
                '=' => TokenKind.EqualEqual,
                '!' => TokenKind.NotEqual,
                _ => null,
            } : null;
            pair ??= i + 1 < text.Length && text[i + 1] == c ? c switch
            {
                '&' => TokenKind.And,
                '|' => TokenKind.Or,
                '.' => TokenKind.DotDot,
                _ => null,
            } : null;
            if (pair is { } twoCharacters)
            {
                result.Add(new Token(twoCharacters, text.Substring(i, 2), new TextSpan(i, 2)));
                i += 2;
                continue;
            }

            TokenKind? kind = c switch
            {
                '+' => TokenKind.Plus,
                '-' or '−' => TokenKind.Minus, // ASCII hyphen or Unicode minus sign
                '*' or '·' or '×' => TokenKind.Star, // '*', middle dot, multiplication sign
                '/' => TokenKind.Slash,
                '^' => TokenKind.Caret,
                '(' => TokenKind.OpenParen,
                ')' => TokenKind.CloseParen,
                ',' => TokenKind.Comma,
                '=' => TokenKind.Equals,
                '<' => TokenKind.Less,
                '>' => TokenKind.Greater,
                '≤' => TokenKind.LessEqual,
                '≥' => TokenKind.GreaterEqual,
                '≠' => TokenKind.NotEqual,
                '∧' => TokenKind.And,
                '∨' => TokenKind.Or,
                '¬' or '!' => TokenKind.Not,
                '[' => TokenKind.OpenBracket,
                ']' => TokenKind.CloseBracket,
                ';' => TokenKind.Semicolon,
                '%' => TokenKind.Percent,
                '→' => TokenKind.Arrow,
                _ => null,
            };

            if (kind is null)
            {
                error = new Diagnostic(
                    DiagnosticCode.UnexpectedCharacter,
                    $"Unexpected character '{c}'.",
                    new TextSpan(i, 1));
                return false;
            }

            result.Add(new Token(kind.Value, c.ToString(), new TextSpan(i, 1)));
            i++;
        }

        result.Add(new Token(TokenKind.EndOfInput, string.Empty, new TextSpan(text.Length, 0)));
        return true;
    }

    private static bool TryReadNumber(string text, ref int i, out Token token, out Diagnostic? error)
    {
        var start = i;
        token = default;
        error = null;

        while (i < text.Length && char.IsAsciiDigit(text[i]))
            i++;

        // A point is decimal unless a second follows: "0..10" is a range from 0.
        if (i < text.Length && text[i] == '.' && !(i + 1 < text.Length && text[i + 1] == '.'))
        {
            i++;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
                i++;
        }

        // An 'e' is an exponent only when digits follow ("1.5e3", "2E-6"); otherwise the number
        // ends and the letters start a unit, so "300mm" lexes as 300 followed by mm.
        if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
        {
            var j = i + 1;
            if (j < text.Length && (text[j] == '+' || text[j] == '-'))
                j++;

            if (j < text.Length && char.IsAsciiDigit(text[j]))
            {
                i = j;
                while (i < text.Length && char.IsAsciiDigit(text[i]))
                    i++;
            }
        }

        // A second decimal point ("1.2.3") is not a number; ".." after it starts a range.
        if (i < text.Length && text[i] == '.' && !(i + 1 < text.Length && text[i + 1] == '.'))
        {
            while (i < text.Length && (text[i] == '.' || IsIdentifierPart(text[i])))
                i++;
            error = new Diagnostic(
                DiagnosticCode.InvalidNumber,
                $"'{text[start..i]}' is not a valid number.",
                TextSpan.FromBounds(start, i));
            return false;
        }

        var span = TextSpan.FromBounds(start, i);
        var lexeme = text[start..i];
        var value = double.Parse(lexeme, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);

        if (double.IsInfinity(value))
        {
            error = new Diagnostic(DiagnosticCode.InvalidNumber, $"The number '{lexeme}' is too large.", span);
            return false;
        }

        token = new Token(TokenKind.Number, lexeme, span, value);
        return true;
    }

    // ° and ¤ too, for the units °C, °F, Δ°C and ¤.
    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c is '_' or '°' or '¤';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '°' or '¤' or Names.SubscriptComma
        || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark;
}
