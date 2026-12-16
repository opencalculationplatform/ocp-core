using OCP.Core.Formatting;

namespace OCP.Tests.Core;

/// <summary>
/// Numbers are rounded as they are written, not as their binary fractions are stored: a .NET
/// runtime that rounds the stored value (as .NET 11 does) must not change what OCP shows.
/// </summary>
public class DecimalRoundingTests
{
    [Theory]
    [InlineData(2.675, 2, 2.68)]
    [InlineData(1.005, 2, 1.01)]
    [InlineData(-2.675, 2, -2.68)]
    [InlineData(1.2345, 3, 1.235)]
    [InlineData(0.5, 0, 1)]
    [InlineData(-0.5, 0, -1)]
    [InlineData(1250, -2, 1300)]
    [InlineData(123456, -2, 123500)]
    [InlineData(0.1 + 0.2, 15, 0.3)]          // 0.30000000000000004 is written 0.3
    [InlineData(1e-25, 2, 0)]
    public void Halves_go_away_from_zero_as_written(double value, int places, double expected)
    {
        Assert.Equal(expected, DecimalRounding.Round(value, places));
    }

    [Fact]
    public void Other_modes_and_numbers_beyond_its_range_are_kept()
    {
        Assert.Equal(2.68, DecimalRounding.Round(2.675, 2, MidpointRounding.ToEven));
        Assert.Equal(2.62, DecimalRounding.Round(2.625, 2, MidpointRounding.ToEven));
        Assert.Equal(1e30, DecimalRounding.Round(1e30, 2));
        Assert.Equal(double.NaN, DecimalRounding.Round(double.NaN, 2));
        Assert.Equal(double.PositiveInfinity, DecimalRounding.Round(double.PositiveInfinity, 2));
    }

    [Theory]
    [InlineData(-1234.5, "-1235")]                // 4 significant digits
    [InlineData(2.675, "2.675")]
    [InlineData(0.00012345, "1.235×10⁻⁴")]
    public void Results_show_the_halves_rounded_up(double value, string expected)
    {
        Assert.Equal(expected, NumberFormatter.Format(value, new NumberFormat(SignificantDigits: 4)));
    }
}
