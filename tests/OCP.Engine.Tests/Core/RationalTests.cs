using OCP.Core.Units;

namespace OCP.Tests.Core;

public class RationalTests
{
    [Fact]
    public void Is_normalised_to_lowest_terms_with_a_positive_denominator()
    {
        Assert.Equal(new Rational(1, 2), new Rational(2, 4));
        var negative = new Rational(1, -2);
        Assert.Equal((-1, 2), (negative.Numerator, negative.Denominator));
    }

    [Fact]
    public void Default_is_zero_over_one()
    {
        Assert.Equal(Rational.Zero, default);
        Assert.Equal(1, default(Rational).Denominator);
    }

    [Fact]
    public void Supports_exact_arithmetic()
    {
        Assert.Equal(new Rational(5, 6), new Rational(1, 2) + new Rational(1, 3));
        Assert.Equal(new Rational(1, 6), new Rational(1, 2) - new Rational(1, 3));
        Assert.Equal(Rational.One, new Rational(2, 3) * new Rational(3, 2));
    }

    [Theory]
    [InlineData(0.5, 1, 2)]
    [InlineData(2.0, 2, 1)]
    [InlineData(-1.5, -3, 2)]
    [InlineData(1.0 / 3, 1, 3)]
    public void Recognises_simple_fractions_in_doubles(double value, int numerator, int denominator)
    {
        Assert.True(Rational.TryFromDouble(value, 100, out var result));
        Assert.Equal(new Rational(numerator, denominator), result);
    }

    [Theory]
    [InlineData(Math.PI)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Rejects_values_that_are_not_simple_fractions(double value)
    {
        Assert.False(Rational.TryFromDouble(value, 100, out _));
    }

    [Fact]
    public void Throws_on_overflow_instead_of_wrapping()
    {
        Assert.Throws<OverflowException>(() => new Rational(int.MaxValue) * 2);
    }
}
