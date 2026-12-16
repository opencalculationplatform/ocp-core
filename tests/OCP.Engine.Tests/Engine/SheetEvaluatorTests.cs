using OCP.Core.Diagnostics;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

public class SheetEvaluatorTests
{
    [Fact]
    public void Evaluates_definitions_and_evaluations_top_to_bottom()
    {
        var results = SheetEvaluator.Evaluate(
        [
            "b := 0.3",
            "h := 0.5",
            "",
            "I := b * h^3 / 12",
            "I =",
            "b * h",
        ]);

        Assert.Equal(
            [LineKind.Definition, LineKind.Definition, LineKind.Blank, LineKind.Definition, LineKind.Evaluation, LineKind.Evaluation],
            results.Select(r => r.Kind));
        Assert.Equal("I", results[3].Name);
        Assert.Equal(0.003125, results[4].Value!.Value.Magnitude, precision: 12);
        Assert.Equal(0.15, results[5].Value!.Value.Magnitude, precision: 12);
        Assert.All(results, r => Assert.False(r.HasErrors));
    }

    [Fact]
    public void A_variable_is_undefined_above_its_definition()
    {
        var results = SheetEvaluator.Evaluate(["c + 1 =", "c := 1", "c + 1 ="]);

        Assert.Equal(DiagnosticCode.UndefinedVariable, Assert.Single(results[0].Diagnostics).Code);
        Assert.Equal(2, results[2].Value?.Magnitude);
    }

    [Fact]
    public void A_redefinition_applies_from_that_line_on()
    {
        var results = SheetEvaluator.Evaluate(["x := 1", "x =", "x := 5", "x ="]);

        Assert.Equal(1, results[1].Value?.Magnitude);
        Assert.Equal(5, results[3].Value?.Magnitude);
    }

    [Fact]
    public void A_failed_definition_leaves_the_name_undefined_below_it()
    {
        var results = SheetEvaluator.Evaluate(["x := 1", "x := 1 / 0", "x ="]);

        Assert.Equal(DiagnosticCode.DivisionByZero, Assert.Single(results[1].Diagnostics, d => d.IsError).Code);
        Assert.Equal(DiagnosticCode.UndefinedVariable, Assert.Single(results[2].Diagnostics).Code);
    }

    [Theory]
    [InlineData("x :=", DiagnosticCode.EmptyExpression)]
    [InlineData("1 := 2", DiagnosticCode.UnexpectedToken)]
    [InlineData("x := 1 = 2", DiagnosticCode.UnexpectedToken)]   // after "=" only a unit may follow
    [InlineData("1 + = 2", DiagnosticCode.UnexpectedToken)]
    public void Reports_malformed_statements(string line, DiagnosticCode expected)
    {
        var result = Assert.Single(SheetEvaluator.Evaluate([line]));

        Assert.Null(result.Value);
        Assert.Equal(expected, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void An_error_on_one_line_does_not_stop_later_lines()
    {
        var results = SheetEvaluator.Evaluate(["a := (", "b := 2", "b * 3 ="]);

        Assert.True(results[0].HasErrors);
        Assert.Equal(6, results[2].Value?.Magnitude);
    }
}
