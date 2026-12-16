using System.Text.RegularExpressions;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>
/// A program written as a formula, as Mathcad shows one: its lines behind a bar, and the lines
/// of each loop or condition indented behind a bar of their own.
/// <code>
/// v \coloneq \begin{array}{|l}
///   \mathbf{for}\;i\in 0..4 \\
///   \quad\vert\;v\left[i\right]\leftarrow i^2 \\
///   v
/// \end{array} =
/// </code>
/// Each line is an ordinary formula, read by <see cref="LatexTranslator"/>; the program is then
/// the one <see cref="ProgramText"/> reads, so both are checked and run alike.
/// </summary>
public static partial class ProgramLatex
{
    /// <summary>What a program's block starts with.</summary>
    public const string Begin = @"\begin{array}{|l}";

    private const string End = @"\end{array}";

    /// <summary>What goes before a line for each level it is in: a loop's or a condition's lines.</summary>
    public const string Indent = @"\quad\vert\;";

    /// <summary>"name := " then a program's block.</summary>
    public static bool IsProgram(string latex) => Head().Match(latex) is { Success: true } head
        && latex.AsSpan(head.Index + head.Length).TrimStart().StartsWith(Begin, StringComparison.Ordinal);

    /// <exception cref="ProgramSyntaxException">A line cannot be read; the message says which.</exception>
    public static ProgramLine Parse(string latex)
    {
        var (text, rows) = Read(latex);
        try
        {
            return ProgramText.Parse(text);
        }
        catch (ProgramSyntaxException e)
        {
            // Lines as the formula shows them: the first is the one beside the name.
            throw new ProgramSyntaxException(LineNumber().Replace(e.Message, m =>
                int.Parse(m.Groups[1].Value) - 2 is var at && at >= 0 && at < rows.Count ? $"Line {rows[at]}" : m.Value));
        }
    }

    /// <summary>The program as <see cref="ProgramText"/> writes it: indented lines.</summary>
    /// <exception cref="ProgramSyntaxException">A line cannot be read; the message says which.</exception>
    public static string Text(string latex) => Read(latex).Text;

    // The text, and the line of the formula that each line of the program after its name is.
    private static (string Text, List<int> Rows) Read(string latex)
    {
        var head = Head().Match(latex);
        if (!head.Success)
            throw new ProgramSyntaxException("A program starts with its name: X :=");
        var start = latex.IndexOf(Begin, head.Index + head.Length, StringComparison.Ordinal);
        if (start < 0)
            throw new ProgramSyntaxException("A program's lines go in its block.");
        var bodyStart = start + Begin.Length;
        var bodyEnd = Matching(latex, bodyStart);

        var lines = new List<string> { $"{Translate(head.Groups["name"].Value, 1)} :=" };
        var numbers = new List<int>();
        var rows = Split(latex[bodyStart..bodyEnd], @"\\");
        for (var number = 1; number <= rows.Count; number++)
        {
            var (depth, content) = Level(rows[number - 1]);
            // A slot left empty, as the for and while buttons leave one for the result.
            if (content.Length == 0 || content == @"\placeholder{}")
                continue;
            lines.Add(new string(' ', 2 * (depth + 1)) + (Header(content, number) ?? Statement(content, number)));
            numbers.Add(number);
        }

        var rest = latex[(bodyEnd + End.Length)..].Trim();
        if (rest.StartsWith('='))
        {
            var unit = rest[1..].Trim();
            lines.Add(unit.Length == 0 ? "=" : $"= {Translate(unit, rows.Count)}");
        }
        else if (rest.Length > 0)
        {
            throw new ProgramSyntaxException($"After the program comes only = and a unit, not {rest}.");
        }
        return (string.Join('\n', lines), numbers);
    }

    /// <summary>How many bars stand before a line, and what follows them.</summary>
    public static (int Depth, string Content) Level(string row)
    {
        var depth = 0;
        var at = 0;
        while (at < row.Length)
        {
            if (char.IsWhiteSpace(row[at]))
                at++;
            else if (Space().Match(row, at) is { Success: true } space)
                at += space.Length;
            else if (Bar().Match(row, at) is { Success: true } bar)
            {
                depth++;
                at += bar.Length;
            }
            else
                break;
        }
        return (depth, row[at..].Trim());
    }

    // for, while, if, else if, else, return, break and continue, as ProgramText writes them; null for any other line.
    private static string? Header(string row, int number)
    {
        if (Keyword().Match(row) is not { Success: true } word)
            return null;
        var rest = row[word.Length..].Trim();
        switch (word.Groups["word"].Value)
        {
            case "for":
            {
                var parts = Split(rest, @"\in");
                if (parts.Count != 2)
                    throw new ProgramSyntaxException($"Line {number}: a loop is written: for i ∈ 0..9");
                var variable = Translate(parts[0], number);
                var range = Split(parts[1], "..");
                if (range.Count == 1)
                    return $"for {variable} in {Translate(parts[1], number)}";
                if (range.Count != 2)
                    throw new ProgramSyntaxException($"Line {number}: a range is written: 0..9, or 0, 2..10 for a step of 2.");
                var first = Split(range[0], ",");
                return first.Count switch
                {
                    1 => $"for {variable} in {Translate(range[0], number)} .. {Translate(range[1], number)}",
                    2 => $"for {variable} in {Translate(first[0], number)}, {Translate(first[1], number)} .. {Translate(range[1], number)}",
                    _ => throw new ProgramSyntaxException($"Line {number}: a range is written: 0..9, or 0, 2..10 for a step of 2."),
                };
            }
            case "while":
                return $"while {Translate(rest, number)}";
            case "if":
                return $"if {Translate(rest, number)}";
            case "else" when Keyword().Match(rest) is { Success: true } then && then.Groups["word"].Value == "if":
                return $"else if {Translate(rest[then.Length..], number)}";
            case "else" when rest.Length == 0:
                return "else";
            case "return":
                return $"return {Translate(rest, number)}";
            case "break" or "continue" when rest.Length == 0:
                return word.Groups["word"].Value;
            default:
                throw new ProgramSyntaxException($"Line {number}: nothing follows {word.Groups["word"].Value}.");
        }
    }

    /// <summary>Whether a line opens a block: the lines after it, one level in, are its own.</summary>
    public static bool OpensBlock(string row) =>
        Keyword().Match(Level(row).Content) is { Success: true } word && word.Groups["word"].Value is "for" or "while" or "if" or "else";

    // name ← value, name[i] ← value, or a value.
    private static string Statement(string row, int number)
    {
        foreach (var arrow in new[] { @"\leftarrow", @"\gets" })
        {
            var parts = Split(row, arrow);
            if (parts.Count == 2)
                return $"{Translate(parts[0], number)} ← {Translate(parts[1], number)}";
            if (parts.Count > 2)
                throw new ProgramSyntaxException($"Line {number}: a line sets one name.");
        }
        return Translate(row, number);
    }

    private static string Translate(string latex, int number)
    {
        var translation = LatexTranslator.Translate(latex);
        if (translation.Text is not { Length: > 0 } text)
            throw new ProgramSyntaxException(translation.Error is { } error ? $"Line {number}: {error.Message}" : $"Line {number} is empty.");
        return text;
    }

    // Where the \begin{array} whose body starts at `from` ends.
    private static int Matching(string latex, int from)
    {
        var depth = 0;
        for (var i = from; i < latex.Length; i++)
        {
            if (latex.AsSpan(i).StartsWith(@"\begin{", StringComparison.Ordinal))
                depth++;
            else if (latex.AsSpan(i).StartsWith(@"\end{", StringComparison.Ordinal))
            {
                if (depth == 0)
                    return latex.AsSpan(i).StartsWith(End, StringComparison.Ordinal) ? i : throw new ProgramSyntaxException("A program's block is not closed.");
                depth--;
            }
        }
        throw new ProgramSyntaxException("A program's block is not closed.");
    }

    // The parts of `latex` between each `separator` outside braces, environments and \left … \right.
    private static List<string> Split(string latex, string separator)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < latex.Length; i++)
        {
            var rest = latex.AsSpan(i);
            if (rest.StartsWith(@"\{", StringComparison.Ordinal) || rest.StartsWith(@"\}", StringComparison.Ordinal) || rest.StartsWith(@"\\", StringComparison.Ordinal) && (depth > 0 || separator != @"\\"))
            {
                i++;
                continue;
            }
            if (depth == 0 && rest.StartsWith(separator, StringComparison.Ordinal)
                && !(char.IsLetter(separator[^1]) && i + separator.Length < latex.Length && char.IsLetter(latex[i + separator.Length])))
            {
                parts.Add(latex[start..i]);
                i += separator.Length - 1;
                start = i + 1;
                continue;
            }
            // \left( opens, as \begin{ and { do; \leftarrow is an arrow.
            if (rest[0] == '{' || rest.StartsWith(@"\begin{", StringComparison.Ordinal) || Delimiter(rest, @"\left"))
            {
                depth++;
                i += rest[0] == '{' ? 0 : Delimiter(rest, @"\left") ? @"\left".Length : @"\begin".Length - 1;
            }
            else if (rest[0] == '}' || rest.StartsWith(@"\end{", StringComparison.Ordinal) || Delimiter(rest, @"\right"))
            {
                depth--;
                i += rest[0] == '}' ? 0 : Delimiter(rest, @"\right") ? @"\right".Length : @"\end".Length - 1;
            }
        }
        parts.Add(latex[start..]);
        return parts;
    }

    private static bool Delimiter(ReadOnlySpan<char> rest, string command) =>
        rest.StartsWith(command, StringComparison.Ordinal) && (rest.Length == command.Length || !char.IsLetter(rest[command.Length]));

    [GeneratedRegex(@"^\s*(?<name>.+?)\s*\\coloneq\s*")]
    private static partial Regex Head();

    [GeneratedRegex(@"\G(\\qquad|\\quad|\\[,;:! ]|~)")]
    private static partial Regex Space();

    [GeneratedRegex(@"Line (\d+)")]
    private static partial Regex LineNumber();

    [GeneratedRegex(@"\G(\\vert|\\mid|\|)")]
    private static partial Regex Bar();

    [GeneratedRegex(@"^\\mathbf\{(?<word>for|while|if|else|return|break|continue)\}\s*(\\[,;:! ]|\\quad|~)*")]
    private static partial Regex Keyword();
}
