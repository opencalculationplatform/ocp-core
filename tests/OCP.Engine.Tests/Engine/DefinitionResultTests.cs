using OCP.Core.Diagnostics;
using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Reports;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>A definition ending in '=' (<c>a := 12 mm*3 =</c>) defines the name and shows its value.</summary>
public class DefinitionResultTests
{
    private static Region Math(double y, string latex) => new(RegionId.New(), RegionKind.Math, 40, y, latex);

    [Theory]
    [InlineData("a := 12 mm*3 =", true, null)]
    [InlineData("a := 12 mm*3 = cm", true, "cm")]
    [InlineData("a := 12 mm*3", false, null)]
    public void Parses_a_trailing_equals_and_unit(string text, bool shows, string? unit)
    {
        var definition = Assert.IsType<Definition>(Parser.ParseStatement(text).Node);

        Assert.Equal("a", definition.Name);
        Assert.Equal(shows, definition.ShowsValue);
        Assert.Equal(unit, definition.DisplayUnit?.Unit.Symbol);
    }

    [Fact]
    public void Shows_the_value_and_still_defines_the_name()
    {
        var lines = SheetEvaluator.Evaluate(["a := 12 mm*3 =", "b := 12 mm*3", "a*2 ="], UnitPreferences.Structural);

        Assert.True(lines[0].ShowsValue);
        Assert.Equal(@"36\,\mathrm{mm}", ResultFormatting.ToLatex(lines[0], new NumberFormat(4)));
        Assert.Null(ResultFormatting.ToLatex(lines[1], new NumberFormat(4)));   // no '=': nothing shown
        Assert.Equal(72, lines[2].DisplayMagnitude!.Value, 9);
    }

    [Fact]
    public void Shows_the_value_in_the_unit_asked_for()
    {
        var line = SheetEvaluator.Evaluate(["a := 12 mm*3 = cm"])[0];

        Assert.Equal("cm", line.DisplayUnit!.Symbol);
        Assert.Equal(3.6, line.DisplayMagnitude!.Value, 9);
    }

    [Fact]
    public void A_unit_that_does_not_fit_is_a_warning_the_result_shows_in_its_own_and_the_name_is_defined()
    {
        var lines = SheetEvaluator.Evaluate(["a := 12 mm*3 = kN", "a ="]);

        Assert.Contains(lines[0].Diagnostics, d => d is { Code: DiagnosticCode.DisplayUnitMismatch, IsError: false });
        Assert.DoesNotContain("kN", ResultFormatting.ToLatex(lines[0], new NumberFormat(4)));
        Assert.Empty(lines[1].Diagnostics);
        Assert.Equal(0.036, lines[1].Value!.Value.Magnitude, 12);
    }

    [Fact]
    public void Works_from_the_formula_editor_and_in_reports()
    {
        // What the editor produces for "a := 12 mm · 3 =".
        var region = Math(0, @"a\coloneq12\,\mathrm{mm}\cdot3=");
        var document = new WorksheetDocument([region]);
        var calculator = new DocumentCalculator(UnitPreferences.Structural);
        var results = calculator.Update(document);

        Assert.Empty(results[region.Id].Diagnostics);
        Assert.True(results[region.Id].Line!.ShowsValue);

        var item = ReportBuilder.Build(document, results, new DateOnly(2026, 10, 30)).Rows.Single().Items.Single();
        Assert.Equal(@"36\,\mathrm{mm}", item.ResultLatex);
    }
}
