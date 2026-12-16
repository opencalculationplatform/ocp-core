using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Solving;

namespace OCP.Engine.Worksheet;

public enum LineKind
{
    Blank,
    Definition,
    FunctionDefinition,
    Evaluation,
}

/// <param name="Name">The defined variable or function, or null.</param>
/// <param name="Value">The computed quantity, or null when the line has none or has errors.</param>
/// <param name="DisplayUnit">The unit to show <paramref name="Value"/> in: the one requested after '=', or the worksheet's preferred unit for its dimension.</param>
/// <param name="Diagnostics">Errors and warnings; a line with only warnings still has its value.</param>
/// <param name="Parameters">The parameter names of a function definition, otherwise null.</param>
public sealed record LineResult(
    int LineNumber,
    LineKind Kind,
    string? Name,
    Quantity? Value,
    Unit? DisplayUnit,
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<string>? Parameters = null)
{
    public bool HasErrors => Diagnostics.Any(d => d.IsError);

    /// <summary>The value expressed in <see cref="DisplayUnit"/>, e.g. 12 for 12000 N shown in kN.</summary>
    public double? DisplayMagnitude => Value is { } value && DisplayUnit is { } unit ? value.In(unit) : null;

    /// <summary>The computed matrix, when the line's value is one (then <see cref="Value"/> is null).</summary>
    public MatrixValue? Matrix { get; init; }

    /// <summary>The computed text, when the line's value is one (then <see cref="Value"/> is null).</summary>
    public string? Text { get; init; }

    /// <summary>A symbolic evaluation's result (x + x → 2·x), as LaTeX; null for other lines.</summary>
    public string? SymbolicLatex { get; init; }

    /// <summary>
    /// The line's formula with the values of its names put in, each in the worksheet's unit
    /// (M/W → 45 kN·m / 300 cm³), for showing with the result; null when it uses no names.
    /// </summary>
    public OCP.Engine.Syntax.ExpressionNode? Substituted { get; init; }

    /// <summary>A script's outputs with their values and the units they show in, for its region; null for other lines.</summary>
    public IReadOnlyList<(string Name, Value? Value, Unit? Unit)>? ScriptValues { get; init; }

    /// <summary>The value when it is a complex number; its unit is <see cref="DisplayUnit"/>.</summary>
    public ComplexValue? Complex { get; init; }

    /// <summary>The unit each element of <see cref="Matrix"/> is shown in, row by row.</summary>
    public IReadOnlyList<Unit>? MatrixUnits { get; init; }

    /// <summary>What an equation solver line found, including its failures; null for other lines.</summary>
    public SolverReport? Solver { get; init; }

    /// <summary>What a component line calculated; null for other lines.</summary>
    public ComponentOutcome? Component { get; init; }

    /// <summary>The names a line defines at once (<c>[a, b] := …</c>), row by row; null for other lines.</summary>
    public IReadOnlyList<string>? Names { get; init; }

    /// <summary>A definition written with a trailing '=' (<c>a := 12 mm*3 =</c>): its value is shown like an evaluation's.</summary>
    public bool ShowsValue { get; init; }

    /// <summary>A pass/fail check's outcome (<c>σ ≤ f_y =</c>): shown as OK or NOT OK; null for other lines.</summary>
    public CheckResult? Check { get; init; }
}

/// <summary>Evaluates a whole worksheet once. For repeated edits, keep a <see cref="Sheet"/>.</summary>
public static class SheetEvaluator
{
    public static IReadOnlyList<LineResult> Evaluate(IEnumerable<string> lines, UnitPreferences? preferences = null, FunctionLibrary? library = null) =>
        new Sheet(preferences, library).Update(lines.ToList());
}
