using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Programs as the user edits them: indented text.</summary>
public class ProgramTextTests
{
    private const string BasePlate = "B_1 :=\n  for i in 0 .. rows(a) - 1\n    if a[i] < b[i]\n      Z[i] ← a[i]\n    else\n      Z[i] ← b[i]\n    Z\n= mm";

    private static LineResult Run(string[] above, string program) =>
        SheetEvaluator.Evaluate([.. above, Sheet.ProgramPrefix + System.Text.Json.JsonSerializer.Serialize(ProgramText.Parse(program))], UnitPreferences.Si)[^1];

    [Fact]
    public void Reads_and_runs_a_program()
    {
        var line = Run(["a := [220 mm; 145 mm]", "b := [170 mm; 140 mm]"], BasePlate);

        Assert.False(line.HasErrors);
        Assert.Equal([0.17, 0.14], line.Matrix!.Elements.Select(e => Math.Round(e.Magnitude, 12)));
        Assert.Equal("mm", line.MatrixUnits![0].Symbol);
        Assert.True(line.ShowsValue);
    }

    [Theory]
    [InlineData(BasePlate)]
    [InlineData("X :=\n  s ← 0\n  for i in 0, 2 .. 6\n    s ← s + i\n  s")]
    [InlineData("X :=\n  for v in w\n    if v > 2\n      break\n    else if v < 0\n      continue\n    else\n      return v\n  0\n=")]
    [InlineData("X :=\n  n ← 1\n  while n < 9\n    M[1, 2] ← n\n    n ← n * 2\n  M")]
    public void Writes_what_it_reads(string text) =>
        Assert.Equal(text, ProgramText.Write(ProgramText.Parse(text)));

    [Fact]
    public void Takes_an_arrow_typed_on_the_keyboard()
    {
        var line = Run([], "X :=\n  s <- 2\n  s*3");

        Assert.Equal(6, line.Value!.Value.Magnitude);
    }

    [Theory]
    [InlineData("for i in 0 .. 3", "starts with its name")]
    [InlineData("X :=", "no statements")]
    [InlineData("X :=\n  for i in 0 .. 3\n  s", "must be indented")]
    [InlineData("X :=\n  s ← 1\n      t ← 2", "indented further")]
    [InlineData("X :=\n  else\n    1", "no \"if\"")]
    [InlineData("X :=\n  s ← (1", "Line 2")]
    [InlineData("X :=\n  for i\n    1", "a loop is written")]
    [InlineData("X :=\n  1\n= bananas", "not a unit")]
    public void Says_where_a_program_cannot_be_read(string text, string fragment) =>
        Assert.Contains(fragment, Assert.Throws<ProgramSyntaxException>(() => ProgramText.Parse(text)).Message);
}
