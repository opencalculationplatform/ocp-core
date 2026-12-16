using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>A value an Excel component reads from the worksheet into a cell.</summary>
/// <param name="Address">The first cell, "Results!D5" or "B9"; a vector goes on downwards.</param>
/// <param name="Expression">EngCal text.</param>
public sealed record ExcelLineInput(string Address, string Expression);

/// <summary>
/// An output of an Excel component, calculated from the component's inputs. It holds them all,
/// so it is evaluated again when any of them changes.
/// </summary>
/// <param name="Book">Which of the worksheet's workbooks.</param>
/// <param name="Statement">The definition, in which <c>excel["B7"]</c> reads the workbook.</param>
/// <param name="Saved">The value Excel last saved, used when the workbook cannot be calculated.</param>
public sealed record ExcelLine(string Book, string Statement, string? Saved, IReadOnlyList<ExcelLineInput> Inputs)
{
    /// <summary>Which workbook: the line is evaluated again when it is replaced.</summary>
    public string? Stamp { get; init; }
}

/// <summary>One way through a Mathcad "if": a null test is the "else".</summary>
public sealed record ProgramBranch(string? Test, IReadOnlyList<ProgramStep> Steps);

/// <summary>A statement of a Mathcad program. Expressions are EngCal text.</summary>
/// <param name="Kind">"set", "value", "if", "for", "while", "return", "break" or "continue".</param>
public sealed record ProgramStep(string Kind)
{
    /// <summary>"set": the local name. "for": the loop variable.</summary>
    public string? Name { get; init; }

    /// <summary>"set": the element, as in Z[i] ← …; null sets the whole name.</summary>
    public IReadOnlyList<string>? Indices { get; init; }

    /// <summary>"set", "value", "return": the value. "for": a vector to go through, when not a range. "while": the test.</summary>
    public string? Expression { get; init; }

    /// <summary>"for": first value of a range.</summary>
    public string? From { get; init; }

    /// <summary>"for": second value of a range, which sets its step; null steps by 1.</summary>
    public string? Next { get; init; }

    /// <summary>"for": last value of a range.</summary>
    public string? To { get; init; }

    /// <summary>"if": the ways through it, in order.</summary>
    public IReadOnlyList<ProgramBranch>? Branches { get; init; }

    /// <summary>"for" and "while": the body.</summary>
    public IReadOnlyList<ProgramStep>? Steps { get; init; }
}

/// <summary>A line that defines a name with what a Mathcad program calculates.</summary>
/// <param name="Unit">The unit to show the result in, or null.</param>
public sealed record ProgramLine(string Name, string? Unit, IReadOnlyList<ProgramStep> Steps)
{
    /// <summary>The program ends in "=": its result is on show.</summary>
    public bool Shows { get; init; }
}

/// <summary>A program that cannot go on, with what stopped it.</summary>
internal sealed class ProgramFailure(Diagnostic diagnostic) : Exception(diagnostic.Message)
{
    public Diagnostic Diagnostic { get; } = diagnostic;
}

/// <summary>
/// Runs a Mathcad program: local names over the worksheet's, and the value of its last
/// statement as the result. Loops are limited, so a program cannot hang the worksheet.
/// </summary>
internal sealed class ProgramRunner(IScope outer)
{
    public const int MaxSteps = 1_000_000;
    public const int MaxElements = 100_000;

    private enum Flow
    {
        Next,
        Break,
        Continue,
        Return,
    }

    private readonly Dictionary<string, Binding> _locals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ExpressionNode> _parsed = new(StringComparer.Ordinal);
    private Value? _last;
    private int _steps;

    public Value? Run(ProgramLine program)
    {
        Run(program.Steps);
        return _last;
    }

    /// <summary>Every name a program refers to, its own among them.</summary>
    public static HashSet<string> Referenced(ProgramLine program)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? text)
        {
            if (text is not null && Parser.ParseExpression(text).Node is { } node)
                names.UnionWith(References.Of(new EvaluationStatement(node, null, default)));
        }
        void Walk(IEnumerable<ProgramStep> steps)
        {
            foreach (var step in steps)
            {
                Add(step.Expression);
                Add(step.From);
                Add(step.Next);
                Add(step.To);
                foreach (var index in step.Indices ?? [])
                    Add(index);
                foreach (var branch in step.Branches ?? [])
                {
                    Add(branch.Test);
                    Walk(branch.Steps);
                }
                Walk(step.Steps ?? []);
            }
        }
        Walk(program.Steps);
        return names;
    }

    private static ProgramFailure Failure(string message) => new(new Diagnostic(DiagnosticCode.InvalidArgument, message, default));

    private Value Evaluate(string text)
    {
        if (!_parsed.TryGetValue(text, out var node))
        {
            var parsed = Parser.ParseExpression(text);
            if (parsed.Node is null)
                throw parsed.Error is { } error ? new ProgramFailure(error) : Failure($"This program cannot read \"{text}\".");
            _parsed[text] = node = parsed.Node;
        }
        var result = Evaluator.Evaluate(node, new LayeredScope(outer, _locals));
        return result.Result ?? throw new ProgramFailure(result.Diagnostics.FirstOrDefault(d => d.IsError) ?? new Diagnostic(DiagnosticCode.InvalidArgument, $"This program cannot calculate \"{text}\".", default));
    }

    private bool Holds(string text) => Evaluate(text) is ScalarValue { Quantity.Magnitude: not 0 };

    private void Count()
    {
        if (++_steps > MaxSteps)
            throw Failure($"This program ran for more than {MaxSteps:N0} steps.");
    }

    private Flow Run(IEnumerable<ProgramStep> steps)
    {
        foreach (var step in steps)
        {
            Count();
            var flow = Step(step);
            if (flow != Flow.Next)
                return flow;
        }
        return Flow.Next;
    }

    private Flow Step(ProgramStep step)
    {
        switch (step.Kind)
        {
            case "set":
                Set(step);
                return Flow.Next;
            case "value":
                _last = Evaluate(step.Expression!);
                return Flow.Next;
            case "return":
                _last = Evaluate(step.Expression!);
                return Flow.Return;
            case "break":
                return Flow.Break;
            case "continue":
                return Flow.Continue;
            case "if":
                foreach (var branch in step.Branches ?? [])
                {
                    if (branch.Test is null || Holds(branch.Test))
                        return Run(branch.Steps);
                }
                return Flow.Next;
            case "while":
                while (Holds(step.Expression!))
                {
                    Count();
                    var flow = Run(step.Steps ?? []);
                    if (flow == Flow.Break)
                        break;
                    if (flow == Flow.Return)
                        return flow;
                }
                return Flow.Next;
            case "for":
                foreach (var value in Values(step))
                {
                    Count();
                    _locals[step.Name!] = new VariableBinding(new ScalarValue(value));
                    var flow = Run(step.Steps ?? []);
                    if (flow == Flow.Break)
                        break;
                    if (flow == Flow.Return)
                        return flow;
                }
                return Flow.Next;
            default:
                throw Failure($"This program has a step OCP does not know ({step.Kind}).");
        }
    }

    private IEnumerable<Quantity> Values(ProgramStep loop)
    {
        if (loop.Expression is { } over)
        {
            var value = Evaluate(over);
            return value switch
            {
                MatrixValue { HasTexts: false } matrix => matrix.Elements,
                ScalarValue scalar => [scalar.Quantity],
                _ => throw Failure("A loop goes through numbers; go through the indices of a table of texts instead, e.g. for i ∈ 0 .. last(v)."),
            };
        }

        Quantity Number(string text) => Evaluate(text) is ScalarValue scalar ? scalar.Quantity : throw Failure("A range is made of single values.");
        var (first, last) = (Number(loop.From!), Number(loop.To!));
        if (first.Dimension != last.Dimension)
            throw Failure("The two ends of a range have different units.");
        var step = loop.Next is { } next ? Number(next).Magnitude - first.Magnitude : first.Magnitude <= last.Magnitude ? 1 : -1;
        if (step == 0 || (last.Magnitude - first.Magnitude) / step < 0)
            return [];
        var count = (long)Math.Floor((last.Magnitude - first.Magnitude) / step + 1e-9) + 1;
        if (count > MaxSteps)
            throw Failure($"This range has more than {MaxSteps:N0} values.");
        return Enumerable.Range(0, (int)count).Select(i => first with { Magnitude = first.Magnitude + i * step });
    }

    private void Set(ProgramStep step)
    {
        var value = Evaluate(step.Expression!);
        var name = step.Name!;
        if (step.Indices is not { Count: > 0 } indices)
        {
            _locals[name] = new VariableBinding(value);
            _last = value;
            return;
        }
        if (value is not (ScalarValue or TextValue))
            throw Failure($"An element of {name} takes a single value or a text.");

        var origin = Evaluator.Origin(new LayeredScope(outer, _locals));
        int Position(string text) => Evaluate(text) is ScalarValue { Quantity: { Dimension.IsDimensionless: true } q } && q.Magnitude == Math.Floor(q.Magnitude) && q.Magnitude >= origin && q.Magnitude < MaxElements
            ? (int)q.Magnitude - origin
            : throw Failure($"An index of {name} must be a whole number from {origin}.");
        var (row, column) = indices.Count == 1 ? (Position(indices[0]), 0) : (Position(indices[0]), Position(indices[1]));

        var old = _locals.GetValueOrDefault(name) is VariableBinding { Value: MatrixValue matrix } ? matrix : null;
        var (rows, columns) = (Math.Max(row + 1, old?.Rows ?? 0), Math.Max(column + 1, old?.Columns ?? 0));
        if (rows * (long)columns > MaxElements)
            throw Failure($"{name} would have more than {MaxElements:N0} elements.");
        // New elements are 0, in the unit of the one set (or plain, beside a text).
        Value zero = value is ScalarValue { Quantity: var q } ? q with { Magnitude = 0 } : Quantity.Dimensionless(0);
        var cells = new Value[rows * columns];
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < columns; c++)
                cells[r * columns + c] = r == row && c == column ? value : old is not null && r < old.Rows && c < old.Columns ? old.Cell(r, c) : zero;
        }
        _last = MatrixValue.FromCells(rows, columns, cells);
        _locals[name] = new VariableBinding(_last);
    }
}
