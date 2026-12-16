using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Plots' parametric curves, series styles, axes, reference lines, marked points and second y axis.</summary>
public class RichPlotTests
{
    private static Region Math(double y, string latex) => new(RegionId.New(), RegionKind.Math, 40, y, latex);

    private static RegionResult Calculate(PlotData plot, params string[] above)
    {
        var regions = above.Select((latex, i) => Math(40 * i, latex)).ToList();
        var region = new Region(RegionId.New(), RegionKind.Plot, 40, 40 * above.Length + 40, string.Empty) { Plot = plot };
        return new DocumentCalculator(UnitSettings.Preferences(DocumentSettings.Default)).Update(new WorksheetDocument([.. regions, region]))[region.Id];
    }

    private static PlotData Function(params PlotSeries[] series) =>
        new(PlotMode.Function, "x", "0", "6 m", 7, string.Empty, series);

    [Fact]
    public void A_parametric_curve_takes_x_and_y_from_its_formulas()
    {
        // A circle of radius 2 m, t from 0 to 2π in 5 points.
        var plot = new PlotData(PlotMode.Parametric, "t", "0", @"2\cdot\pi", 5, string.Empty,
            [new PlotSeries(@"2\,\mathrm{m}\cdot\sin\left(t\right)") { X = @"2\,\mathrm{m}\cdot\cos\left(t\right)" }]);

        var result = Calculate(plot);

        Assert.Empty(result.Diagnostics);
        var line = result.Plot!.Lines.Single();
        Assert.Equal([2000, 0, -2000, 0, 2000], line.X.Select(v => System.Math.Round(v, 6)));   // mm, the worksheet's unit
        Assert.Equal([0, 2000, 0, -2000, 0], line.Y.Select(v => System.Math.Round(v, 6)));
    }

    [Fact]
    public void The_axes_take_the_users_units_limits_and_step()
    {
        var plot = Function(new PlotSeries(@"10\,\mathrm{kN}\cdot x")) with
        {
            Options = new PlotOptions(X: new PlotAxis("0", "L", "1 m", "m"), Y: new PlotAxis(Max: @"100\,\mathrm{kN}\cdot\mathrm{m}", Unit: "kN*m")),
        };

        var result = Calculate(plot, @"L\coloneq 6\,\mathrm{m}").Plot!;

        Assert.Equal("m", result.XUnit.Symbol);
        Assert.Equal(6, result.Lines.Single().X[^1], 9);
        Assert.Equal(60, result.Lines.Single().Y[^1], 9);                 // kN·m
        Assert.Equal(new PlotAxisRange(0, 6, 1), result.XAxis);
        Assert.Equal(100, result.YAxis!.Max!.Value, 9);
    }

    [Fact]
    public void A_series_on_the_right_axis_keeps_its_own_unit()
    {
        var plot = Function(
            new PlotSeries(@"10\,\mathrm{kN}\cdot x"),
            new PlotSeries(@"\frac{x^{2}}{1000}") { Style = new PlotSeriesStyle(RightAxis: true, Dash: PlotDash.Dashed) }) with
        {
            Options = new PlotOptions(References: [new PlotReference(false, @"45\,\mathrm{kN}\cdot\mathrm{m}", "M_Rd"), new PlotReference(true, @"3\,\mathrm{m}"),
                new PlotReference(false, @"0.01\,\mathrm{m}^{2}", RightAxis: true)],
                Points: [new PlotPoint(@"2\,\mathrm{m}", @"20\,\mathrm{kN}\cdot\mathrm{m}", "design point"), new PlotPoint(@"4\,\mathrm{m}", @"0.016\,\mathrm{m}^{2}")]),
        };

        var result = Calculate(plot);

        Assert.Empty(result.Diagnostics);
        var p = result.Plot!;
        Assert.Equal([false, true], p.Lines.Select(l => l.RightAxis));
        Assert.Equal("kN*m", p.YUnit.Symbol);
        Assert.NotNull(p.Y2Unit);
        Assert.Equal([45, 3000], p.References.Take(2).Select(r => System.Math.Round(r.Value, 9)));   // kN·m, and mm along x
        Assert.True(p.References[2].RightAxis);
        Assert.Equal(("design point", false), (p.Points[0].Label, p.Points[0].RightAxis));
        Assert.True(p.Points[1].RightAxis);                                // its unit is the right axis's
    }

    [Fact]
    public void Units_that_fit_no_axis_are_reported()
    {
        var mixed = Function(new PlotSeries(@"10\,\mathrm{kN}\cdot x"), new PlotSeries("x"));
        Assert.Contains("right axis", Calculate(mixed).Diagnostics.Single().Message);

        var wrongUnit = Function(new PlotSeries("x")) with { Options = new PlotOptions(X: new PlotAxis(Unit: "kN")) };
        Assert.Contains("cannot be shown in kN", Calculate(wrongUnit).Diagnostics.Single().Message);

        var wrongLine = Function(new PlotSeries("x")) with { Options = new PlotOptions(References: [new PlotReference(false, @"5\,\mathrm{kN}")]) };
        Assert.Contains("Reference line 1", Calculate(wrongLine).Diagnostics.Single().Message);

        var badLog = Function(new PlotSeries("x")) with { Options = new PlotOptions(Y: new PlotAxis(Min: "0", Log: true)) };
        Assert.Contains("logarithmic", Calculate(badLog).Diagnostics.Single().Message);
    }

    private static readonly PlotData Rich = new PlotData(PlotMode.Parametric, "t", "0", "1", 11, string.Empty,
        [new PlotSeries("t^2", "curve") { X = "t", Style = new PlotSeriesStyle(PlotTrace.LinePoints, PlotDash.Dotted, "#123abc", 2.5, PlotMarker.Square, true, true) }])
    {
        Options = new PlotOptions(new PlotAxis("0", "1", "0.25", null, true), new PlotAxis(Unit: "1"), null, "area",
            [new PlotReference(true, "0.5", "half")], [new PlotPoint("0.5", "0.25", "P")], PlotLegend.BottomRight),
    };

    [Fact]
    public void Everything_is_saved_and_read_back()
    {
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([new Region(RegionId.New(), RegionKind.Plot, 0, 0, string.Empty) { Plot = Rich }]), memory);
        memory.Position = 0;

        var plot = WorksheetFile.Load(memory).Document.Regions.Single().Plot!;
        Assert.Equal(Rich, plot);
        Assert.Equal(PlotMode.Parametric, plot.Mode);
        Assert.Equal("t", plot.Series[0].X);
        Assert.Equal(Rich.Series[0].Style, plot.Series[0].Style);
        Assert.Equal(PlotLegend.BottomRight, plot.Options!.Legend);
        Assert.True(plot.Options.X!.Log);
    }

    [Fact]
    public void The_page_sends_them_and_a_bad_one_is_refused()
    {
        const string head = """{"type":"plot","doc":"d","baseRevision":0,"id":"0f8fad5bd9cb469fa165708167e9c2f1","plot":{"mode":"parametric","variable":"t","from":"0","to":"1","samples":11,"xData":"",""";
        var ok = head + """ "series":[{"expression":"t^2","x":"t","style":{"trace":"linePoints","color":"#123abc","rightAxis":true}}],"options":{"x":{"log":true,"min":"0.1"},"references":[{"vertical":true,"value":"0.5"}],"legend":"none"}}}""";

        Assert.True(EditMessages.TryParse(ok, out var message, out var error), error);
        var plot = Assert.IsType<PlotIntent>(message!.Intent).Plot;
        Assert.Equal((PlotTrace.LinePoints, "#123abc", true), (plot.Series[0].Style!.Trace, plot.Series[0].Style!.Color, plot.Series[0].Style!.RightAxis));
        Assert.Equal((true, PlotLegend.None), (plot.Options!.X!.Log, plot.Options.Legend));

        Assert.False(EditMessages.TryParse(ok.Replace("#123abc", "red", StringComparison.Ordinal), out _, out _));               // a colour is #RRGGBB
        Assert.False(EditMessages.TryParse(ok.Replace("\"linePoints\"", "\"spline\"", StringComparison.Ordinal), out _, out _));   // no such trace
        Assert.False(EditMessages.TryParse(ok.Replace(",\"x\":\"t\"", "", StringComparison.Ordinal), out _, out _));               // a curve needs its x
    }

    [Fact]
    public void What_the_plot_editor_sends_is_read()
    {
        // As sent by the page's plot editor (worksheet.js plotForm), the legend moved to the top right.
        const string sent = """{"type":"plot","doc":"d1","baseRevision":1,"id":"a7e06ea621924d2da24e0a7f504381ce","plot":{"mode":"function","variable":"x","from":"0","to":"L","samples":61,"xData":"","series":[{"expression":"\\frac{w\\cdot x\\cdot\\left(L-x\\right)}{2}","label":"M","style":{"markExtremes":true}},{"expression":"w\\cdot\\left(\\frac{L}{2}-x\\right)","label":"V","style":{"dash":"dashed","rightAxis":true}}],"title":"Moment and shear","xLabel":null,"yLabel":null,"style":"chart","positiveBelow":false,"options":{"x":{"unit":"m"},"y2Label":"V (kN)","references":[{"vertical":false,"value":"40\\,\\mathrm{kN}\\cdot\\mathrm{m}","label":"M_Rd = 40 kN·m"}],"points":[{"x":"2\\,\\mathrm{m}","y":"40\\,\\mathrm{kN}\\cdot\\mathrm{m}","label":"design point"}],"legend":"topRight"}}}""";

        Assert.True(EditMessages.TryParse(sent, out var message, out var error), error);
        var plot = Assert.IsType<PlotIntent>(message!.Intent).Plot;
        Assert.True(plot.Series[0].Style!.MarkExtremes);
        Assert.Equal((PlotDash.Dashed, true), (plot.Series[1].Style!.Dash, plot.Series[1].Style!.RightAxis));
        Assert.Equal(("m", "V (kN)", PlotLegend.TopRight), (plot.Options!.X!.Unit, plot.Options.Y2Label, plot.Options.Legend));
        Assert.Equal("design point", plot.Options.Points!.Single().Label);

        var drawn = Calculate(plot, @"L\coloneq 6\,\mathrm{m}", @"w\coloneq 10\frac{kN}{m}");
        Assert.Empty(drawn.Diagnostics);
        Assert.Equal(45, drawn.Plot!.Lines[0].Y.Max(), 6);
        Assert.True(drawn.Plot.Lines[1].RightAxis);
    }

    [Fact]
    public void A_plot_is_resized_and_what_is_below_moves_down_as_it_grows()
    {
        var plot = new Region(RegionId.New(), RegionKind.Plot, 0, 0, string.Empty) { Plot = Function(new PlotSeries("x")) };
        var below = new Region(RegionId.New(), RegionKind.Math, 0, 320, "a");
        var editor = new WorksheetEditor(new WorksheetDocument([plot, below]));

        Assert.True(editor.ResizeShown(plot.Id, 580, 360));                     // from its default 270

        Assert.Equal((580.0, 360.0), (editor.Document.Regions[0].Width!.Value, editor.Document.Regions[0].Height!.Value));
        Assert.Equal(410, editor.Document.Regions.Single(r => r.Id == below.Id).Y);
        Assert.True(editor.Undo());
        Assert.Null(editor.Document.Regions[0].Width);
    }

    [Fact]
    public void Word_draws_a_rich_chart_as_a_picture_and_a_plain_one_as_a_chart()
    {
        Assert.True(Rich.NeedsPicture);
        Assert.False(Function(new PlotSeries("x")).NeedsPicture);
        Assert.True((Function(new PlotSeries("x")) with { Options = new PlotOptions(Legend: PlotLegend.None) }).NeedsPicture);
        Assert.False((Function(new PlotSeries("x")) with { Options = new PlotOptions() }).NeedsPicture);
    }
}
