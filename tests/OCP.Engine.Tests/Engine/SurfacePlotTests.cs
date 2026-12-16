using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Surface plots z(x, y): the grid, its units, contour and 3D styles, and saving.</summary>
public class SurfacePlotTests
{
    private static RegionResult Calculate(PlotData plot, params string[] above)
    {
        var regions = above.Select((latex, i) => new Region(RegionId.New(), RegionKind.Math, 40, 40 * i, latex)).ToList();
        var region = new Region(RegionId.New(), RegionKind.Plot, 40, 40 * above.Length + 40, string.Empty) { Plot = plot };
        return new DocumentCalculator(UnitSettings.Preferences(DocumentSettings.Default)).Update(new WorksheetDocument([.. regions, region]))[region.Id];
    }

    // σ(x, y) = σ₀·x·y over 0..2 m × 0..1 m on a 3 × 2 grid.
    private static readonly PlotData Stress = new PlotData(PlotMode.Surface, "x", "0", "2 m", 3, string.Empty,
        [new PlotSeries(@"\sigma_{0}\cdot\frac{x}{1\,\mathrm{m}}\cdot\frac{y}{1\,\mathrm{m}}", "σ")])
    {
        Variable2 = "y", From2 = "0", To2 = "1 m", Samples2 = 2, Style = PlotStyle.Contour,
        Options = new PlotOptions(X: new PlotAxis(Unit: "m"), Y: new PlotAxis(Unit: "m")) { Z = new PlotAxis(Max: @"5\,\mathrm{MPa}", Unit: "MPa"), ContourLevels = 8 },
    };

    [Fact]
    public void A_surface_is_evaluated_on_its_grid_in_the_units_asked_for()
    {
        var result = Calculate(Stress, @"\sigma_{0}\coloneq 2\,\mathrm{MPa}");

        Assert.Empty(result.Diagnostics);
        var plot = result.Plot!;
        Assert.Empty(plot.Lines);
        var grid = plot.Grid!;
        Assert.Equal([0, 1, 2], grid.X);
        Assert.Equal([0, 1], grid.Y);
        Assert.Equal([0, 0, 0], grid.Z[0]);
        Assert.Equal([0, 2, 4], grid.Z[1].Select(v => System.Math.Round(v, 9)));   // MPa, at y = 1 m
        Assert.Equal(("m", "m", "MPa"), (plot.XUnit.Symbol, plot.YUnit.Symbol, plot.ZUnit!.Symbol));
        Assert.Equal(5, plot.ZAxis!.Max!.Value, 9);
        Assert.Equal("σ", grid.Label);
    }

    [Fact]
    public void A_point_that_cannot_be_evaluated_is_a_hole_and_a_wrong_surface_is_reported()
    {
        var holes = Stress with { Series = [new PlotSeries(@"\frac{1}{x}")] , Options = null };
        var result = Calculate(holes);
        Assert.Empty(result.Diagnostics);
        Assert.True(double.IsNaN(result.Plot!.Grid!.Z[0][0]));
        Assert.Equal(1, result.Plot.SkippedPoints is > 0 ? 1 : 0);

        var mixed = Stress with { Options = new PlotOptions() { Z = new PlotAxis(Unit: "kN") } };
        Assert.Contains("cannot be shown in kN", Calculate(mixed, @"\sigma_{0}\coloneq 2\,\mathrm{MPa}").Diagnostics.Single().Message);
        Assert.NotNull(Calculate(Stress).Diagnostics.SingleOrDefault());   // σ₀ not defined
    }

    [Fact]
    public void A_surface_needs_its_second_variable()
    {
        Assert.Null(Stress.Validate());
        Assert.NotNull((Stress with { Variable2 = null }).Validate());
        Assert.NotNull((Stress with { Variable2 = "x" }).Validate());          // its own name
        Assert.NotNull((Stress with { To2 = " " }).Validate());
        Assert.NotNull((Stress with { Samples2 = 500 }).Validate());
        Assert.NotNull((Stress with { Options = new PlotOptions() { ContourLevels = 99 } }).Validate());
        Assert.NotNull((Stress with { Options = new PlotOptions() { Elevation = 120 } }).Validate());
    }

    [Fact]
    public void A_surface_is_saved_with_its_view_and_sent_by_the_page()
    {
        var turned = Stress with { Style = PlotStyle.Surface, Options = Stress.Options! with { Azimuth = 60, Elevation = 25 } };
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([new Region(RegionId.New(), RegionKind.Plot, 0, 0, string.Empty) { Plot = turned }]), memory);
        memory.Position = 0;
        var loaded = WorksheetFile.Load(memory).Document.Regions.Single().Plot!;
        Assert.Equal(turned, loaded);
        Assert.Equal(("y", "1 m", 2, PlotStyle.Surface), (loaded.Variable2, loaded.To2, loaded.Samples2, loaded.Style));
        Assert.Equal((60.0, 25.0, 8), (loaded.Options!.Azimuth!.Value, loaded.Options.Elevation!.Value, loaded.Options.ContourLevels));
        Assert.True(loaded.NeedsPicture);

        const string sent = """{"type":"plot","doc":"d","baseRevision":0,"id":"0f8fad5bd9cb469fa165708167e9c2f1","plot":{"mode":"surface","variable":"x","from":"0","to":"2","samples":21,"xData":"","series":[{"expression":"x*y"}],"style":"contour","variable2":"y","from2":"0","to2":"1","samples2":11,"options":{"z":{"max":"2"},"contourLevels":5}}}""";
        Assert.True(EditMessages.TryParse(sent, out var message, out var error), error);
        var plot = Assert.IsType<PlotIntent>(message!.Intent).Plot;
        Assert.Equal((PlotMode.Surface, "y", 11, PlotStyle.Contour, 5), (plot.Mode, plot.Variable2, plot.Samples2, plot.Style, plot.Options!.ContourLevels));
        Assert.False(EditMessages.TryParse(sent.Replace("\"variable2\":\"y\",", "", StringComparison.Ordinal), out _, out _));
    }
}
