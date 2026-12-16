using OCP.Core.Diagnostics;
using OCP.Engine;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>ceil, floor, trunc, round and mod, with Mathcad's meaning.</summary>
public class RoundingFunctionTests
{
    [Theory]
    [InlineData(@"\operatorname{floor}\left(9.8\right)=", 9)]
    [InlineData(@"\operatorname{ceil}\left(9.2\right)=", 10)]
    [InlineData(@"\min\left(2\,m,300\,mm\right)=", 0.3)]
    [InlineData(@"\max\left(2\,m,300\,mm\right)=", 2)]
    public void Read_as_the_formula_editor_writes_them(string latex, double expected)
    {
        var line = SheetEvaluator.Evaluate([LatexTranslator.Translate(latex).Text!])[0];

        Assert.False(line.HasErrors, string.Join("; ", line.Diagnostics.Select(d => d.Message)));
        Assert.Equal(expected, line.Value!.Value.Magnitude, 12);
    }

    [Theory]
    [InlineData("ceil(9.8)", 10)]
    [InlineData("ceil(-9.8)", -9)]
    [InlineData("floor(9.8)", 9)]
    [InlineData("floor(-9.2)", -10)]
    [InlineData("trunc(-9.8)", -9)]
    [InlineData("round(2.5)", 3)]               // halves away from zero, as in Mathcad
    [InlineData("round(-2.5)", -3)]
    [InlineData("round(3.14159, 2)", 3.14)]
    [InlineData("round(2.675, 2)", 2.68)]       // as written: 2.675 is 2.67499999… in binary
    [InlineData("round(1.005, 2)", 1.01)]
    [InlineData("round(-2.675, 2)", -2.68)]
    [InlineData("round(1250, -2)", 1300)]       // to hundreds
    [InlineData("mod(7, 3)", 1)]
    [InlineData("mod(-7, 3)", -1)]              // the sign of the first argument
    public void Rounds_plain_numbers(string expression, double expected)
    {
        Assert.Equal(expected, ExpressionEngine.Evaluate(expression).Value!.Value.Magnitude, 12);
    }

    [Fact]
    public void Mod_keeps_the_unit_and_ceil_needs_a_plain_number()
    {
        Assert.Equal(0.02, ExpressionEngine.Evaluate("mod(170 mm, 50 mm)").Value!.Value.Magnitude, 12);
        Assert.Equal(DiagnosticCode.DimensionMismatch, ExpressionEngine.Evaluate("ceil(9.8 mm)").Diagnostics[0].Code);
        Assert.Equal(10, ExpressionEngine.Evaluate("ceil(9.8 mm / 1 mm)").Value!.Value.Magnitude, 12);
        Assert.Equal(DiagnosticCode.DivisionByZero, ExpressionEngine.Evaluate("mod(1, 0)").Diagnostics[0].Code);
    }

    [Fact]
    public void Are_read_from_the_formula_editor()
    {
        Assert.Equal(@"t:=ceil((t_r)/(1mm))*1mm", LatexTranslator.Translate(@"t\coloneq \mathrm{ceil}\left(\frac{t_{r}}{1\,\mathrm{mm}}\right)\cdot 1\,\mathrm{mm}").Text?.Replace(" ", ""));
    }
}
