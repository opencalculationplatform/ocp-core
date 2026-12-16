using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine;

namespace OCP.Tests.Engine;

public class VariableTests
{
    private static readonly Dictionary<string, Quantity> Variables = new()
    {
        ["a"] = Quantity.Dimensionless(2),
        ["b"] = Quantity.Dimensionless(3),
        ["f_ck"] = Quantity.Dimensionless(30),
        ["σ_max"] = Quantity.Dimensionless(250),
    };

    [Theory]
    [InlineData("a", 2)]
    [InlineData("a * b + 1", 7)]
    [InlineData("a ^ b", 8)]
    [InlineData("f_ck / 1.5", 20)]
    [InlineData("σ_max / 2", 125)]
    public void Resolves_variable_references(string expression, double expected)
    {
        var result = ExpressionEngine.Evaluate(expression, Variables);

        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics));
        Assert.Equal(expected, result.Value!.Value.Magnitude, precision: 12);
    }

    [Fact]
    public void Reports_an_undefined_variable_with_its_position()
    {
        var result = ExpressionEngine.Evaluate("a + x", Variables);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.UndefinedVariable, diagnostic.Code);
        Assert.Equal(new TextSpan(4, 1), diagnostic.Span);
        Assert.Contains("'x'", diagnostic.Message);
    }

    [Fact]
    public void Reports_every_undefined_variable_in_an_expression()
    {
        var result = ExpressionEngine.Evaluate("x * a + y / z", Variables);

        Assert.Equal(
            ["x", "y", "z"],
            result.Diagnostics.Select(d => d.Message.Split('\'')[1]));
        Assert.All(result.Diagnostics, d => Assert.Equal(DiagnosticCode.UndefinedVariable, d.Code));
    }

    [Fact]
    public void Variable_names_are_case_sensitive()
    {
        var result = ExpressionEngine.Evaluate("A", Variables);

        Assert.Equal(DiagnosticCode.UndefinedVariable, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void An_expression_with_no_variable_scope_treats_names_as_undefined()
    {
        var result = ExpressionEngine.Evaluate("a");

        Assert.Equal(DiagnosticCode.UndefinedVariable, Assert.Single(result.Diagnostics).Code);
    }
}
