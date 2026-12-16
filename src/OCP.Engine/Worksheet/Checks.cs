using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>A check's outcome: whether it holds, and how much of the limit is used.</summary>
/// <param name="Utilization">
/// The demand over the limit (σ / f_y for σ ≤ f_y; σ / f_y too for f_y ≥ σ): 0.59 uses 59 % of
/// it, above 1 fails. Null when it means nothing: a limit of 0 or below, a demand below 0, or
/// sides that are not single numbers.
/// </param>
public sealed record CheckResult(bool Passed, double? Utilization);

/// <summary>
/// Pass/fail checks, as engineers write them: a formula that compares, evaluated (σ ≤ f_y =).
/// It shows OK or NOT OK rather than Mathcad's 1 or 0, with its utilisation, and the report
/// sums the worksheet's checks up. The comparison's value is unchanged (1 or 0), so a formula
/// that uses it still works.
/// </summary>
public static class Checks
{
    public const string PassColor = "#1A7F37";
    public const string FailColor = "#C62828";

    /// <summary>Whether <paramref name="expression"/> is a check: a comparison at its top (≤ ≥ &lt; &gt;).</summary>
    public static bool IsCheck(ExpressionNode? expression) =>
        expression is BinaryExpression { Operator: BinaryOperator.Less or BinaryOperator.LessOrEqual or BinaryOperator.Greater or BinaryOperator.GreaterOrEqual };

    /// <summary>
    /// The check <paramref name="expression"/> makes, given what it evaluated to; null when it is
    /// not a check or has no single value (an error, a range, a matrix).
    /// </summary>
    internal static CheckResult? Of(ExpressionNode expression, Value? value, IScope scope)
    {
        if (!IsCheck(expression) || value is not ScalarValue { Quantity: var result } || !result.Dimension.IsDimensionless)
            return null;
        var comparison = (BinaryExpression)expression;
        double? utilization = null;
        if (Side(comparison.Left, scope) is { } left && Side(comparison.Right, scope) is { } right && left.Dimension.Equals(right.Dimension))
        {
            // The smaller side is the demand when it must stay below: a ≤ b → a / b; a ≥ b → b / a.
            var (demand, limit) = comparison.Operator is BinaryOperator.Less or BinaryOperator.LessOrEqual ? (left, right) : (right, left);
            if (limit.Magnitude > 0 && demand.Magnitude >= 0)
                utilization = demand.Magnitude / limit.Magnitude;
        }
        return new CheckResult(result.Magnitude != 0, utilization);
    }

    /// <summary>How a check's result is written: OK in green or NOT OK in red, then its utilisation.</summary>
    public static string Latex(CheckResult check, OCP.Core.Formatting.NumberFormat format)
    {
        var verdict = check.Passed
            ? $@"\textcolor{{{PassColor}}}{{\text{{OK}}}}"
            : $@"\textcolor{{{FailColor}}}{{\text{{NOT OK}}}}";
        return check.Utilization is { } u
            ? $@"{verdict}\quad U={OCP.Core.Formatting.LatexFormatter.Number(u, format)}"
            : verdict;
    }

    private static Quantity? Side(ExpressionNode side, IScope scope) =>
        Evaluator.Evaluate(side, scope) is { IsSuccess: true, Result: ScalarValue { Quantity: var q } } ? q : null;
}
