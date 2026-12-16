using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Differential equations: rkfixed and Rkadapt, as Mathcad's.</summary>
public class OdeTests
{
    private static IReadOnlyList<LineResult> Run(params string[] lines) => SheetEvaluator.Evaluate(lines, UnitPreferences.Si);

    private static IReadOnlyList<OCP.Core.Units.Quantity> Table(params string[] lines)
    {
        var results = Run(lines);
        Assert.True(results[^1].Matrix is not null, string.Join("; ", results.SelectMany(r => r.Diagnostics).Select(d => d.Message)));
        return results[^1].Matrix!.Elements;
    }

    [Fact]
    public void Exponential_decay_matches_e_to_the_minus_t()
    {
        // y' = −y, y(0) = 1: y(1) = e⁻¹. The table is 11 rows of t and y.
        foreach (var name in new[] { "rkfixed", "Rkadapt" })
        {
            var table = Table("D(t, y) := -y", $"{name}(1, 0, 1, 10, D) =");
            Assert.Equal(22, table.Count);
            Assert.Equal(1, table[20].Magnitude, 12);                                  // t at the last row
            Assert.Equal(Math.Exp(-1), table[21].Magnitude, name == "rkfixed" ? 5 : 9);   // RK4 with h = 0.1: an error of about 3e-7
        }
    }

    [Fact]
    public void A_system_keeps_the_units_of_each_value()
    {
        // A mass on a spring: x'' = −(k/m)·x, as y = [x, v]; ω = √(k/m) = 2 rad/s, x(t) = 0.1 m·cos(2t).
        var table = Table("k := 400 N/m", "m := 100 kg", "D(t, y) := [y[1]; -k/m*y[0]]", "Rkadapt([0.1 m; 0 m/s], 0 s, 1 s, 4, D) =");
        Assert.Equal(15, table.Count);                                                  // 5 rows of t, x, v
        Assert.Equal(0.1 * Math.Cos(2), table[13].Magnitude, 9);                         // x at t = 1 s
        Assert.Equal(-0.2 * Math.Sin(2), table[14].Magnitude, 9);                        // v
        Assert.Equal(Dimensions.Time, table[12].Dimension);
        Assert.Equal(Dimensions.Length, table[13].Dimension);
    }

    [Fact]
    public void Wrong_derivatives_are_reported()
    {
        Assert.Contains("name of a function", Run("Rkadapt(1, 0, 1, 10, 5) =")[^1].Diagnostics[0].Message);
        Assert.Contains("derivative", Run("D(t, y) := y", "rkfixed(1 m, 0 s, 1 s, 10, D) =")[^1].Diagnostics[0].Message);   // m, not m/s
    }
}
