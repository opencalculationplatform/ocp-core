using OCP.Core.Formatting;

namespace OCP.Tests.Core;

public class NumberFormatterTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(6000, "6000")]
    [InlineData(6000.0001, "6000")]
    [InlineData(0.1 + 0.2, "0.3")]                 // floating-point noise is rounded away
    [InlineData(1.0 / 3, "0.333333")]
    [InlineData(0.0015, "0.0015")]
    [InlineData(12345, "1.2345×10⁴")]               // at or above 10⁴
    [InlineData(3.125e9, "3.125×10⁹")]
    [InlineData(-4.5e6, "-4.5×10⁶")]
    [InlineData(0.00012, "1.2×10⁻⁴")]               // below 10⁻³
    [InlineData(9999.9999, "1×10⁴")]                // rounding carries past the threshold
    public void Formats_with_six_significant_digits_by_default(double value, string expected)
    {
        Assert.Equal(expected, NumberFormatter.Format(value));
    }

    [Theory]
    [InlineData(112.5, 3, "113")]
    [InlineData(0.123456, 2, "0.12")]
    [InlineData(12000, 4, "1.2×10⁴")]
    [InlineData(98765, 3, "9.88×10⁴")]
    public void Respects_the_number_of_significant_digits(double value, int digits, string expected)
    {
        Assert.Equal(expected, NumberFormatter.Format(value, new NumberFormat(digits)));
    }

    [Fact]
    public void Rounds_integer_digits_when_the_plain_range_is_wider()
    {
        var format = new NumberFormat(4, ScientificAbove: 1e6, ScientificBelow: 1e-6);

        Assert.Equal("123500", NumberFormatter.Format(123456, format));
        Assert.Equal("0.000001235", NumberFormatter.Format(1.23456e-6, format));
    }

    [Theory]
    [InlineData(3.125e9, "3.125×10^9")]
    [InlineData(0.00012, "1.2×10^-4")]
    public void Can_write_exponents_with_a_caret(double value, string expected)
    {
        Assert.Equal(expected, NumberFormatter.Format(value, new NumberFormat(SuperscriptExponent: false)));
    }

    [Fact]
    public void Writes_non_finite_values_plainly()
    {
        Assert.Equal("NaN", NumberFormatter.Format(double.NaN));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    public void Rejects_an_invalid_number_of_significant_digits(int digits)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NumberFormatter.Format(1, new NumberFormat(digits)));
    }
}
