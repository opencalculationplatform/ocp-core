using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Bar and polar plots, shaded areas, envelopes, numbered data and points from vectors.</summary>
public class PlotKindsTests
{
    private static RegionResult Calculate(PlotData plot, params string[] above)
    {
        var regions = above.Select((latex, i) => new Region(RegionId.New(), RegionKind.Math, 40, 40 * i, latex)).ToList();
        var region = new Region(RegionId.New(), RegionKind.Plot, 40, 40 * above.Length + 40, string.Empty) { Plot = plot };
        return new DocumentCalculator(UnitSettings.Preferences(DocumentSettings.Default)).Update(new WorksheetDocument([.. regions, region]))[region.Id];
    }

    private static readonly PlotData Bars = new PlotData(PlotMode.Data, "x", "0", "1", 101, string.Empty, [new PlotSeries("U", "ULS"), new PlotSeries(@"U_{2}", "SLS")])
    {
        Style = PlotStyle.Bars,
        Options = new PlotOptions(References: [new PlotReference(false, "1", "U = 1")]) { Categories = "G, Q, W, S", BarLabels = true, HorizontalBars = true },
    };

    [Fact]
    public void Data_without_x_values_is_numbered_for_bars()
    {
        var result = Calculate(Bars, @"U\coloneq\begin{bmatrix}0.45\\0.82\\1.05\\0.6\end{bmatrix}", @"U_{2}\coloneq\begin{bmatrix}0.3\\0.7\\0.9\\0.4\end{bmatrix}");

        Assert.Empty(result.Diagnostics);
        Assert.Equal([1, 2, 3, 4], result.Plot!.Lines[0].X);
        Assert.Equal([0.45, 0.82, 1.05, 0.6], result.Plot.Lines[0].Y);
        Assert.Equal(1, result.Plot.References.Single().Value);
    }

    [Fact]
    public void Marked_points_may_be_vectors_of_points()
    {
        var plot = new PlotData(PlotMode.Function, "x", "0", "6 m", 7, string.Empty, [new PlotSeries(@"10\,\mathrm{kN}\cdot x")])
        {
            Options = new PlotOptions(Points: [new PlotPoint(@"\begin{bmatrix}1\,\mathrm{m}\\2\,\mathrm{m}\\3\,\mathrm{m}\end{bmatrix}", @"\begin{bmatrix}5\,\mathrm{kN}\cdot\mathrm{m}\\15\,\mathrm{kN}\cdot\mathrm{m}\\25\,\mathrm{kN}\cdot\mathrm{m}\end{bmatrix}", "combinations")]),
        };

        var result = Calculate(plot);
        Assert.True(result.Diagnostics.Count == 0, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        var points = result.Plot!.Points;

        Assert.Equal(3, points.Count);
        Assert.Equal([1000, 2000, 3000], points.Select(p => System.Math.Round(p.X, 6)));   // mm
        Assert.Equal([5, 15, 25], points.Select(p => System.Math.Round(p.Y, 6)));        // kN·m
        Assert.Equal(["combinations", null, null], points.Select(p => p.Label));          // labelled once
    }

    [Fact]
    public void Bar_polar_fills_and_envelope_are_saved_and_read_back()
    {
        var chart = new PlotData(PlotMode.Function, "x", "0", "1", 11, string.Empty,
            [new PlotSeries("x", "a") { Style = new PlotSeriesStyle(Fill: true) }, new PlotSeries("x^2", "b")])
        {
            Options = new PlotOptions() { Fills = [new PlotFill(0, 1, "between")], Envelope = true },
        };
        var polar = new PlotData(PlotMode.Function, "t", "0", "6", 11, string.Empty, [new PlotSeries("1+t")]) { Style = PlotStyle.Polar };
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([
            new Region(RegionId.New(), RegionKind.Plot, 0, 0, string.Empty) { Plot = Bars },
            new Region(RegionId.New(), RegionKind.Plot, 0, 300, string.Empty) { Plot = chart },
            new Region(RegionId.New(), RegionKind.Plot, 0, 600, string.Empty) { Plot = polar },
        ]), memory);
        memory.Position = 0;

        var plots = WorksheetFile.Load(memory).Document.Regions.Select(r => r.Plot!).ToList();
        Assert.Equal([Bars, chart, polar], plots);
        Assert.Equal((PlotStyle.Bars, "G, Q, W, S", true, true), (plots[0].Style, plots[0].Options!.Categories, plots[0].Options!.HorizontalBars, plots[0].Options!.BarLabels));
        Assert.Equal(new PlotFill(0, 1, "between"), plots[1].Options!.Fills!.Single());
        Assert.True(plots[1].Options!.Envelope);
        Assert.True(plots[1].Series[0].Style!.Fill);
        Assert.Equal(PlotStyle.Polar, plots[2].Style);
        Assert.True(plots[2].NeedsPicture && plots[0].NeedsPicture);
    }

    [Fact]
    public void The_page_sends_bars_and_a_shaded_area_must_be_between_series_it_has()
    {
        const string head = """{"type":"plot","doc":"d","baseRevision":0,"id":"0f8fad5bd9cb469fa165708167e9c2f1","plot":{"mode":"data","variable":"x","from":"0","to":"1","samples":11,"xData":"",""";
        var bars = head + """ "series":[{"expression":"U"},{"expression":"V"}],"style":"bars","options":{"categories":"G, Q","barLabels":true,"fills":[{"series":0,"to":1}]}}}""";

        Assert.True(EditMessages.TryParse(bars, out var message, out var error), error);
        var plot = Assert.IsType<PlotIntent>(message!.Intent).Plot;
        Assert.Equal((PlotStyle.Bars, "G, Q"), (plot.Style, plot.Options!.Categories));

        Assert.False(EditMessages.TryParse(bars.Replace("\"to\":1", "\"to\":5", StringComparison.Ordinal), out _, out _));       // no series 6
        Assert.False(EditMessages.TryParse(bars.Replace("\"to\":1", "\"to\":0", StringComparison.Ordinal), out _, out _));       // a series and itself
        Assert.False(EditMessages.TryParse(bars.Replace("\"bars\"", "\"pie\"", StringComparison.Ordinal), out _, out _));        // no such kind
    }
}
