using OCP.Core.Units;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Global definitions, x ≡ value, as Mathcad's: they hold everywhere in the worksheet.</summary>
public class GlobalDefinitionTests
{
    private static IReadOnlyList<LineResult> Evaluate(params string[] lines) => SheetEvaluator.Evaluate(lines, UnitPreferences.Si);

    [Fact]
    public void A_global_definition_holds_above_where_it_stands()
    {
        var lines = Evaluate("A := b * h", "A =", "b ≡ 300 mm", "h ≡ 2 * b");

        Assert.All(lines, l => Assert.False(l.HasErrors, string.Join("; ", l.Diagnostics.Select(d => d.Message))));
        Assert.Equal(0.18, lines[1].Value!.Value.Magnitude, 12);
        Assert.Equal(2, lines[1].LineNumber);                                   // results stay in the worksheet's order
        Assert.Equal("b", lines[2].Name);
    }

    [Fact]
    public void A_local_definition_below_replaces_a_global_one_from_there()
    {
        var lines = Evaluate("g ≡ 9.81 m/s^2", "a := g", "g := 10 m/s^2", "c := g", "a =", "c =");

        Assert.Equal(9.81, lines[4].Value!.Value.Magnitude, 12);
        Assert.Equal(10, lines[5].Value!.Value.Magnitude, 12);
    }

    [Fact]
    public void Global_functions_and_several_names_work()
    {
        var lines = Evaluate("y := f(3) + p + q", "y =", "f(x) ≡ 2 * x", "[p, q] ≡ [1, 2]");
        Assert.Equal(9, lines[1].Value!.Value.Magnitude, 12);
    }

    [Fact]
    public void Globals_see_only_the_globals_above_them()
    {
        var lines = Evaluate("a := 1", "b ≡ a + 1", "b =");
        Assert.True(lines[1].HasErrors);   // a is not global
    }

    [Fact]
    public void Editing_recalculates_what_depends_on_a_global()
    {
        var sheet = new Sheet(UnitPreferences.Si);
        sheet.Update(["y := 2 * k", "y =", "k ≡ 3"]);
        var results = sheet.Update(["y := 2 * k", "y =", "k ≡ 4"]);
        Assert.Equal(8, results[1].Value!.Value.Magnitude, 12);
    }

    [Fact]
    public void The_editor_writes_equiv()
    {
        Assert.Equal("L≡6m", LatexTranslator.Translate(@"L\equiv 6\,\mathrm{m}").Text!.Replace(" ", ""));
        Assert.True(Parser.ParseStatement("L ≡ 6 m").Node!.Global);
        Assert.False(Parser.ParseStatement("L := 6 m").Node!.Global);
        Assert.Null(Parser.ParseStatement("2 ≡ 3").Node);
    }
}
