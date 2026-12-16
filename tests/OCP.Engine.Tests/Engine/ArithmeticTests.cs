using OCP.Engine;

namespace OCP.Tests.Engine;

public class ArithmeticTests
{
    [Theory]
    [InlineData("42", 42)]
    [InlineData("1 + 2", 3)]
    [InlineData("2 + 3 * 4", 14)]
    [InlineData("(2 + 3) * 4", 20)]
    [InlineData("10 / 4", 2.5)]
    [InlineData("7 - 2 - 1", 4)]          // left-associative
    [InlineData("8 / 4 / 2", 1)]          // left-associative
    [InlineData("2 ^ 3 ^ 2", 512)]        // right-associative
    [InlineData("-2 ^ 2", -4)]            // '^' binds tighter than unary minus
    [InlineData("(-2) ^ 2", 4)]
    [InlineData("2 ^ -1", 0.5)]
    [InlineData("--3", 3)]
    [InlineData("+3", 3)]
    [InlineData("2 * -3", -6)]
    [InlineData("1.5e3", 1500)]
    [InlineData("2.5E-1", 0.25)]
    [InlineData(".5", 0.5)]
    [InlineData("((((1))))", 1)]
    [InlineData("3 − 1", 2)]         // Unicode minus sign
    [InlineData("3 × 2", 6)]         // multiplication sign
    public void Evaluates_arithmetic(string expression, double expected)
    {
        var result = ExpressionEngine.Evaluate(expression);

        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics));
        Assert.Equal(expected, result.Value!.Value.Magnitude, precision: 12);
        Assert.True(result.Value.Value.Dimension.IsDimensionless);
    }

    [Fact]
    public void Number_parsing_ignores_the_current_culture()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            // French uses ',' as the decimal separator; worksheets must still read '.'.
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("fr-FR");
            var result = ExpressionEngine.Evaluate("1.25 * 2");
            Assert.Equal(2.5, result.Value?.Magnitude);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Long_operator_chains_do_not_exhaust_the_stack()
    {
        // ~5000 nested binary nodes, close to the maximum accepted length.
        var expression = string.Join("+", Enumerable.Repeat("1", 4_999));

        var result = ExpressionEngine.Evaluate(expression);

        Assert.Equal(4_999, result.Value?.Magnitude);
    }

    [Fact]
    public void Nesting_at_the_depth_limit_is_still_evaluated()
    {
        var depth = OCP.Engine.Syntax.Parser.MaxDepth;
        var expression = string.Concat(Enumerable.Repeat("(1+", depth)) + "1" + new string(')', depth);

        var result = ExpressionEngine.Evaluate(expression);

        Assert.Equal(depth + 1, result.Value?.Magnitude);
    }
}
