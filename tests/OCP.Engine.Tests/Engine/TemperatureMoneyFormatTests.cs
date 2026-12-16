using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Reports;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>The last of Mathcad's units: °C and °F, ¤, °, and the DMS, hhmmss and FIF displays.</summary>
public class TemperatureMoneyFormatTests
{
    private static IReadOnlyList<LineResult> Run(params string[] lines) => SheetEvaluator.Evaluate(lines, UnitPreferences.Si);

    private static string Shown(params string[] lines)
    {
        var line = Run(lines)[^1];
        Assert.False(line.HasErrors, string.Join(" | ", line.Diagnostics.Select(d => d.Message)));
        return ResultFormatting.ToLatex(line, new NumberFormat(6))!;
    }

    [Theory]
    [InlineData("20 °C =", 293.15)]
    [InlineData("68 °F =", 293.15)]
    [InlineData("-40 °F =", 233.15)]
    [InlineData("10 Δ°C =", 10)]
    [InlineData("9 Δ°F =", 5)]
    public void Celsius_and_fahrenheit_are_temperatures_on_their_scales(string line, double kelvin) =>
        Assert.Equal(kelvin, Run(line)[^1].Value!.Value.Magnitude, 9);

    [Fact]
    public void A_temperature_shows_in_celsius_and_fahrenheit() =>
        Assert.Equal((@"20\,\mathrm{°C}", @"68\,\mathrm{°F}"), (Shown("t := 293.15 K", "t = °C"), Shown("t := 20 °C", "t = °F")));

    [Fact]
    public void Two_temperatures_differ_by_kelvins() =>
        Assert.Equal(15, Run("a := 35 °C", "b := 20 °C", "a - b =")[^1].Value!.Value.Magnitude, 9);

    [Theory]
    [InlineData("1 °C/m =")]
    [InlineData("1 °C^2 =")]
    public void Celsius_stands_alone(string line)
    {
        var diagnostic = Assert.Single(Run(line)[^1].Diagnostics);
        Assert.Contains("Δ°C", diagnostic.Message);
    }

    [Theory]
    [InlineData(@"20\degree C", "20°C")]
    [InlineData(@"20^{\circ}C", "20°C")]
    [InlineData(@"20^{\circ}\mathrm{F}", "20°F")]
    [InlineData(@"5\,\Delta\degree\mathrm{C}", "5Δ°C")]
    [InlineData(@"30^{\circ}", "30 deg")]
    [InlineData(@"5\,\mathrm{¤}", "5¤")]
    public void Degrees_and_currency_come_from_the_formula_editor(string latex, string expected) =>
        Assert.Equal(expected, LatexTranslator.Translate(latex).Text!.Trim());

    [Fact]
    public void Money_is_its_own_dimension()
    {
        Assert.Equal(Dimensions.Money, Run("p := 12 ¤", "p =")[^1].Value!.Value.Dimension);
        Assert.True(Run("x := 12 ¤ + 1 m")[^1].HasErrors);
        Assert.Equal(@"6\,\mathrm{¤}/\mathrm{m}", Shown("r := 12 ¤ / 2 m", "r ="));
    }

    [Theory]
    [InlineData("a := 12.5042 deg", "a = DMS", @"12^{\circ}30'15.12''")]
    [InlineData("a := 29.99999999 deg", "a = DMS", @"30^{\circ}0'0''")]   // seconds round up
    [InlineData("t := 3723 s", "t = hhmmss", "1:02:03")]
    [InlineData("L := 63.5 in", "L = FIF", @"5'\,3.5''")]
    public void Dms_hhmmss_and_fif_show_as_mathcad_does(string definition, string shown, string expected) =>
        Assert.Equal(expected, Shown(definition, shown));

    [Fact]
    public void The_degree_sign_is_a_unit_too() =>
        Assert.Equal(Math.PI / 6, Run("a := 30° ", "a =")[^1].Value!.Value.Magnitude, 12);
}
