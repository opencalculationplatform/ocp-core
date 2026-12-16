using System.Text;
using System.Text.RegularExpressions;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>A program's text cannot be read; the message says where.</summary>
public sealed class ProgramSyntaxException(string message) : Exception(message);

/// <summary>
/// A program as the user edits it: indented lines, read and written here. The first line is
/// <c>name :=</c> and the last may be <c>=</c> or <c>= mm</c>, to show the result.
/// <code>
/// B_1 :=
///   for i in 0 .. rows(a) - 1
///     if a[i] &lt; b[i]
///       Z[i] ← a[i]
///     else
///       Z[i] ← b[i]
///     Z
/// = mm
/// </code>
/// </summary>
public static partial class ProgramText
{
    private const string Indent = "  ";

    public static string Write(ProgramLine program)
    {
        var text = new StringBuilder($"{program.Name} :=");
        void Line(int depth, string line) => text.Append('\n').Append(string.Concat(Enumerable.Repeat(Indent, depth))).Append(line);
        void Block(IEnumerable<ProgramStep> steps, int depth)
        {
            foreach (var step in steps)
            {
                switch (step.Kind)
                {
                    case "set":
                        Line(depth, $"{step.Name}{(step.Indices is { Count: > 0 } indices ? $"[{string.Join(", ", indices)}]" : "")} ← {step.Expression}");
                        break;
                    case "value":
                        Line(depth, step.Expression!);
                        break;
                    case "return":
                        Line(depth, $"return {step.Expression}");
                        break;
                    case "break" or "continue":
                        Line(depth, step.Kind);
                        break;
                    case "while":
                        Line(depth, $"while {step.Expression}");
                        Block(step.Steps ?? [], depth + 1);
                        break;
                    case "for":
                        Line(depth, step.Expression is { } over ? $"for {step.Name} in {over}"
                            : step.Next is { } next ? $"for {step.Name} in {step.From}, {next} .. {step.To}"
                            : $"for {step.Name} in {step.From} .. {step.To}");
                        Block(step.Steps ?? [], depth + 1);
                        break;
                    case "if":
                        for (var i = 0; i < step.Branches!.Count; i++)
                        {
                            var branch = step.Branches[i];
                            Line(depth, branch.Test is null ? "else" : i == 0 ? $"if {branch.Test}" : $"else if {branch.Test}");
                            Block(branch.Steps, depth + 1);
                        }
                        break;
                    default:
                        throw new ArgumentException($"Unknown program step {step.Kind}.");
                }
            }
        }

        Block(program.Steps, 1);
        if (program.Shows)
            text.Append('\n').Append(program.Unit is { Length: > 0 } unit ? $"= {unit}" : "=");
        return text.ToString();
    }

    /// <exception cref="ProgramSyntaxException">The text is not a program.</exception>
    public static ProgramLine Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n')
            .Select((line, index) => (Number: index + 1, Depth: Depth(line), Text: line.Trim()))
            .Where(l => l.Text.Length > 0)
            .ToList();
        if (lines.Count == 0 || Header().Match(lines[0].Text) is not { Success: true } header)
            throw new ProgramSyntaxException("A program starts with its name: X :=");

        var last = lines[^1];
        string? unit = null;
        var shows = false;
        if (lines.Count > 1 && last.Text.StartsWith('='))
        {
            shows = true;
            var shown = last.Text[1..].Trim();
            unit = shown.Length > 0 ? shown : null;
            if (unit is not null && ExpressionEngine.ParseUnit(unit) is null)
                throw new ProgramSyntaxException($"Line {last.Number}: \"{unit}\" is not a unit.");
            lines.RemoveAt(lines.Count - 1);
        }
        if (lines.Count == 1)
            throw new ProgramSyntaxException("The program has no statements.");

        var at = 1;
        var steps = Block(lines, ref at, lines[1].Depth);
        if (at < lines.Count)
            throw new ProgramSyntaxException($"Line {lines[at].Number}: this line's indentation fits nothing above it.");
        return new ProgramLine(header.Groups["name"].Value, unit, steps) { Shows = shows };
    }

    private static int Depth(string line)
    {
        var depth = 0;
        foreach (var c in line)
        {
            if (c == ' ')
                depth++;
            else if (c == '\t')
                depth += 2;
            else
                break;
        }
        return depth;
    }

    private static List<ProgramStep> Block(List<(int Number, int Depth, string Text)> lines, ref int at, int depth)
    {
        var steps = new List<ProgramStep>();
        while (at < lines.Count && lines[at].Depth >= depth)
        {
            var (number, indent, text) = lines[at];
            if (indent > depth)
                throw new ProgramSyntaxException($"Line {number}: this line is indented further than the one above it needs.");
            at++;
            steps.Add(Statement(lines, ref at, depth, number, text));
        }
        return steps;
    }

    private static List<ProgramStep> Body(List<(int Number, int Depth, string Text)> lines, ref int at, int depth, int number)
    {
        if (at >= lines.Count || lines[at].Depth <= depth)
            throw new ProgramSyntaxException($"Line {number}: the lines this one governs must be indented below it.");
        return Block(lines, ref at, lines[at].Depth);
    }

    private static string Checked(string expression, int number)
    {
        var parsed = Parser.ParseExpression(expression);
        return parsed.Node is not null ? expression : throw new ProgramSyntaxException($"Line {number}: {parsed.Error?.Message ?? $"\"{expression}\" cannot be read."}");
    }

    private static ProgramStep Statement(List<(int Number, int Depth, string Text)> lines, ref int at, int depth, int number, string text)
    {
        if (text is "break" or "continue")
            return new ProgramStep(text);
        if (text.StartsWith("return ", StringComparison.Ordinal))
            return new ProgramStep("return") { Expression = Checked(text["return ".Length..].Trim(), number) };
        if (text.StartsWith("while ", StringComparison.Ordinal))
        {
            var test = Checked(text["while ".Length..].Trim(), number);
            return new ProgramStep("while") { Expression = test, Steps = Body(lines, ref at, depth, number) };
        }
        if (text.StartsWith("for ", StringComparison.Ordinal))
            return For(lines, ref at, depth, number, text);
        if (text.StartsWith("if ", StringComparison.Ordinal))
        {
            var branches = new List<ProgramBranch> { new(Checked(text["if ".Length..].Trim(), number), Body(lines, ref at, depth, number)) };
            while (at < lines.Count && lines[at].Depth == depth && (lines[at].Text == "else" || lines[at].Text.StartsWith("else if ", StringComparison.Ordinal)))
            {
                var (line, _, branch) = lines[at++];
                if (branch == "else")
                {
                    branches.Add(new ProgramBranch(null, Body(lines, ref at, depth, line)));
                    break;
                }
                branches.Add(new ProgramBranch(Checked(branch["else if ".Length..].Trim(), line), Body(lines, ref at, depth, line)));
            }
            return new ProgramStep("if") { Branches = branches };
        }
        if (text == "else" || text.StartsWith("else if ", StringComparison.Ordinal))
            throw new ProgramSyntaxException($"Line {number}: this \"else\" has no \"if\" at its level.");

        if (Assignment().Match(text) is { Success: true } set)
        {
            var value = Checked(set.Groups["value"].Value.Trim(), number);
            var indices = set.Groups["index"].Success ? TopLevel(set.Groups["index"].Value, ',').Select(i => Checked(i.Trim(), number)).ToList() : null;
            return new ProgramStep("set") { Name = set.Groups["name"].Value, Indices = indices, Expression = value };
        }
        return new ProgramStep("value") { Expression = Checked(text, number) };
    }

    private static ProgramStep For(List<(int Number, int Depth, string Text)> lines, ref int at, int depth, int number, string text)
    {
        if (Loop().Match(text) is not { Success: true } loop)
            throw new ProgramSyntaxException($"Line {number}: a loop is written: for i in 0 .. 9");
        var name = loop.Groups["name"].Value;
        var over = loop.Groups["over"].Value.Trim();
        var range = over.Split(" .. ");
        if (range.Length == 1)
            return new ProgramStep("for") { Name = name, Expression = Checked(over, number), Steps = Body(lines, ref at, depth, number) };
        if (range.Length != 2)
            throw new ProgramSyntaxException($"Line {number}: a range is written: 0 .. 9, or 0, 2 .. 10 for a step of 2.");
        var start = TopLevel(range[0], ',');
        if (start.Count > 2)
            throw new ProgramSyntaxException($"Line {number}: a range is written: 0 .. 9, or 0, 2 .. 10 for a step of 2.");
        return new ProgramStep("for")
        {
            Name = name,
            From = Checked(start[0].Trim(), number),
            Next = start.Count > 1 ? Checked(start[1].Trim(), number) : null,
            To = Checked(range[1].Trim(), number),
            Steps = Body(lines, ref at, depth, number),
        };
    }

    // Split where brackets and texts do not hide the separator.
    private static List<string> TopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var (depth, start, quoted) = (0, 0, false);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
                quoted = !quoted;
            else if (!quoted && c is '(' or '[')
                depth++;
            else if (!quoted && c is ')' or ']')
                depth--;
            else if (!quoted && depth == 0 && c == separator)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }
        parts.Add(text[start..]);
        return parts;
    }

    [GeneratedRegex(@"^(?<name>\p{L}[\p{L}\p{N}_]*)\s*:=$")]
    private static partial Regex Header();

    [GeneratedRegex(@"^(?<name>\p{L}[\p{L}\p{N}_]*)\s*(\[(?<index>.*)\])?\s*(←|<-)\s*(?<value>.+)$")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"^for\s+(?<name>\p{L}[\p{L}\p{N}_]*)\s+in\s+(?<over>.+)$")]
    private static partial Regex Loop();
}
