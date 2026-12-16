using OCP.Core.Formatting;

namespace OCP.Tests.Core;

public class LatexFormatterTests
{
    [Theory]
    [InlineData(112.5, "112.5")]
    [InlineData(3.125e9, @"3.125\times10^{9}")]
    [InlineData(-1.2e-4, @"-1.2\times10^{-4}")]
    public void Writes_numbers(double value, string expected)
    {
        Assert.Equal(expected, LatexFormatter.Number(value));
    }

    [Theory]
    [InlineData("kN", @"\mathrm{kN}")]
    [InlineData("kN*m", @"\mathrm{kN}\cdot\mathrm{m}")]
    [InlineData("mm^4", @"\mathrm{mm}^{4}")]
    [InlineData("m^-1", @"\mathrm{m}^{-1}")]
    [InlineData("m^(1/2)", @"\mathrm{m}^{1/2}")]
    [InlineData("kg*m^2/(s^3*A)", @"\mathrm{kg}\cdot\mathrm{m}^{2}/(\mathrm{s}^{3}\cdot\mathrm{A})")]
    [InlineData("1/s", @"1/\mathrm{s}")]
    public void Writes_units_upright(string symbol, string expected)
    {
        Assert.Equal(expected, LatexFormatter.Unit(symbol));
    }

    [Fact]
    public void Writes_quantities_with_a_thin_space()
    {
        Assert.Equal(@"112.5\,\mathrm{kN}\cdot\mathrm{m}", LatexFormatter.Quantity(112.5, "kN*m"));
        Assert.Equal("0.5", LatexFormatter.Quantity(0.5, ""));
    }

    [Theory]
    [InlineData("kN}")]
    [InlineData(@"\evil")]
    [InlineData("m^(2")]
    public void Rejects_anything_that_is_not_a_unit_symbol(string symbol)
    {
        Assert.Throws<FormatException>(() => LatexFormatter.Unit(symbol));
    }
}
