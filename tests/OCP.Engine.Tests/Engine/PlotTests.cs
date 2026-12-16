using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Plot regions: evaluation in place, units, updates, errors and persistence.</summary>
public class PlotTests
{
    private static Region Math(double y, string latex) => new(RegionId.New(), RegionKind.Math, 40, y, latex);

    private static Region Plot(double y, PlotData plot) => new(RegionId.New(), RegionKind.Plot, 40, y, string.Empty) { Plot = plot };

    private static PlotData Function(string variable, string from, string to, int samples, params string[] series) =>
        new(PlotMode.Function, variable, from, to, samples, string.Empty, series.Select(s => new PlotSeries(s)).ToList());

    [Fact]
    public void Samples_a_function_across_its_range()
    {
        var plot = Plot(0, Function("x", "0", "2", 5, "x^2"));

        var result = new DocumentCalculator().Update(new WorksheetDocument([plot]))[plot.Id];

        Assert.Empty(result.Diagnostics);
        var line = result.Plot!.Lines.Single();
        Assert.Equal([0, 0.5, 1, 1.5, 2], line.X);
        Assert.Equal([0, 0.25, 1, 2.25, 4], line.Y);
        Assert.Equal("x^2", line.Label);
    }

    [Fact]
    public void A_series_with_no_label_has_a_legend_of_plain_text()
    {
        var plot = Plot(0, Function("x", "1", "2", 3, @"\frac{1}{x}"));

        var line = new DocumentCalculator().Update(new WorksheetDocument([plot]))[plot.Id].Plot!.Lines.Single();

        Assert.DoesNotContain(@"\frac", line.Label);
    }

    [Fact]
    public void Uses_the_definitions_above_it_and_not_below()
    {
        var w = Math(0, @"w\coloneq25\frac{kN}{m}");
        var length = Math(40, @"L\coloneq6m");
        var moment = Math(80, @"M\left(x\right)\coloneq\frac{w\cdot x\cdot\left(L-x\right)}{2}");
        var plot = Plot(120, Function("x", "0 m", "L", 3, @"M\left(x\right)"));
        var later = Math(400, @"L\coloneq10m");

        var result = new DocumentCalculator(UnitPreferences.Structural).Update(new WorksheetDocument([w, length, moment, plot, later]))[plot.Id];

        Assert.Empty(result.Diagnostics);
        var line = result.Plot!.Lines.Single();
        Assert.Equal([0, 3000, 6000], line.X);           // in mm (the Structural preset): L is still 6 m here
        Assert.Equal(112.5, line.Y[1], 9);               // M(3 m) in kN·m
        Assert.Equal("mm", result.Plot.XUnit.Symbol);
        Assert.Equal("kN*m", result.Plot.YUnit.Symbol);
    }

    [Fact]
    public void Updates_when_an_input_changes_and_follows_the_display_units()
    {
        var a = Math(0, @"a\coloneq2");
        var plot = Plot(40, Function("x", "0", "1", 2, "a*x"));
        var calculator = new DocumentCalculator();

        Assert.Equal(2, calculator.Update(new WorksheetDocument([a, plot]))[plot.Id].Plot!.Lines[0].Y[1]);
        var changed = a with { Content = @"a\coloneq5" };
        Assert.Equal(5, calculator.Update(new WorksheetDocument([changed, plot]))[plot.Id].Plot!.Lines[0].Y[1]);

        var lengths = Plot(0, Function("x", "0 m", "2 m", 2, "x"));
        calculator.Update(new WorksheetDocument([lengths]));
        calculator.Preferences = UnitPreferences.Si;
        var si = calculator.Results[lengths.Id].Plot!;
        calculator.Preferences = UnitPreferences.Structural;
        var structural = calculator.Results[lengths.Id].Plot!;
        Assert.Equal(si.XUnit.Scale * si.Lines[0].X[1], structural.XUnit.Scale * structural.Lines[0].X[1], 12);
    }

    [Fact]
    public void Leaves_gaps_where_a_point_cannot_be_evaluated()
    {
        var plot = Plot(0, Function("x", "-1", "1", 3, "1/x"));

        var result = new DocumentCalculator().Update(new WorksheetDocument([plot]))[plot.Id];

        Assert.Empty(result.Diagnostics);
        Assert.True(double.IsNaN(result.Plot!.Lines[0].Y[1]));
        Assert.Equal(1, result.Plot.SkippedPoints);
    }

    [Fact]
    public void Plots_several_series_and_data()
    {
        var two = Plot(0, Function("t", "0", "1", 2, @"\sin\left(t\right)", "t"));
        var table = new Region(RegionId.New(), RegionKind.Table, 40, 100, string.Empty)
        {
            Table = new TableData("d", true, [["x", "F"], ["0 m", "1 kN"], ["1 m", "3 kN"], ["2 m", "2 kN"]]),
        };
        var xs = Math(200, @"X\coloneq\begin{bmatrix}0m\\1m\\2m\end{bmatrix}");
        var fs = Math(240, @"F\coloneq\begin{bmatrix}1kN\\3kN\\2kN\end{bmatrix}");
        var data = Plot(300, new PlotData(PlotMode.Data, string.Empty, string.Empty, string.Empty, 2, "X", [new PlotSeries("F", "Load")]));

        var results = new DocumentCalculator(UnitPreferences.Structural).Update(new WorksheetDocument([two, table, xs, fs, data]));

        Assert.Equal(2, results[two.Id].Plot!.Lines.Count);
        var load = results[data.Id].Plot!.Lines.Single();
        Assert.Equal("Load", load.Label);
        Assert.Equal([0.0, 1000, 2000], load.X);   // mm
        Assert.Equal([1.0, 3, 2], load.Y);
    }

    [Theory]
    [InlineData("x", "0", "1", "y", "'y' is not defined")]
    [InlineData("x", "0 m", "1 s", "x", "compatible units")]
    [InlineData("x", "1", "1", "x", "empty")]
    [InlineData("x", "0", "1", "", "empty")]
    [InlineData("x", "0", "1", @"\infty", "does not support")]
    [InlineData("x", "0", "1", "[x, x]", "matrix")]
    public void Explains_plots_that_cannot_be_drawn(string variable, string from, string to, string series, string fragment)
    {
        var plot = Plot(0, Function(variable, from, to, 3, series));

        var result = new DocumentCalculator().Update(new WorksheetDocument([plot]))[plot.Id];

        Assert.Null(result.Plot);
        Assert.Contains(fragment, result.Diagnostics.Single().Message);
    }

    [Fact]
    public void Series_on_one_axis_need_compatible_units()
    {
        var plot = Plot(0, Function("x", "0", "1", 3, "x * 1 m", "x * 1 s"));

        Assert.Contains("compatible units", new DocumentCalculator().Update(new WorksheetDocument([plot]))[plot.Id].Diagnostics.Single().Message);
    }

    [Fact]
    public void Round_trips_and_is_edited_as_undo_steps()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());
        var id = RegionId.New();
        editor.Insert(id, RegionKind.Plot, 40, 40, string.Empty, plot: PlotData.Default);
        var edited = PlotData.Default with { Series = [new PlotSeries("x^3", "cube")], Title = "Cubic", XLabel = "x", YLabel = "y", Samples = 51 };
        Assert.True(editor.SetPlot(id, edited));

        using var stream = new MemoryStream();
        WorksheetFile.Save(editor.Document, stream);
        stream.Position = 0;
        Assert.Equal(edited, WorksheetFile.Load(stream).Document.Regions.Single().Plot);

        editor.Undo();
        Assert.Equal(PlotData.Default, editor.Document.Regions.Single().Plot);
        Assert.Throws<ArgumentException>(() => editor.SetPlot(id, edited with { Samples = 1 }));
        Assert.Throws<ArgumentException>(() => editor.SetPlot(id, edited with { Variable = "2x" }));
        Assert.Throws<ArgumentException>(() => editor.Insert(RegionId.New(), RegionKind.Plot, 0, 0, string.Empty));
    }

    [Fact]
    public void Plot_messages_are_parsed_and_checked()
    {
        var id = RegionId.New().ToString();
        Assert.True(EditMessages.TryParse($$$"""{"type":"plot","doc":"d","baseRevision":0,"id":"{{{id}}}","plot":{"mode":"function","variable":"x","from":"0","to":"L","samples":51,"series":[{"expression":"x^2","label":"curve"}],"title":"T"}}""", out var message, out var error), error);
        var plot = Assert.IsType<PlotIntent>(message!.Intent).Plot;
        Assert.Equal(("L", 51, "curve", "T"), (plot.To, plot.Samples, plot.Series[0].Label, plot.Title));

        Assert.False(EditMessages.TryParse($$$"""{"type":"plot","doc":"d","baseRevision":0,"id":"{{{id}}}","plot":{"mode":"pie","series":[]}}""", out _, out _));
        Assert.False(EditMessages.TryParse($$$"""{"type":"plot","doc":"d","baseRevision":0,"id":"{{{id}}}","plot":{"variable":"x","from":"0","to":"1","samples":5000,"series":[{"expression":"x"}]}}""", out _, out _));
        Assert.False(EditMessages.TryParse($$$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{{id}}}","kind":"plot","x":0,"y":0,"content":""}""", out _, out _));
    }
}
