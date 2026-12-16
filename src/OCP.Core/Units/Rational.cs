using System.Globalization;

namespace OCP.Core.Units;

/// <summary>
/// An exact fraction, used for dimension exponents so that sqrt(m^2) is exactly m.
/// Always normalised: lowest terms, positive denominator. Arithmetic is checked and throws
/// <see cref="OverflowException"/> rather than silently wrapping.
/// </summary>
public readonly struct Rational : IEquatable<Rational>
{
    // Stored as denominator - 1 so that default(Rational) is 0/1 rather than an invalid 0/0.
    private readonly int _denominatorMinusOne;

    public Rational(int numerator, int denominator = 1)
    {
        if (denominator == 0)
            throw new DivideByZeroException("A rational number cannot have a zero denominator.");

        long n = numerator, d = denominator;
        if (d < 0)
        {
            n = -n;
            d = -d;
        }

        var gcd = Gcd(Math.Abs(n), d);
        Numerator = checked((int)(n / gcd));
        _denominatorMinusOne = checked((int)(d / gcd)) - 1;
    }

    public static Rational Zero => default;

    public static Rational One => new(1);

    public int Numerator { get; }

    public int Denominator => _denominatorMinusOne + 1;

    public bool IsZero => Numerator == 0;

    public bool IsInteger => Denominator == 1;

    /// <summary>
    /// Finds p/q with q ≤ <paramref name="maxDenominator"/> equal to <paramref name="value"/>
    /// within floating-point tolerance, e.g. 0.333333333333 → 1/3.
    /// </summary>
    public static bool TryFromDouble(double value, int maxDenominator, out Rational result)
    {
        result = default;
        if (!double.IsFinite(value))
            return false;

        for (var q = 1; q <= maxDenominator; q++)
        {
            var p = Math.Round(value * q);
            if (Math.Abs(p) > int.MaxValue)
                return false;
            if (Math.Abs(p / q - value) <= 1e-9 * Math.Max(1, Math.Abs(value)))
            {
                result = new Rational((int)p, q);
                return true;
            }
        }
        return false;
    }

    public double ToDouble() => (double)Numerator / Denominator;

    public static Rational operator +(Rational a, Rational b) =>
        FromLong(checked((long)a.Numerator * b.Denominator + (long)b.Numerator * a.Denominator), checked((long)a.Denominator * b.Denominator));

    public static Rational operator -(Rational a, Rational b) => a + -b;

    public static Rational operator -(Rational a) => new(checked(-a.Numerator), a.Denominator);

    public static Rational operator *(Rational a, Rational b) =>
        FromLong(checked((long)a.Numerator * b.Numerator), checked((long)a.Denominator * b.Denominator));

    public static bool operator ==(Rational a, Rational b) => a.Equals(b);

    public static bool operator !=(Rational a, Rational b) => !a.Equals(b);

    public static implicit operator Rational(int value) => new(value);

    public bool Equals(Rational other) => Numerator == other.Numerator && Denominator == other.Denominator;

    public override bool Equals(object? obj) => obj is Rational other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Numerator, Denominator);

    public override string ToString() =>
        IsInteger
            ? Numerator.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{Numerator}/{Denominator}");

    private static Rational FromLong(long numerator, long denominator)
    {
        var gcd = Gcd(Math.Abs(numerator), Math.Abs(denominator));
        return new Rational(checked((int)(numerator / gcd)), checked((int)(denominator / gcd)));
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0)
            (a, b) = (b, a % b);
        return a == 0 ? 1 : a;
    }
}
