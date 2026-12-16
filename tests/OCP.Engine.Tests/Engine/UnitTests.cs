using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine;

namespace OCP.Tests.Engine;

public class UnitTests
{
    private static readonly Dimension Acceleration = Dimensions.Length.Divide(Dimensions.Time.Pow(2));

    public static TheoryData<string, double, Dimension> Quantities => new()
    {
        { "300 mm", 0.3, Dimensions.Length },
        { "300mm", 0.3, Dimensions.Length },              // no space needed
        { "-300 mm", -0.3, Dimensions.Length },
        { "2 m + 30 cm", 2.3, Dimensions.Length },
        { "1 ft - 12 in", 0, Dimensions.Length },
        { "2 m * 3 m", 6, Dimensions.Area },
        { "2 m^2", 2, Dimensions.Area },                   // the exponent belongs to the unit
        { "5 kN/m^2", 5_000, Dimensions.Pressure },
        { "12 kN*m", 12_000, Dimensions.Energy },
        { "9.81 m/s^2", 9.81, Acceleration },
        { "1 m^-1", 1, Dimensions.Length.Pow(-1) },
        { "10 kN / 2", 5_000, Dimensions.Force },          // '/' followed by a number ends the unit
        { "6 m / 2 s", 3, Dimensions.Length.Divide(Dimensions.Time) },
        { "(4 m^2)^0.5", 2, Dimensions.Length },
        { "(8 m^3)^(1/3)", 2, Dimensions.Length },
        { "(2 m)^-2", 0.25, Dimensions.Length.Pow(-2) },
        { "100 mm / 1 m", 0.1, Dimensions.None },
        { "1 kip", 4_448.2216152605, Dimensions.Force },
        { "1 psi", 6_894.757293168, Dimensions.Pressure },
        { "1 tonne", 1_000, Dimensions.Mass },
        { "2 hr", 7_200, Dimensions.Time },
        { "90 deg", Math.PI / 2, Dimensions.None },
    };

    [Theory]
    [MemberData(nameof(Quantities))]
    public void Converts_unit_literals_to_SI(string expression, double siMagnitude, Dimension dimension)
    {
        var result = ExpressionEngine.Evaluate(expression);

        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics));
        Assert.Equal(siMagnitude, result.Value!.Value.Magnitude, precision: 9);
        Assert.Equal(dimension, result.Value.Value.Dimension);
    }

    [Fact]
    public void A_spaced_operator_multiplies_by_a_variable_not_a_unit()
    {
        var variables = new Dictionary<string, Quantity> { ["gm"] = new(9.81, Acceleration) };

        var spaced = ExpressionEngine.Evaluate("3 kg * gm", variables);
        var tight = ExpressionEngine.Evaluate("3 kg*gm", variables);

        Assert.Equal(29.43, spaced.Value!.Value.Magnitude, precision: 9);
        Assert.Equal(Dimensions.Force, spaced.Value.Value.Dimension);
        Assert.Equal(Dimensions.Mass.Pow(2), tight.Value!.Value.Dimension);   // kilogram·gram (gm, as in Mathcad)
    }

    [Fact]
    public void Unit_names_are_not_variables()
    {
        var result = ExpressionEngine.Evaluate("5 * kN");

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.UndefinedVariable, diagnostic.Code);
        Assert.Contains("is a unit", diagnostic.Message);
    }

    [Fact]
    public void Rejects_adding_incompatible_dimensions_covering_both_operands()
    {
        var diagnostic = Assert.Single(ExpressionEngine.Evaluate("2 m + 3 kg").Diagnostics);

        Assert.Equal(DiagnosticCode.DimensionMismatch, diagnostic.Code);
        Assert.Equal(new TextSpan(0, 10), diagnostic.Span);
        Assert.Contains("m", diagnostic.Message);
        Assert.Contains("kg", diagnostic.Message);
    }

    [Theory]
    [InlineData("1 m + 1", DiagnosticCode.DimensionMismatch)]
    [InlineData("1 kN - 1 kN*m", DiagnosticCode.DimensionMismatch)]
    [InlineData("2^(1 m)", DiagnosticCode.DimensionedExponent)]
    [InlineData("(2 m)^0.123456789", DiagnosticCode.NonRationalExponent)]
    [InlineData("2 foo", DiagnosticCode.UndefinedVariable)]   // a unit the worksheet would define (foo := …)
    [InlineData("2 kN/foo", DiagnosticCode.UndefinedVariable)]  // a non-unit after '/' ends the unit: 2 kN divided by variable foo
    [InlineData("5 m^x", DiagnosticCode.InvalidUnitExponent)]
    [InlineData("5 m^", DiagnosticCode.InvalidUnitExponent)]
    [InlineData("5 m^0.123456789", DiagnosticCode.InvalidUnitExponent)]
    [InlineData("5 m^1001", DiagnosticCode.InvalidUnitExponent)]
    [InlineData("1 m / 0 s", DiagnosticCode.DivisionByZero)]
    [InlineData("((((1 m^1000)^1000)^1000)^1000)", DiagnosticCode.NonFiniteResult)]
    public void Reports_unit_errors(string expression, DiagnosticCode expected)
    {
        var result = ExpressionEngine.Evaluate(expression);

        Assert.False(result.IsSuccess);
        Assert.Equal(expected, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Reports_dimension_errors_and_undefined_variables_together()
    {
        var result = ExpressionEngine.Evaluate("(1 m + 1 s) * x");

        Assert.Equal(
            [DiagnosticCode.DimensionMismatch, DiagnosticCode.UndefinedVariable],
            result.Diagnostics.Select(d => d.Code));
    }
}
