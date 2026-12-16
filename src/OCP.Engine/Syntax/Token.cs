using OCP.Core.Diagnostics;

namespace OCP.Engine.Syntax;

public enum TokenKind
{
    Number,
    /// <summary><c>"Weld OK"</c>: a text value; the token's text is what is between the quotes.</summary>
    Text,
    Identifier,
    Plus,
    Minus,
    Star,
    Slash,
    Caret,
    OpenParen,
    CloseParen,
    /// <summary>Separates function arguments and parameters.</summary>
    Comma,
    /// <summary><c>:=</c>, a definition.</summary>
    ColonEquals,
    /// <summary><c>=</c>, an evaluation request.</summary>
    Equals,
    /// <summary>Comparisons: <c>&lt; &lt;= &gt; &gt;= == !=</c> (also ≤ ≥ ≠).</summary>
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    EqualEqual,
    NotEqual,
    /// <summary>Logic: <c>∧ ∨ ¬</c> (also <c>&amp;&amp; || !</c>).</summary>
    And,
    Or,
    Not,
    /// <summary>Matrices and indices: <c>[1, 2; 3, 4]</c>, <c>M[i, j]</c>.</summary>
    OpenBracket,
    CloseBracket,
    /// <summary>Separates the rows of a matrix.</summary>
    Semicolon,
    /// <summary><c>→</c>, symbolic evaluation: <c>x + x →</c> shows <c>2·x</c>.</summary>
    Arrow,
    /// <summary><c>..</c>, a range: <c>i := 0..10</c>, <c>x := 1, 1.5..3</c>.</summary>
    DotDot,
    /// <summary><c>10%</c>: what it follows, hundredths.</summary>
    Percent,
    EndOfInput,
}

/// <param name="NumberValue">The parsed value when <paramref name="Kind"/> is <see cref="TokenKind.Number"/>.</param>
public readonly record struct Token(TokenKind Kind, string Text, TextSpan Span, double NumberValue = 0);
