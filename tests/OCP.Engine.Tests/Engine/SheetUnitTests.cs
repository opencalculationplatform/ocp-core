using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

public class SheetUnitTests
{
    [Fact]
    public void Shows_results_in_the_requested_display_unit()
    {
        var results = SheetEvaluator.Evaluate(["F := 12 kN", "F = kN", "F =", "F = lbf"]);

        Assert.Equal((12, "kN"), (results[1].DisplayMagnitude!.Value, results[1].DisplayUnit!.Symbol));
        Assert.Equal((12_000, "N"), (results[2].DisplayMagnitude!.Value, results[2].DisplayUnit!.Symbol));
        Assert.Equal(2_697.7, results[3].DisplayMagnitude!.Value, precision: 1);
    }

    [Fact]
    public void Definitions_are_shown_in_the_preferred_unit()
    {
        var result = Assert.Single(SheetEvaluator.Evaluate(["M := 20 kN * 3 m"]));

        Assert.Equal("N*m", result.DisplayUnit!.Symbol);
        Assert.Equal(60_000, result.DisplayMagnitude!.Value, precision: 9);
    }

    [Fact]
    public void A_display_unit_of_another_dimension_is_a_warning_and_the_result_shows_in_its_own()
    {
        var results = SheetEvaluator.Evaluate(["F := 12 kN", "F = m"]);

        var diagnostic = Assert.Single(results[1].Diagnostics);
        Assert.Equal((DiagnosticCode.DisplayUnitMismatch, DiagnosticSeverity.Warning), (diagnostic.Code, diagnostic.Severity));
        Assert.Equal(new TextSpan(4, 1), diagnostic.Span);
        Assert.Equal(12_000, results[1].Value!.Value.Magnitude);
        Assert.NotEqual("m", results[1].DisplayUnit?.Symbol);
    }

    [Theory]
    [InlineData("F = foo", DiagnosticCode.UnknownUnit)]
    [InlineData("F = 5", DiagnosticCode.UnexpectedToken)]
    [InlineData("F = kN kN", DiagnosticCode.UnexpectedToken)]
    public void Reports_malformed_display_units(string line, DiagnosticCode expected)
    {
        var results = SheetEvaluator.Evaluate(["F := 12 kN", line]);

        Assert.Equal(expected, Assert.Single(results[1].Diagnostics).Code);
    }

    [Fact]
    public void Defining_a_variable_with_a_unit_name_does_not_change_the_unit()
    {
        var results = SheetEvaluator.Evaluate(["m := 3", "2 m =", "2 * m ="]);

        Assert.Equal(new Quantity(2, Dimensions.Length), results[1].Value);
        Assert.Equal(Quantity.Dimensionless(6), results[2].Value);
    }

    [Fact]
    public void Computes_a_simply_supported_beam_check()
    {
        var results = SheetEvaluator.Evaluate(
        [
            "b := 300 mm",
            "h := 500 mm",
            "L := 6 m",
            "w := 25 kN/m",
            "I := b * h^3 / 12",
            "I = mm^4",
            "M := w * L^2 / 8",
            "M = kN*m",
            "σ := M / (I / (h / 2))",
            "σ = MPa",
        ]);

        Assert.All(results, r => Assert.False(r.HasErrors, string.Join("; ", r.Diagnostics)));
        Assert.Equal(3.125e9, results[5].DisplayMagnitude!.Value, precision: 3);
        Assert.Equal(112.5, results[7].DisplayMagnitude!.Value, precision: 9);
        Assert.Equal(9, results[9].DisplayMagnitude!.Value, precision: 9);
    }
}
