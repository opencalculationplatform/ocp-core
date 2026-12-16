using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>rnd, runif and rnorm: random values that stay put until their line or SEED changes.</summary>
public class RandomTests
{
    private static IReadOnlyList<LineResult> Evaluate(params string[] lines) => SheetEvaluator.Evaluate(lines, UnitPreferences.Si);

    private static double Value(LineResult line)
    {
        Assert.False(line.HasErrors, string.Join("; ", line.Diagnostics.Select(d => d.Message)));
        return line.Value!.Value.Magnitude;
    }

    private static double[] Values(LineResult line)
    {
        Assert.False(line.HasErrors, string.Join("; ", line.Diagnostics.Select(d => d.Message)));
        return line.Matrix!.Elements.Select(e => e.Magnitude).ToArray();
    }

    [Fact]
    public void rnd_is_from_zero_up_to_x_and_keeps_its_unit()
    {
        var line = Evaluate("a := rnd(10 m)", "a =")[1];
        var value = Value(line);
        Assert.InRange(value, 0, 10);
        Assert.Equal(1, (int)line.Value!.Value.Dimension.Length.Numerator);   // metres
    }

    [Fact]
    public void The_values_stay_the_same_until_the_line_or_SEED_changes()
    {
        var first = Value(Evaluate("a := rnd(1)", "a =")[1]);
        Assert.Equal(first, Value(Evaluate("x := 3", "a := rnd(1)", "a =")[2]));        // other lines do not matter
        Assert.NotEqual(first, Value(Evaluate("b := rnd(1)", "b =")[1]));               // another line, another value
        Assert.NotEqual(first, Value(Evaluate("SEED := 2", "a := rnd(1)", "a =")[2]));  // SEED changes them all
    }

    [Fact]
    public void runif_and_rnorm_give_vectors()
    {
        var uniform = Values(Evaluate("runif(1000, 2, 5) =")[0]);
        Assert.Equal(1000, uniform.Length);
        Assert.All(uniform, v => Assert.InRange(v, 2, 5));
        Assert.True(uniform.Distinct().Count() > 990);

        var normal = Values(Evaluate("rnorm(4000, 10, 2) =")[0]);
        Assert.InRange(normal.Average(), 9.8, 10.2);
        var sd = Math.Sqrt(normal.Select(v => (v - normal.Average()) * (v - normal.Average())).Sum() / (normal.Length - 1));
        Assert.InRange(sd, 1.85, 2.15);
    }

    [Fact]
    public void A_range_line_draws_a_new_value_for_each_step()
    {
        var values = Values(Evaluate("i := 0..4", "rnd(1) + 0*i =")[1]);
        Assert.Equal(5, values.Distinct().Count());
    }

    [Theory]
    [InlineData("rnd(1, 2) =")]
    [InlineData("runif(0, 1, 2) =")]
    [InlineData("rnorm(3, 1 m, 2 s) =")]
    [InlineData("rnorm(3, 0, -1) =")]
    public void Wrong_arguments_are_explained(string line) =>
        Assert.True(Evaluate(line)[0].HasErrors);
}
