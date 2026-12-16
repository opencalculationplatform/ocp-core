using System.Text.Json;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Mathcad programs run by EngCal: loops, conditions and local names.</summary>
public class ProgramLineTests
{
    private static ProgramStep Set(string name, string value, params string[] indices) =>
        new("set") { Name = name, Expression = value, Indices = indices.Length > 0 ? indices : null };

    private static ProgramStep Value(string value) => new("value") { Expression = value };

    private static ProgramStep For(string name, string from, string to, params ProgramStep[] steps) =>
        new("for") { Name = name, From = from, To = to, Steps = steps };

    private static ProgramStep If(string test, ProgramStep[] then, ProgramStep[]? otherwise = null) =>
        new("if") { Branches = otherwise is null ? [new ProgramBranch(test, then)] : [new ProgramBranch(test, then), new ProgramBranch(null, otherwise)] };

    private static string Line(string name, params ProgramStep[] steps) =>
        Sheet.ProgramPrefix + JsonSerializer.Serialize(new ProgramLine(name, null, steps));

    private static LineResult Run(string[] above, params ProgramStep[] steps) =>
        SheetEvaluator.Evaluate([.. above, Line("X", steps)], UnitPreferences.Si)[^1];

    [Fact]
    public void Runs_the_loop_of_the_base_plate_sheet()
    {
        // The smaller of a[i] and b[i], element by element.
        var line = Run(["a := [220 mm; 145 mm]", "b := [170 mm; 140 mm]"],
            For("i", "0", "rows(a) - 1",
                If("a[i] < b[i]", [Set("Z", "a[i]", "i")], [Set("Z", "b[i]", "i")]),
                Value("Z")));

        Assert.False(line.HasErrors);
        Assert.Equal([0.17, 0.14], line.Matrix!.Elements.Select(e => Math.Round(e.Magnitude, 12)));
        Assert.Equal(Dimensions.Length, line.Matrix.Elements[0].Dimension);
    }

    [Fact]
    public void Adds_up_in_a_loop_with_local_names()
    {
        var line = Run([], Set("s", "0"), For("i", "1", "4", Set("s", "s + i")), Value("s"));

        Assert.Equal(10, line.Value!.Value.Magnitude);
    }

    [Fact]
    public void Steps_by_the_second_value_of_a_range_and_downwards()
    {
        var stepped = Run([], Set("s", "0"), new ProgramStep("for") { Name = "i", From = "0", Next = "2", To = "6", Steps = [Set("s", "s + i")] }, Value("s"));
        var down = Run([], Set("s", "0"), For("i", "3", "1", Set("s", "s + i")), Value("s"));

        Assert.Equal(12, stepped.Value!.Value.Magnitude);
        Assert.Equal(6, down.Value!.Value.Magnitude);
    }

    [Fact]
    public void Goes_through_a_vector_breaks_and_returns()
    {
        var over = Run(["v := [1; 2; 3]"], Set("s", "0"), new ProgramStep("for") { Name = "x", Expression = "v", Steps = [If("x > 2", [new ProgramStep("break")]), Set("s", "s + x")] }, Value("s"));
        var early = Run([], For("i", "1", "9", If("i == 3", [new ProgramStep("return") { Expression = "i * 10" }])), Value("0"));

        Assert.Equal(3, over.Value!.Value.Magnitude);
        Assert.Equal(30, early.Value!.Value.Magnitude);
    }

    [Fact]
    public void Runs_while_a_test_holds()
    {
        var line = Run([], Set("n", "1"), new ProgramStep("while") { Expression = "n < 100", Steps = [Set("n", "n * 2")] }, Value("n"));

        Assert.Equal(128, line.Value!.Value.Magnitude);
    }

    [Fact]
    public void Follows_origin_when_filling_a_vector()
    {
        var line = Run(["ORIGIN := 1"], For("i", "1", "2", Set("Z", "i * 10", "i")), Value("Z"));

        Assert.Equal([10.0, 20], line.Matrix!.Elements.Select(e => e.Magnitude));
    }

    [Fact]
    public void A_program_that_never_ends_is_stopped()
    {
        var line = Run([], Set("n", "1"), new ProgramStep("while") { Expression = "n > 0", Steps = [Set("n", "n + 1")] }, Value("n"));

        Assert.Contains("more than", line.Diagnostics.Single(d => d.IsError).Message);
    }

    [Fact]
    public void A_failing_step_is_reported_and_defines_nothing()
    {
        var lines = SheetEvaluator.Evaluate([Line("X", Value("nothing + 1")), "X ="], UnitPreferences.Si);

        Assert.Contains("not defined", lines[0].Diagnostics[0].Message);
        Assert.True(lines[1].HasErrors);
    }

    [Fact]
    public void Runs_again_when_something_it_reads_changes()
    {
        var sheet = new Sheet(UnitPreferences.Si);
        var program = Line("X", For("i", "1", "2", Set("s", "i * k")), Value("s"));
        sheet.Update(["k := 2", program, "X ="]);

        var lines = sheet.Update(["k := 5", program, "X ="]);

        Assert.Equal(10, lines[2].Value!.Value.Magnitude);
    }
}
