using OCP.Core.Diagnostics;
using OCP.Core.Units;

namespace OCP.Engine.Syntax;

/// <summary>Base of the typed expression tree. Every node records the source text it came from.</summary>
public abstract record ExpressionNode(TextSpan Span);

public sealed record NumberLiteral(double Value, TextSpan Span) : ExpressionNode(Span);

/// <summary>
/// A range, as Mathcad's: <c>first..last</c> in steps of 1 (or −1), or <c>first, second..last</c>
/// in steps of second − first. It stands only as a definition's value: <c>i := 0..10</c>.
/// </summary>
public sealed record RangeLiteral(ExpressionNode First, ExpressionNode? Second, ExpressionNode Last, TextSpan Span) : ExpressionNode(Span);

/// <summary>An imaginary number, 4i or 4j, as Mathcad writes it: the number times √−1.</summary>
public sealed record ImaginaryLiteral(double Value, TextSpan Span) : ExpressionNode(Span);

/// <summary><c>"Weld OK"</c>: a text value, as Mathcad's strings.</summary>
public sealed record TextLiteral(string Text, TextSpan Span) : ExpressionNode(Span);

/// <summary>A number with a unit, e.g. <c>300 mm</c> or <c>5 kN/m^2</c>.</summary>
public sealed record QuantityLiteral(double Number, Unit Unit, TextSpan Span) : ExpressionNode(Span);

/// <summary>A unit written in unit position: after a number, or after '=' as the display unit.</summary>
public sealed record UnitAnnotation(Unit Unit, TextSpan Span)
{
    /// <summary>A unit the worksheet defines (kip := 1000 lbf), resolved when the line is calculated.</summary>
    public static UnitAnnotation Own(string name, TextSpan span) => new(new Unit(name, double.NaN, default), span);

    public bool IsOwn => double.IsNaN(Unit.Scale);
}

public sealed record VariableReference(string Name, TextSpan Span) : ExpressionNode(Span);

/// <summary><c>name(argument, ...)</c>, calling a built-in or user-defined function.</summary>
public sealed record FunctionCall(string Name, TextSpan NameSpan, IReadOnlyList<ExpressionNode> Arguments, TextSpan Span) : ExpressionNode(Span);

public enum UnaryOperator
{
    Plus,
    Negate,

    /// <summary>¬x: 1 when x is 0, otherwise 0.</summary>
    Not,
}

public sealed record UnaryExpression(UnaryOperator Operator, ExpressionNode Operand, TextSpan Span) : ExpressionNode(Span);

public enum BinaryOperator
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Power,

    // Comparisons give 1 (true) or 0 (false).
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    Equal,
    NotEqual,

    // Logic: any value other than 0 is true; the result is 1 or 0. The right side is only
    // evaluated when the left does not decide the answer.
    And,
    Or,
}

/// <param name="OperatorSpan">Position of the operator symbol, used to locate errors such as division by zero.</param>
public sealed record BinaryExpression(
    BinaryOperator Operator,
    ExpressionNode Left,
    ExpressionNode Right,
    TextSpan OperatorSpan,
    TextSpan Span) : ExpressionNode(Span)
{
    /// <summary>
    /// An <see cref="BinaryOperator.And"/> written as a chain of comparisons: a &lt; b &lt; c is
    /// (a &lt; b) ∧ (b &lt; c), with b shared by both sides.
    /// </summary>
    public bool IsChain { get; init; }
}

/// <summary>One condition of a <see cref="ConditionalExpression"/> and the value it gives.</summary>
public sealed record ConditionalBranch(ExpressionNode Condition, ExpressionNode Value);

/// <summary>
/// <c>if(c₁, v₁, c₂, v₂, …, otherwise)</c>: the value of the first branch whose condition is
/// not 0, else the otherwise value. Only that branch is evaluated. Without an otherwise
/// value and with no condition holding there is no result, which is an error.
/// </summary>
public sealed record ConditionalExpression(IReadOnlyList<ConditionalBranch> Branches, ExpressionNode? Otherwise, TextSpan Span) : ExpressionNode(Span);

/// <summary><c>[a, b; c, d]</c>: rows separated by ';', elements by ','. Every row has the same length.</summary>
public sealed record MatrixLiteral(IReadOnlyList<IReadOnlyList<ExpressionNode>> Rows, TextSpan Span) : ExpressionNode(Span);

/// <summary><c>M[i]</c> or <c>M[i, j]</c>: an element of a matrix or vector, counting from 0.</summary>
public sealed record IndexExpression(ExpressionNode Target, IReadOnlyList<ExpressionNode> Indices, TextSpan Span) : ExpressionNode(Span);

/// <summary>
/// <c>sum(i, a, b, body)</c>: the body added up for every whole i from a to b. The index is
/// bound only inside the body.
/// </summary>
public sealed record SumExpression(string Index, TextSpan IndexSpan, ExpressionNode Lower, ExpressionNode Upper, ExpressionNode Body, TextSpan Span) : ExpressionNode(Span);

/// <summary>
/// <c>integral(x, a, b, f)</c>: the definite integral of f over x from a to b, evaluated
/// numerically. The variable is bound only inside the integrand.
/// </summary>
public sealed record IntegralExpression(string Variable, TextSpan VariableSpan, ExpressionNode Lower, ExpressionNode Upper, ExpressionNode Integrand, TextSpan Span) : ExpressionNode(Span);

/// <summary>A worksheet line: either a definition or an expression to evaluate.</summary>
public abstract record Statement(TextSpan Span)
{
    /// <summary>
    /// A global definition, written with ≡ instead of :=, as Mathcad's: the worksheet
    /// evaluates it before every other line, so it holds above where it stands too.
    /// </summary>
    public bool Global { get; init; }

    /// <summary>
    /// The line ends in '→', as Mathcad's symbolic evaluation: its expression is shown
    /// simplified. A definition still defines its name as usual (μ := a/b →; f(x) := d/dx y(x) →).
    /// </summary>
    public bool Symbolic { get; init; }
}

/// <summary><c>name := expression</c>, or <c>name := expression =</c> (optionally with a unit) to also show the value.</summary>
public sealed record Definition(string Name, TextSpan NameSpan, ExpressionNode Expression, TextSpan Span) : Statement(Span)
{
    /// <summary>The definition ends in '=': its value is shown, as for an evaluation.</summary>
    public bool ShowsValue { get; init; }

    /// <summary>The unit requested after the trailing '=', or null for the default unit.</summary>
    public UnitAnnotation? DisplayUnit { get; init; }
}

/// <summary>
/// <c>[a, b; c, d] := expression</c>: several names defined at once, one per element of the
/// matrix the expression gives, as Mathcad's <c>[T_0, T_s] := …</c>. A row or column of
/// names takes a vector of the same length.
/// </summary>
/// <param name="Names">The names row by row; every row has the same length.</param>
public sealed record SeveralDefinition(IReadOnlyList<IReadOnlyList<Parameter>> Names, ExpressionNode Expression, TextSpan Span) : Statement(Span)
{
    /// <summary>The definition ends in '=': its value is shown.</summary>
    public bool ShowsValue { get; init; }

    /// <summary>The unit requested after the trailing '=', or null for the default unit.</summary>
    public UnitAnnotation? DisplayUnit { get; init; }

    public IEnumerable<Parameter> All => Names.SelectMany(row => row);
}

public sealed record Parameter(string Name, TextSpan Span);

/// <summary><c>name(parameter, ...) := body</c></summary>
public sealed record FunctionDefinition(
    string Name,
    TextSpan NameSpan,
    IReadOnlyList<Parameter> Parameters,
    ExpressionNode Body,
    TextSpan Span) : Statement(Span);

/// <summary><c>expression</c>, <c>expression =</c> or <c>expression = unit</c></summary>
/// <param name="DisplayUnit">The unit requested after '=', or null for the default unit.</param>
public sealed record EvaluationStatement(ExpressionNode Expression, UnitAnnotation? DisplayUnit, TextSpan Span) : Statement(Span)
{
    /// <summary>The line ends in '=' (asks for the value), rather than being a bare expression.</summary>
    public bool HasEquals { get; init; }

}

/// <summary>
/// <c>x[i] := expression</c> or <c>M[i, j] := expression</c>: sets elements of a matrix (made or
/// grown to fit, new elements 0). With range variables in the indices, every element they go
/// through, as in Mathcad.
/// </summary>
public sealed record ElementDefinition(string Name, TextSpan NameSpan, IReadOnlyList<ExpressionNode> Indices, ExpressionNode Expression, TextSpan Span) : Statement(Span);
