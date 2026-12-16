using OCP.Core.Diagnostics;
using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

public class DocumentCalculatorTests
{
    private static Region Math(double x, double y, string latex) => new(RegionId.New(), RegionKind.Math, x, y, latex);

    [Fact]
    public void Orders_regions_top_to_bottom_then_left_to_right()
    {
        var a = Math(200, 40, "a");
        var b = Math(40, 40, "b");
        var c = Math(40, 20, "c");
        var document = new WorksheetDocument([a, b, c]);

        Assert.Equal([c.Id, b.Id, a.Id], document.InEvaluationOrder().Select(r => r.Id));
    }

    [Fact]
    public void Rejects_duplicate_region_ids()
    {
        var a = Math(0, 0, "a");

        Assert.Throws<ArgumentException>(() => new WorksheetDocument([a, a with { Y = 20 }]));
    }

    [Fact]
    public void Evaluates_the_sample_beam_check_written_in_latex()
    {
        var regions = new[]
        {
            new Region(RegionId.New(), RegionKind.Text, 40, 20, "Simply supported beam"),
            Math(40, 60, @"b\coloneq300mm"),
            Math(240, 60, @"h\coloneq500mm"),
            Math(40, 100, @"L\coloneq6m"),
            Math(240, 100, @"w\coloneq25\frac{kN}{m}"),
            Math(40, 140, @"W_{el}\left(b,h\right)\coloneq\frac{b\cdot h^2}{6}"),
            Math(40, 180, @"M\coloneq\frac{w\cdot L^2}{8}"),
            Math(40, 220, @"M=\mathrm{kN}\cdot\mathrm{m}"),
            Math(40, 260, @"\sigma\coloneq\frac{M}{W_{el}\left(b,h\right)}"),
            Math(40, 300, @"\sigma=\mathrm{MPa}"),
        };
        var calculator = new DocumentCalculator(UnitPreferences.Structural);

        var results = calculator.Update(new WorksheetDocument(regions));

        Assert.DoesNotContain(regions[0].Id, results.Keys);   // text is not evaluated
        Assert.All(results.Values, r => Assert.False(r.HasErrors, string.Join("; ", r.Diagnostics)));
        Assert.Equal(112.5, results[regions[7].Id].Line!.DisplayMagnitude!.Value, precision: 9);
        Assert.Equal(9, results[regions[9].Id].Line!.DisplayMagnitude!.Value, precision: 9);
        Assert.Equal("σ=MPa", results[regions[9].Id].Text);
    }

    [Fact]
    public void A_display_unit_typed_as_a_fraction_is_used()
    {
        var q = Math(40, 40, @"q\coloneq\frac{30kN}{2m}");
        var shown = Math(40, 80, @"q=\frac{kN}{m}");

        var result = new DocumentCalculator().Update(new WorksheetDocument([q, shown]))[shown.Id];

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.Equal(("kN/m", 15.0), (result.Line!.DisplayUnit!.Symbol, result.Line.DisplayMagnitude!.Value));
    }

    [Fact]
    public void Moving_a_definition_below_its_use_makes_the_use_undefined()
    {
        var definition = Math(40, 40, @"a\coloneq2");
        var use = Math(40, 80, "a=");
        var calculator = new DocumentCalculator();
        calculator.Update(new WorksheetDocument([definition, use]));

        var results = calculator.Update(new WorksheetDocument([definition with { Y = 120 }, use]));

        Assert.Equal(DiagnosticCode.UndefinedVariable, Assert.Single(results[use.Id].Diagnostics).Code);
    }

    [Fact]
    public void A_region_with_unsupported_notation_reports_it_and_defines_nothing()
    {
        var bad = Math(40, 40, @"a\coloneq\infty");
        var use = Math(40, 80, "a=");

        var results = new DocumentCalculator().Update(new WorksheetDocument([bad, use]));

        Assert.Equal(DiagnosticCode.UnsupportedNotation, Assert.Single(results[bad.Id].Diagnostics).Code);
        Assert.Null(results[bad.Id].Text);
        Assert.Equal(DiagnosticCode.UndefinedVariable, Assert.Single(results[use.Id].Diagnostics).Code);
    }

    [Fact]
    public void An_empty_region_has_no_result_and_no_error()
    {
        var empty = Math(40, 40, "");

        var result = new DocumentCalculator().Update(new WorksheetDocument([empty]))[empty.Id];

        Assert.Null(result.Line);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Editing_one_region_re_evaluates_only_its_dependants()
    {
        var a = Math(40, 40, @"a\coloneq2");
        var b = Math(40, 80, @"b\coloneq a\cdot3");
        var c = Math(40, 120, @"c\coloneq5");
        var calculator = new DocumentCalculator();
        calculator.Update(new WorksheetDocument([a, b, c]));

        var results = calculator.Update(new WorksheetDocument([a with { Content = @"a\coloneq4" }, b, c]));

        Assert.Equal([1, 2], calculator.LastEvaluatedLines);
        Assert.Equal(12, results[b.Id].Line!.Value!.Value.Magnitude);
    }
}
