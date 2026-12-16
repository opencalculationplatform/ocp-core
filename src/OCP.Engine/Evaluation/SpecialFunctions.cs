namespace OCP.Engine.Evaluation;

/// <summary>The gamma and error functions, to about 14 significant digits.</summary>
public static class SpecialFunctions
{
    // Lanczos approximation, g = 7, n = 9.
    private static readonly double[] Lanczos =
    [
        0.99999999999980993, 676.5203681218851, -1259.1392167224028, 771.32342877765313,
        -176.61502916214059, 12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7,
    ];

    /// <summary>Γ(x); NaN at 0 and the negative whole numbers, where it has poles.</summary>
    public static double Gamma(double x)
    {
        if (double.IsNaN(x) || (x <= 0 && x == Math.Floor(x)))
            return double.NaN;
        // Whole numbers exactly, while they fit: Γ(n) = (n − 1)!.
        if (x == Math.Floor(x) && x <= 171)
        {
            var product = 1.0;
            for (var k = 2; k < x; k++)
                product *= k;
            return product;
        }
        if (x < 0.5)
            return Math.PI / (Math.Sin(Math.PI * x) * Gamma(1 - x));   // reflection
        x -= 1;
        var sum = Lanczos[0];
        for (var i = 1; i < Lanczos.Length; i++)
            sum += Lanczos[i] / (x + i);
        var t = x + 7.5;
        // Γ(x + 1) = √(2π) t^(x + 0.5) e^(−t) sum, with the power split so large x does not overflow early.
        var power = Math.Pow(t, (x + 0.5) / 2);
        return Math.Sqrt(2 * Math.PI) * power * (power * Math.Exp(-t)) * sum;
    }

    /// <summary>The error function, erf(x) = 2/√π ∫₀ˣ e^(−t²) dt.</summary>
    public static double Erf(double x)
    {
        if (double.IsNaN(x))
            return double.NaN;
        if (Math.Abs(x) >= 3)
            return Math.Sign(x) * (1 - ErfcLarge(Math.Abs(x)));
        // The Taylor series: its terms stay small enough below 3 for full accuracy.
        double term = x, sum = x;
        var x2 = x * x;
        for (var n = 1; n < 200; n++)
        {
            term *= -x2 / n;
            var next = term / (2 * n + 1);
            sum += next;
            if (Math.Abs(next) < 1e-17 * Math.Abs(sum))
                break;
        }
        return 2 / Math.Sqrt(Math.PI) * sum;
    }

    /// <summary>The complementary error function, 1 − erf(x), accurate far into the tail.</summary>
    public static double Erfc(double x)
    {
        if (double.IsNaN(x))
            return double.NaN;
        if (x >= 3)
            return ErfcLarge(x);
        if (x <= -3)
            return 2 - ErfcLarge(-x);
        return 1 - Erf(x);
    }

    // erfc(x) for x ≥ 3: the continued fraction e^(−x²)/√π · 1/(x + (1/2)/(x + 1/(x + (3/2)/(x + …)))), by Lentz's method.
    private static double ErfcLarge(double x)
    {
        const double tiny = 1e-300;
        var f = x;
        var c = x;
        var d = 0.0;
        for (var n = 1; n < 500; n++)
        {
            var a = n / 2.0;
            d = x + a * d;
            d = Math.Abs(d) < tiny ? tiny : d;
            c = x + a / c;
            c = Math.Abs(c) < tiny ? tiny : c;
            d = 1 / d;
            var delta = c * d;
            f *= delta;
            if (Math.Abs(delta - 1) < 1e-16)
                break;
        }
        return Math.Exp(-x * x) / Math.Sqrt(Math.PI) / f;
    }
}
