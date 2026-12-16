using OCP.Core.Documents;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Reports;
using OCP.Engine.Solving;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Optimization (objective, constraints, bounds, choices) and best fits by least squares.</summary>
public class OptimizationTests
{
    private static SolverData Optimize(string objective, string unknowns, string constraints = "", string guess = "", string lower = "", string upper = "", string choices = "", bool maximize = false) =>
        SolverData.Default with
        {
            Mode = SolverMode.Optimize, Equation = string.Empty, Variable = unknowns, Guess = guess, Lower = lower, Upper = upper,
            Objective = objective, Constraints = constraints, Choices = choices, Maximize = maximize,
        };

    private static IReadOnlyList<LineResult> Run(SolverData data, params string[] lines) =>
        SheetEvaluator.Evaluate([.. lines.TakeWhile(l => l != "|"), Sheet.SolverLine(data), .. lines.SkipWhile(l => l != "|").Skip(1)], UnitPreferences.Si);

    private static SolverReport Solve(SolverData data, params string[] above) =>
        Run(data, [.. above, "|"]).Single(l => l.Solver is not null).Solver!;

    [Fact]
    public void The_smallest_point_on_a_constraint_is_found()
    {
        // x² + y² least with x + y ≥ 2: x = y = 1, on the constraint.
        var report = Solve(Optimize("x^2 + y^2", "x, y", "x + y \\ge 2", "0; 0"));

        Assert.True(report.Solved, report.Message);
        Assert.Equal(1, report.Roots[0].Magnitude, 4);
        Assert.Equal(1, report.Roots[1].Magnitude, 4);
        Assert.Equal(2, report.Objective!.Value.Magnitude, 4);
        Assert.True(report.Checks.Single().Active);
    }

    [Fact]
    public void A_plate_is_made_as_thin_as_its_stress_allows_in_units()
    {
        // σ = F/(b·t) ≤ f_y: t = 100 kN/(100 mm · 250 MPa) = 4 mm.
        var lines = Run(Optimize("t", "t", @"\frac{F}{b\cdot t} \le f_y", "10 mm", "1 mm", "20 mm"),
            "F := 100 kN", "b := 100 mm", "f_y := 250 MPa", "|", "t =");

        var report = lines.Single(l => l.Solver is not null).Solver!;
        Assert.True(report.Solved, report.Message);
        Assert.Equal(0.004, report.Roots[0].Magnitude, 7);
        Assert.Equal(Dimensions.Length, report.Roots[0].Dimension);
        Assert.Equal(0.004, lines[^1].Value!.Value.Magnitude, 7);   // stored for the formulas below
    }

    [Fact]
    public void Listed_choices_and_whole_numbers_are_searched_exactly()
    {
        var plate = Solve(Optimize("t", "t", @"\frac{F}{b\cdot t} \le f_y", choices: "3 mm, 5 mm, 6 mm, 8 mm"), "F := 100 kN", "b := 100 mm", "f_y := 250 MPa");
        Assert.True(plate.Solved, plate.Message);
        Assert.Equal(0.005, plate.Roots[0].Magnitude, 9);                   // the thinnest that works
        Assert.StartsWith("Search of all 4", plate.Method);

        // Bolts of 50 kN for 230 kN: 5 of them.
        var bolts = Solve(Optimize("n", "n", @"n\cdot 50\,\mathrm{kN} \ge 230\,\mathrm{kN}", lower: "1", upper: "20", choices: "integer"));
        Assert.True(bolts.Solved, bolts.Message);
        Assert.Equal(5, bolts.Roots[0].Magnitude);
    }

    [Fact]
    public void The_largest_value_is_found_and_stored_under_its_name()
    {
        var data = Optimize(@"x\cdot\left(10-x\right)", "x", lower: "0", upper: "10", maximize: true) with { ResultName = "A" };
        var lines = Run(data, "|", "A =", "x =");

        var report = lines.Single(l => l.Solver is not null).Solver!;
        Assert.True(report.Solved, report.Message);
        Assert.Equal(5, report.Roots[0].Magnitude, 4);
        Assert.Equal(25, lines[^2].Value!.Value.Magnitude, 6);
        Assert.Equal(5, lines[^1].Value!.Value.Magnitude, 4);
    }

    [Fact]
    public void Constraints_that_cannot_all_be_met_are_reported()
    {
        var report = Solve(Optimize("x", "x", @"x \ge 5; x \le 3", "0"));

        Assert.False(report.Solved);
        Assert.Contains("No point meeting every constraint", report.Message);
        Assert.Contains(report.Checks, c => !c.Satisfied);
    }

    [Fact]
    public void A_line_is_fitted_to_more_points_than_unknowns()
    {
        // y = a + b·x through (0, 1), (1, 3), (2, 5), (3, 7.2): least squares a = 0.96, b = 2.06.
        var data = SolverData.Default with
        {
            Mode = SolverMode.LeastSquares, Variable = "a, b", Guess = "0; 1",
            Equation = "a = 1; a + b = 3; a + 2*b = 5; a + 3*b = 7.2",
        };
        var lines = Run(data, "|", "a =", "b =");

        var report = lines.Single(l => l.Solver is not null).Solver!;
        Assert.True(report.Solved, report.Message);
        Assert.Equal(0.96, lines[^2].Value!.Value.Magnitude, 6);
        Assert.Equal(2.06, lines[^1].Value!.Value.Magnitude, 6);
        Assert.True(report.Residual > 0);   // the points are not on a line
    }

    [Fact]
    public void Settings_are_checked_saved_and_formatted()
    {
        Assert.NotNull(Optimize("", "x").Validate());                                  // no objective
        Assert.NotNull(Optimize("x", "x, y", guess: "1; 2; 3").Validate());            // three guesses for two
        Assert.NotNull((Optimize("x", "x") with { ResultName = "x" }).Validate());     // the objective under an unknown's name
        Assert.Null(Optimize("x + y", "x, y", "x \\ge 1", "1; 1", choices: "; integer").Validate());

        var data = Optimize("t", "t", @"\frac{F}{b\cdot t} \le f_y", "10 mm", "1 mm", "20 mm", "3 mm, 5 mm", maximize: true) with { ResultName = "T" };
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([new Region(RegionId.New(), RegionKind.Solver, 0, 0, string.Empty) { Solver = data }]), memory);
        memory.Position = 0;
        Assert.Equal(data, WorksheetFile.Load(memory).Document.Regions.Single().Solver);

        var report = Solve(Optimize("x^2 + y^2", "x, y", "x + y \\ge 2", "0; 0") with { ResultName = "f" });
        var view = SolverFormatting.Format(Optimize("x^2 + y^2", "x, y", "x + y \\ge 2", "0; 0") with { ResultName = "f" }, report, UnitPreferences.Si, new OCP.Core.Formatting.NumberFormat(4));
        Assert.Contains(@"\Rightarrow", view.ResultLatex);
        Assert.Equal(("active", "2 ≥ 2"), (view.Checks.Single().Status, view.Checks.Single().Values));
    }

    [Fact]
    public void What_the_solver_form_sends_is_read_and_solved()
    {
        // As the page's solver form sends it (worksheet.js solverForm), for a plate b × t from a list of thicknesses.
        const string sent = """{"type":"solver","doc":"d","baseRevision":0,"id":"0f8fad5bd9cb469fa165708167e9c2f1","solver":{"equation":"","variable":"b, t","resultName":"A","mode":"optimize","method":"automatic","guess":"100 mm; 10 mm","secondGuess":"","lower":"50 mm; 1 mm","upper":"300 mm; 30 mm","objective":"b\\cdot t","maximize":false,"constraints":"\\frac{F}{b\\cdot t}\\le f_{y}; b\\ge 12\\cdot t","choices":"; 4 mm, 5 mm, 6 mm, 8 mm, 10 mm, 12 mm","tolerance":1e-10,"maxIterations":100,"displayUnit":""}}""";

        Assert.True(OCP.Core.Documents.Editing.EditMessages.TryParse(sent, out var message, out var error), error);
        var data = Assert.IsType<OCP.Core.Documents.Editing.SolverIntent>(message!.Intent).Solver;
        var report = Solve(data, "F := 100 kN", "f_y := 250 MPa");

        Assert.True(report.Solved, report.Message);
        Assert.Equal(400e-6, report.Objective!.Value.Magnitude, 9);           // A = F/f_y = 400 mm², the least possible
        Assert.Contains(report.Roots[1].Magnitude, new[] { 0.004, 0.005, 0.006, 0.008, 0.010, 0.012 });
        Assert.True(report.Roots[0].Magnitude >= 12 * report.Roots[1].Magnitude - 1e-9);
    }
}
