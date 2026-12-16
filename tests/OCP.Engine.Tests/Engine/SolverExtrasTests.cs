using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>A solver's sweep over an input, the check of its equations at the solution, and its sensitivity to its inputs.</summary>
public class SolverExtrasTests
{
    // The span L where w·L²/8 = M, from L = 1 m: L = √(8M/w).
    private static readonly SolverData Span = SolverData.Default with { Equation = @"\frac{w\cdot L^{2}}{8}=M", Variable = "L", Guess = "1 m" };

    private static OCP.Engine.Solving.SolverReport Solve(SolverData data) =>
        SheetEvaluator.Evaluate(["w := 10 kN/m", "M := 45 kN*m", Sheet.SolverLine(data)], UnitPreferences.Si)[^1].Solver!;

    [Fact]
    public void Each_equation_is_shown_holding_at_the_solution()
    {
        var report = Solve(Span);

        Assert.True(report.Solved);
        var check = report.EquationChecks.Single();
        Assert.True(check.Satisfied);
        Assert.Equal(45e3, check.Left.Magnitude, 4);
        Assert.Equal(45e3, check.Right.Magnitude, 4);
    }

    // x³ − 2x − 5 = 0 leaves about 10⁻¹⁴ at its root, against 0 on the right: it holds (it was
    // shown "does not hold", the leftover being all of the larger side).
    [Fact]
    public void An_equation_equal_to_zero_holds_at_its_root()
    {
        var cubic = SolverData.Default with { Equation = @"x^3-2\cdot x-5=0", Variable = "x", Guess = "2", Mode = SolverMode.Numerical };
        var report = SheetEvaluator.Evaluate([Sheet.SolverLine(cubic)], UnitPreferences.Si)[^1].Solver!;

        Assert.True(report.Solved);
        Assert.Equal(2.0945514815, report.Roots[0].Magnitude, 8);
        Assert.True(report.EquationChecks.Single().Satisfied);
    }

    [Fact]
    public void A_sweep_solves_again_over_a_range_of_an_input()
    {
        var report = Solve(Span with { SweepName = "M", SweepFrom = "20 kN*m", SweepTo = "80 kN*m", SweepSteps = 3 });

        var sweep = report.Sweep!;
        Assert.Equal("M", sweep.Name);
        Assert.Equal([20e3, 40e3, 60e3, 80e3], sweep.Values.Select(v => v.Magnitude));
        Assert.Equal(["L"], sweep.Columns);
        Assert.Equal(Math.Sqrt(8 * 60e3 / 10e3), sweep.Results[2]![0].Magnitude, 8);
        Assert.Equal(6, report.Roots[0].Magnitude, 8);                     // the solution itself is unchanged

        var view = SolverFormatting.Format(Span with { SweepName = "M", SweepFrom = "20 kN*m", SweepTo = "80 kN*m", SweepSteps = 3 }, report, UnitPreferences.Si, new NumberFormat(4));
        Assert.Equal(4, view.Sweep!.Rows.Count);
        Assert.Equal(2, view.Sweep.Heads.Count);

        var wrong = Solve(Span with { SweepName = "M", SweepFrom = "1 m", SweepTo = "2 m" });
        Assert.Null(wrong.Sweep);
        Assert.Contains("the sweep's values are in m", wrong.SweepProblem);
    }

    [Fact]
    public void Sensitivity_gives_the_change_for_one_percent_more_of_each_input()
    {
        // L = √(8M/w): 1 % more M gives about +0.5 %, 1 % more w about −0.5 %.
        var report = Solve(Span with { Sensitivity = true });

        var byInput = report.Sensitivities.ToDictionary(s => s.Input, s => s.Changes.Single()!.Value);
        Assert.Equal(["M", "w"], byInput.Keys.Order());
        Assert.Equal(100 * (Math.Sqrt(1.01) - 1), byInput["M"], 6);
        Assert.Equal(100 * (Math.Sqrt(1 / 1.01) - 1), byInput["w"], 6);

        // The page's bars carry the same numbers, with the answer each one is about.
        var bars = SolverFormatting.Format(Span with { Sensitivity = true }, report, UnitPreferences.Si, new NumberFormat(4)).SensitivityBars;
        Assert.Equal(["M", "w"], bars.Select(b => b.Input).Order());
        Assert.All(bars, b => Assert.Equal(["L"], b.Answers));
        Assert.Equal(byInput["M"], bars.Single(b => b.Input == "M").Changes.Single()!.Value, 12);
    }

    [Fact]
    public void The_settings_are_saved_read_and_checked()
    {
        var data = Span with { SweepName = "M", SweepFrom = "20 kN*m", SweepTo = "80 kN*m", SweepSteps = 6, Sensitivity = true };
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([new Region(RegionId.New(), RegionKind.Solver, 0, 0, string.Empty) { Solver = data }]), memory);
        memory.Position = 0;
        Assert.Equal(data, WorksheetFile.Load(memory).Document.Regions.Single().Solver);

        Assert.NotNull((Span with { SweepName = "L", SweepFrom = "1", SweepTo = "2" }).Validate());   // the unknown itself
        Assert.NotNull((Span with { SweepName = "M", SweepFrom = "1" }).Validate());                  // no last value
        Assert.NotNull((Span with { SweepName = "M", SweepFrom = "1", SweepTo = "2", SweepSteps = 0 }).Validate());
    }
}
