using OCP.Core.Units;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Range variables, as Mathcad's: i := 0..10; a line using one is calculated for each value.</summary>
public class RangeVariableTests
{
    private static IReadOnlyList<LineResult> Evaluate(params string[] lines) => SheetEvaluator.Evaluate(lines, UnitPreferences.Si);

    private static double[] Values(LineResult line)
    {
        Assert.False(line.HasErrors, string.Join("; ", line.Diagnostics.Select(d => d.Message)));
        return line.Matrix!.Elements.Select(e => e.Magnitude).ToArray();
    }

    private static string Error(params string[] lines)
    {
        var last = Evaluate(lines)[^1];
        Assert.True(last.HasErrors);
        return last.Diagnostics.First(d => d.IsError).Message;
    }

    [Fact]
    public void A_range_has_its_values()
    {
        Assert.Equal([0, 1, 2, 3], Values(Evaluate("i := 0..3", "i =")[1]));
        Assert.Equal([3, 2, 1], Values(Evaluate("i := 3..1", "i =")[1]));                     // counting down
        Assert.Equal([1, 1.5, 2, 2.5, 3], Values(Evaluate("x := 1, 1.5..3", "x =")[1]));
        Assert.Equal(11, Values(Evaluate("t := 0, 0.1..1", "t =")[1]).Length);                // the last one counts, to rounding
        var lengths = Evaluate("L := 0 m, 0.5 m..2 m", "L =")[1];
        Assert.Equal([0, 0.5, 1, 1.5, 2], Values(lengths));
        Assert.Equal(Dimensions.Length, lengths.Matrix!.Elements[0].Dimension);
    }

    [Fact]
    public void A_line_using_a_range_is_calculated_for_each_value()
    {
        Assert.Equal([0, 1, 4, 9], Values(Evaluate("i := 0..3", "i^2 =")[1]));
        Assert.Equal([0, 2, 8], Values(Evaluate("i := 0..2", "y := 2 * i^2", "y =")[2]));
        // A beam's moments along it: M(x) at x = 0, 1.5 … 6 m.
        var moments = Evaluate("w := 10 kN/m", "L := 6 m", "x := 0 m, 1.5 m..L", "M := w * x * (L - x) / 2", "M =")[4];
        Assert.Equal([0, 33750, 45000, 33750, 0], Values(moments));
        // Each value of a vector, by its index.
        Assert.Equal([10, 40, 90], Values(Evaluate("v := [1; 2; 3]", "k := 0..2", "10 * v[k]^2 =")[2]));
    }

    [Fact]
    public void Elements_are_defined_for_each_value_of_the_index()
    {
        Assert.Equal([0, 1, 4, 9, 16], Values(Evaluate("i := 0..4", "x[i] := i^2", "x =")[2]));
        // Two ranges make a matrix.
        var table = Evaluate("i := 0..1", "j := 0..2", "M[i, j] := 10 * i + j", "M =")[3];
        Assert.Equal([0, 1, 2, 10, 11, 12], Values(table));
        Assert.Equal((2, 3), (table.Matrix!.Rows, table.Matrix.Columns));
        // A single element; the others stay, and the matrix grows with zeros.
        Assert.Equal([1, 2, 0, 7], Values(Evaluate("v := [1; 2]", "v[3] := 7", "v =")[2]));
        // As in Mathcad's files: n := 1, 2 .. 4 with ORIGIN 1.
        Assert.Equal([2, 4, 6, 8], Values(Evaluate("ORIGIN := 1", "n := 1..4", "T[n] := 2 * n", "T =")[3]));
    }

    [Fact]
    public void Mistakes_are_explained()
    {
        Assert.Contains("one", Error("i := 0..2", "j := 0..2", "i + j ="));
        Assert.Contains("not in the indices", Error("i := 0..2", "j := 0..2", "x[i] := j"));
        Assert.Contains("needs its step", Error("L := 0 m..3 m"));
        Assert.Contains("away from", Error("x := 0, 1..-3"));
        Assert.Contains("whole number", Error("i := 0, 0.5..1", "x[i] := 1"));
        Assert.Contains("at most", Error("i := 0..1e9"));
    }

    [Fact]
    public void Outside_a_line_a_range_is_the_vector_of_its_values()
    {
        // In a function body (not calculated for each value), and in a whole-vector function.
        var lines = Evaluate("i := 1..4", "f(a) := a + sum(k, 0, 3, i[k])", "f(0) =");
        Assert.Equal(10, lines[2].Value!.Value.Magnitude);
        Assert.Equal("i:=0..10", LatexTranslator.Translate(@"i\coloneq0..10").Text!.Replace(" ", ""));
        Assert.Equal("1.5", Parser.ParseStatement("x := 1.5..3").Node is Definition { Expression: RangeLiteral { First: NumberLiteral { Value: var v } } } ? v.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
    }
}
