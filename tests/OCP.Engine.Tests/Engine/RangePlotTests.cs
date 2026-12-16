using OCP.Core.Documents;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Plots over range variables, as Mathcad's: a function at the range's points, and data from formulas using one.</summary>
public class RangePlotTests
{
    private static RegionResult Calculate(PlotData plot, params string[] above)
    {
        var regions = above.Select((latex, i) => new Region(RegionId.New(), RegionKind.Math, 40, 40 * i, latex)).ToList();
        var region = new Region(RegionId.New(), RegionKind.Plot, 40, 40 * above.Length + 40, string.Empty) { Plot = plot };
        return new DocumentCalculator(UnitSettings.Preferences(DocumentSettings.Default)).Update(new WorksheetDocument([.. regions, region]))[region.Id];
    }

    private static readonly string[] Beam = [@"w\coloneq 10\,\frac{\mathrm{kN}}{\mathrm{m}}", @"L\coloneq 6\,\mathrm{m}", @"x\coloneq 0\,\mathrm{m},1.5\,\mathrm{m}..L"];

    [Fact]
    public void A_function_plot_with_no_range_uses_the_range_variable_s_points()
    {
        var plot = new PlotData(PlotMode.Function, "x", string.Empty, string.Empty, 101, string.Empty, [new PlotSeries(@"\frac{w\cdot x\cdot\left(L-x\right)}{2}", "M")]);
        var result = Calculate(plot, Beam);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal([0, 1500, 3000, 4500, 6000], result.Plot!.Lines[0].X);         // the range's 5 points (in mm), not 101 samples
        Assert.Equal([0, 33.75, 45, 33.75, 0], result.Plot.Lines[0].Y.Select(v => Math.Round(v, 9)));   // kN·m
    }

    [Fact]
    public void A_data_plot_of_a_formula_using_a_range_is_calculated_for_each_value()
    {
        var plot = new PlotData(PlotMode.Data, "x", string.Empty, string.Empty, 101, "x", [new PlotSeries(@"\frac{w\cdot x\cdot\left(L-x\right)}{2}", "M")]);
        var result = Calculate(plot, Beam);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(5, result.Plot!.Lines[0].Y.Count);
        Assert.Equal(45, result.Plot.Lines[0].Y[2], 9);
    }

    [Fact]
    public void Without_a_range_or_a_range_variable_the_plot_says_what_to_do()
    {
        var plot = new PlotData(PlotMode.Function, "t", string.Empty, string.Empty, 101, string.Empty, [new PlotSeries("t^2", "y")]);
        var result = Calculate(plot);

        Assert.True(result.HasErrors);
        Assert.Contains("range variable", result.Diagnostics[0].Message);
    }

    [Fact]
    public void A_given_range_still_samples_as_before()
    {
        var plot = new PlotData(PlotMode.Function, "x", "0", "L", 61, string.Empty, [new PlotSeries(@"\frac{w\cdot x\cdot\left(L-x\right)}{2}", "M")]);
        Assert.Equal(61, Calculate(plot, Beam).Plot!.Lines[0].X.Count);
    }
}
