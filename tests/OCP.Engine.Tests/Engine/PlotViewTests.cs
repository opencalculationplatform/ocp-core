using OCP.Core.Documents;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>A plot moved or zoomed: functions and surfaces calculated over the axis limits the view set.</summary>
public class PlotViewTests
{
    private static PlotResult Calculate(PlotData plot)
    {
        var region = new Region(RegionId.New(), RegionKind.Plot, 0, 0, string.Empty) { Plot = plot };
        var result = new DocumentCalculator(UnitSettings.Preferences(DocumentSettings.Default)).Update(new WorksheetDocument([region]))[region.Id];
        Assert.Empty(result.Diagnostics);
        return result.Plot!;
    }

    [Fact]
    public void A_function_is_calculated_over_its_x_limits_when_both_are_set()
    {
        var plot = new PlotData(PlotMode.Function, "x", "0", "6 m", 5, string.Empty, [new PlotSeries("x")]);

        Assert.Equal([0, 1500, 3000, 4500, 6000], Calculate(plot).Lines[0].X);   // its range, in mm
        var moved = plot with { Options = new PlotOptions(X: new PlotAxis("4000 mm", "12000 mm")) };
        Assert.Equal([4000, 6000, 8000, 10000, 12000], Calculate(moved).Lines[0].X);   // past where it was drawn
        var oneLimit = plot with { Options = new PlotOptions(X: new PlotAxis(Min: "4000 mm")) };
        Assert.Equal(6000, Calculate(oneLimit).Lines[0].X[^1]);                        // one limit only: its range
    }

    [Fact]
    public void A_surface_is_calculated_over_its_x_and_y_limits()
    {
        var plot = new PlotData(PlotMode.Surface, "x", "0", "1", 3, string.Empty, [new PlotSeries("x+y")])
        {
            Variable2 = "y", From2 = "0", To2 = "1", Samples2 = 2,
            Options = new PlotOptions(X: new PlotAxis("2", "4"), Y: new PlotAxis("10", "20")),
        };

        var grid = Calculate(plot).Grid!;
        Assert.Equal([2, 3, 4], grid.X);
        Assert.Equal([10, 20], grid.Y);
        Assert.Equal([12, 13, 14], grid.Z[0]);
    }
}
