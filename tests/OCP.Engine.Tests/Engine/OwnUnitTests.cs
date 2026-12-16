using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Units a worksheet defines (blk := 2.5 kN), after a number and after '='; and units in →.</summary>
public class OwnUnitTests
{
    private static IReadOnlyList<LineResult> Evaluate(params string[] lines) => SheetEvaluator.Evaluate(lines, UnitPreferences.Si);

    [Fact]
    public void A_name_after_a_number_is_a_unit_the_worksheet_defines()
    {
        var lines = Evaluate("blk := 2.5 kN", "F := 4 blk", "F =");
        Assert.False(lines[2].HasErrors);
        Assert.Equal(10_000, lines[2].Value!.Value.Magnitude, 9);
    }

    [Fact]
    public void Own_units_combine_with_OCPs_and_take_powers()
    {
        var lines = Evaluate("blk := 2 kN", "w := 3 blk/m", "w =", "A := 2 blk^2", "A =");
        Assert.Equal(6000, lines[2].Value!.Value.Magnitude, 9);
        Assert.Equal(8_000_000, lines[4].Value!.Value.Magnitude, 6);
    }

    [Fact]
    public void A_result_shows_in_a_unit_the_worksheet_defines()
    {
        var line = Evaluate("blk := 2.5 kN", "F := 10 kN", "F = blk")[2];
        Assert.False(line.HasErrors);
        Assert.Equal("blk", line.DisplayUnit!.Symbol);
        Assert.Equal(4, line.DisplayMagnitude!.Value, 9);
    }

    [Fact]
    public void An_undefined_display_unit_is_a_warning_and_the_result_shows_as_usual()
    {
        var line = Evaluate("F := 10 kN", "F = blk")[1];
        Assert.False(line.HasErrors);
        Assert.Contains(line.Diagnostics, d => d.Message.Contains("'blk' is not a unit"));
        Assert.NotEqual("blk", line.DisplayUnit?.Symbol);
    }

    [Fact]
    public void The_display_follows_when_the_unit_is_redefined()
    {
        var sheet = new Sheet(UnitPreferences.Si);
        sheet.Update(["blk := 2.5 kN", "F := 10 kN", "F = blk"]);
        var lines = sheet.Update(["blk := 5 kN", "F := 10 kN", "F = blk"]);
        Assert.Equal(2, lines[2].DisplayMagnitude!.Value, 9);
    }

    [Theory]
    [InlineData("2 m + 30 cm →", @"2.3\,\mathrm{m}")]
    [InlineData("5 kN/(2 m^2) →", @"2500\,\mathrm{Pa}")]
    [InlineData("1 kg*9.81 m/s^2 →", @"9.81\,\mathrm{N}")]
    [InlineData("2 m*3 m →", @"6\,\mathrm{m}^{2}")]
    public void Units_are_converted_in_symbolic_results(string line, string expected) =>
        Assert.Equal(expected, Evaluate(line)[0].SymbolicLatex);
}
