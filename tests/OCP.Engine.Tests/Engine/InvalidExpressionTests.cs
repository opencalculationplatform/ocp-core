using OCP.Core.Diagnostics;
using OCP.Engine;
using OCP.Engine.Syntax;

namespace OCP.Tests.Engine;

public class InvalidExpressionTests
{
    [Theory]
    [InlineData("", DiagnosticCode.EmptyExpression)]
    [InlineData("   ", DiagnosticCode.EmptyExpression)]
    [InlineData("1 +", DiagnosticCode.UnexpectedToken)]
    [InlineData("* 2", DiagnosticCode.UnexpectedToken)]
    [InlineData("2 3", DiagnosticCode.UnexpectedToken)]          // no implicit multiplication
    [InlineData("a b", DiagnosticCode.UnexpectedToken)]
    [InlineData("()", DiagnosticCode.UnexpectedToken)]
    [InlineData("1 + 2)", DiagnosticCode.UnexpectedToken)]
    [InlineData("(1 + 2", DiagnosticCode.MissingClosingParenthesis)]
    [InlineData("1 $ 2", DiagnosticCode.UnexpectedCharacter)]
    [InlineData("1 , 2", DiagnosticCode.UnexpectedToken)]        // ',' only separates arguments
    [InlineData("1 # 2", DiagnosticCode.UnexpectedCharacter)]
    [InlineData("1e", DiagnosticCode.UnknownUnit)]                // 'e' without digits is not an exponent
    [InlineData("1e+", DiagnosticCode.UnknownUnit)]
    [InlineData("1.2.3", DiagnosticCode.InvalidNumber)]
    [InlineData("2x", DiagnosticCode.UndefinedVariable)]          // 2·x, as a unit of the worksheet's own: x is not defined
    [InlineData("1e999", DiagnosticCode.InvalidNumber)]
    [InlineData("a := 1", DiagnosticCode.UnexpectedToken)]       // definitions are statements, not expressions
    public void Rejects_invalid_syntax_with_a_diagnostic(string expression, DiagnosticCode expected)
    {
        var result = ExpressionEngine.Evaluate(expression);

        Assert.False(result.IsSuccess);
        Assert.Equal(expected, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("1 $ 2", 2, 1)]
    [InlineData("1 + 2)", 5, 1)]
    [InlineData("(1 + 2", 0, 1)]   // points at the unmatched '('
    [InlineData("2 3", 2, 1)]
    public void Points_the_diagnostic_at_the_problem(string expression, int start, int length)
    {
        var diagnostic = Assert.Single(ExpressionEngine.Evaluate(expression).Diagnostics);

        Assert.Equal(new TextSpan(start, length), diagnostic.Span);
    }

    [Theory]
    [InlineData("1 / 0")]
    [InlineData("1 / (2 - 2)")]
    public void Reports_division_by_zero(string expression)
    {
        var result = ExpressionEngine.Evaluate(expression);

        Assert.Equal(DiagnosticCode.DivisionByZero, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("asin(2)")]        // not a real number (only roots, powers and logarithms of negatives are complex)
    [InlineData("1e200 * 1e200")]  // overflow
    [InlineData("0 ^ -1")]         // infinite
    public void Reports_results_that_are_not_finite_real_numbers(string expression)
    {
        var result = ExpressionEngine.Evaluate(expression);

        Assert.Equal(DiagnosticCode.NonFiniteResult, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Rejects_expressions_longer_than_the_limit()
    {
        var result = ExpressionEngine.Evaluate(new string('1', Parser.MaxLength + 1));

        Assert.Equal(DiagnosticCode.ExpressionTooLong, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("(", ")")]
    [InlineData("-", "")]
    [InlineData("2^", "")]
    public void Rejects_nesting_deeper_than_the_limit(string open, string close)
    {
        var count = Parser.MaxDepth + 1;
        var expression = string.Concat(Enumerable.Repeat(open, count)) + "1" + string.Concat(Enumerable.Repeat(close, count));

        var result = ExpressionEngine.Evaluate(expression);

        Assert.Equal(DiagnosticCode.ExpressionTooDeep, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("System.IO.File.Delete(\"x\")")]
    [InlineData("Environment.Exit(1)")]
    [InlineData("new object()")]
    public void Treats_code_like_input_as_invalid_expressions_not_code(string input)
    {
        var result = ExpressionEngine.Evaluate(input);

        Assert.False(result.IsSuccess);
        Assert.NotEmpty(result.Diagnostics);
    }
}
