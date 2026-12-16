using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Reports;
using OCP.Engine.Solving;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Equation solver regions: in the calculation, in files, in edit messages and in undo.</summary>
public class SolverRegionTests
{
    private const string Id1 = "0f8fad5bd9cb469fa165708167e9c2f1";

    private static Region Math(double y, string latex) => new(RegionId.New(), RegionKind.Math, 40, y, latex);

    private static Region Solver(double y, SolverData data) => new(RegionId.New(), RegionKind.Solver, 40, y, string.Empty) { Solver = data };

    private static SolverData Data(string equation, string variable, string guess, string? resultName = null) =>
        SolverData.Default with { Equation = equation, Variable = variable, Guess = guess, ResultName = resultName };

    private static WorksheetDocument RoundTrip(WorksheetDocument document)
    {
        using var stream = new MemoryStream();
        WorksheetFile.Save(document, stream);
        stream.Position = 0;
        return WorksheetFile.Load(stream).Document;
    }

    [Fact]
    public void The_solution_is_a_variable_for_the_formulas_below()
    {
        var w = Math(0, @"w\coloneq25\frac{kN}{m}");
        var m = Math(40, @"M_{Ed}\coloneq112.5kN\cdot m");
        var solver = Solver(80, Data(@"\frac{w\cdot L^2}{8}=M_{Ed}", "L", "1 m"));
        var use = Math(200, @"2\cdot L=");

        var results = new DocumentCalculator().Update(new WorksheetDocument([w, m, solver, use]));

        var report = results[solver.Id].Solver!;
        Assert.True(report.Solved, report.Message);
        Assert.Equal(6, report.Roots[0].Magnitude, 9);
        Assert.Empty(results[use.Id].Diagnostics);
        Assert.Equal(12, results[use.Id].Line!.Value!.Value.Magnitude, 9);
    }

    [Fact]
    public void Re_solves_when_an_input_above_changes()
    {
        var a = Math(0, @"a\coloneq4");
        var solver = Solver(40, Data("x^2=a", "x", "1"));
        var use = Math(120, "x=");
        var calculator = new DocumentCalculator();

        Assert.Equal(2, calculator.Update(new WorksheetDocument([a, solver, use]))[use.Id].Line!.Value!.Value.Magnitude, 9);
        var results = calculator.Update(new WorksheetDocument([a with { Content = @"a\coloneq9" }, solver, use]));

        Assert.Equal(3, results[use.Id].Line!.Value!.Value.Magnitude, 9);
    }

    [Fact]
    public void A_failed_solve_defines_nothing_and_is_an_error()
    {
        var solver = Solver(0, Data("x^2=4", "x", "0") with { Method = SolverMethod.Newton });
        var use = Math(120, "x=");

        var results = new DocumentCalculator().Update(new WorksheetDocument([solver, use]));

        Assert.False(results[solver.Id].Solver!.Solved);
        Assert.True(results[solver.Id].HasErrors);
        Assert.True(results[use.Id].HasErrors);          // x is undefined: no value from a failed solve
    }

    [Fact]
    public void Stores_the_result_under_its_own_name_when_given()
    {
        var solver = Solver(0, Data("x^2=2", "x", "1", resultName: "root"));
        var use = Math(120, "root^2=");

        var results = new DocumentCalculator().Update(new WorksheetDocument([solver, use]));

        Assert.Equal(2, results[use.Id].Line!.Value!.Value.Magnitude, 9);
    }

    [Fact]
    public void Two_roots_are_a_vector()
    {
        var solver = Solver(0, SolverData.Default with { Equation = "x^2-5*x+6=0", Mode = SolverMode.Analytical, Guess = "" });
        var use = Math(120, "x[1]=");

        var results = new DocumentCalculator().Update(new WorksheetDocument([solver, use]));

        Assert.Equal(3, results[use.Id].Line!.Value!.Value.Magnitude, 9);
    }

    [Fact]
    public void A_formula_cannot_pass_itself_off_as_a_solver_line()
    {
        var forged = Math(0, Sheet.SolverPrefix + "{}");

        var results = new DocumentCalculator().Update(new WorksheetDocument([forged]));

        Assert.True(results[forged.Id].HasErrors);
        Assert.Null(results[forged.Id].Solver);
    }

    [Fact]
    public void Round_trips_in_format_version_6()
    {
        var data = new SolverData(@"\frac{w\cdot L^2}{8}=M", "L", "span", SolverMode.Numerical, SolverMethod.Brent, "1 m", "2 m", "0.5 m", "20 m", 1e-8, 250);
        var document = new WorksheetDocument([Solver(40, data)]);

        var loaded = RoundTrip(document);

        Assert.True(WorksheetFile.CurrentVersion >= 6);
        Assert.Equal(data, loaded.Regions.Single().Solver);
        Assert.Equal(RegionKind.Solver, loaded.Regions.Single().Kind);
    }

    [Fact]
    public void Defaults_are_left_out_of_the_file_and_restored()
    {
        var document = new WorksheetDocument([Solver(40, SolverData.Default)]);

        Assert.Equal(SolverData.Default, RoundTrip(document).Regions.Single().Solver);
    }

    [Fact]
    public void The_page_inserts_and_edits_solvers()
    {
        var insertJson = $$$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{{Id1}}}","kind":"solver","x":40,"y":60,"content":"","solver":{"equation":"x^2=2","variable":"x","mode":"numerical","method":"newton","guess":"1","tolerance":1e-9,"maxIterations":50}}""";
        Assert.True(EditMessages.TryParse(insertJson, out var insert, out var error), error);
        var intent = Assert.IsType<InsertIntent>(insert!.Intent);
        Assert.Equal(SolverMethod.Newton, intent.Solver!.Method);
        Assert.Equal(1e-9, intent.Solver.Tolerance);

        var editJson = $$$"""{"type":"solver","doc":"d","baseRevision":1,"id":"{{{Id1}}}","solver":{"equation":"x^3=2","variable":"x","method":"brent","lower":"0","upper":"2"}}""";
        Assert.True(EditMessages.TryParse(editJson, out var edit, out error), error);
        Assert.Equal("x^3=2", Assert.IsType<SolverIntent>(edit!.Intent).Solver.Equation);
        Assert.True(EditMessages.IsEditType("solver"));   // routed to the editor, not dropped
    }

    [Theory]
    [InlineData("""{"equation":"x=1","variable":"1x"}""")]          // not a name
    [InlineData("""{"equation":"x=1","variable":"x","mode":"magic"}""")]
    [InlineData("""{"equation":"x=1","variable":"x","tolerance":1}""")]
    [InlineData("""{"equation":"x=1","variable":"x","maxIterations":0}""")]
    public void Rejects_invalid_solver_settings_from_the_page(string solver)
    {
        var json = $$$"""{"type":"solver","doc":"d","baseRevision":1,"id":"{{{Id1}}}","solver":{{{solver}}}}""";

        Assert.False(EditMessages.TryParse(json, out _, out _));
    }

    [Fact]
    public void Editing_settings_is_one_undo_step()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());
        var id = RegionId.New();
        editor.Insert(id, RegionKind.Solver, 40, 40, string.Empty, solver: SolverData.Default);

        Assert.True(editor.SetSolver(id, SolverData.Default with { Guess = "5" }));
        Assert.Equal("5", editor.Document.Regions.Single().Solver!.Guess);
        editor.Undo();
        Assert.Equal("1", editor.Document.Regions.Single().Solver!.Guess);
        editor.Redo();
        Assert.Equal("5", editor.Document.Regions.Single().Solver!.Guess);
    }

    [Fact]
    public void The_solution_follows_the_display_units()
    {
        var solver = Solver(0, Data("x=2.5 m", "x", "1 m"));
        var calculator = new DocumentCalculator(UnitPreferences.Structural);

        var line = calculator.Update(new WorksheetDocument([solver]))[solver.Id].Line!;

        Assert.Equal("mm", line.DisplayUnit!.Symbol);
        Assert.Equal(2500, line.DisplayMagnitude!.Value, 9);
    }

    [Fact]
    public void Formats_the_solution_status_and_residual_for_display()
    {
        var data = Data("x=2.5 m", "x", "1 m", resultName: "L_Ed");
        var report = EquationSolver.Solve(data, OCP.Engine.Evaluation.DictionaryScope.Empty);

        var view = SolverFormatting.Format(data, report, UnitPreferences.Structural, new OCP.Core.Formatting.NumberFormat(4));

        Assert.True(view.Solved);
        Assert.Equal("converged", view.Status);
        Assert.Equal(@"L_{Ed}=2500\,\mathrm{mm}", view.ResultLatex);
        Assert.StartsWith("relative ", view.Residual);
    }

    [Fact]
    public void Formats_complex_roots_and_failures()
    {
        var complex = SolverData.Default with { Equation = "x^2+2*x+5=0", Mode = SolverMode.Analytical, Guess = "" };
        var failed = Data("x^2=4", "x", "0") with { Method = SolverMethod.Newton };
        var empty = OCP.Engine.Evaluation.DictionaryScope.Empty;

        var complexView = SolverFormatting.Format(complex, EquationSolver.Solve(complex, empty), UnitPreferences.Si, new OCP.Core.Formatting.NumberFormat(4));
        var failedView = SolverFormatting.Format(failed, EquationSolver.Solve(failed, empty), UnitPreferences.Si, new OCP.Core.Formatting.NumberFormat(4));

        Assert.False(complexView.Solved);
        Assert.Equal(@"x=\left(-1\pm2\,i\right)", complexView.ResultLatex);
        Assert.Equal("No real solution", complexView.StatusText);
        Assert.False(failedView.Solved);
        Assert.Null(failedView.ResultLatex);
        Assert.Equal("Zero derivative", failedView.StatusText);
        Assert.Null(failedView.Residual);
    }

    [Fact]
    public void Reports_print_the_solver_with_its_result_or_its_error()
    {
        var ok = Solver(0, Data("x^2=4", "x", "1"));
        var bad = Solver(200, Data("x^2=4", "x", "0") with { Method = SolverMethod.Newton, ResultName = "y" });
        var document = new WorksheetDocument([ok, bad]);
        var calculator = new DocumentCalculator();

        var report = ReportBuilder.Build(document, calculator.Update(document), new DateOnly(2026, 10, 30));

        var items = report.Rows.SelectMany(r => r.Items).ToList();
        Assert.Equal(@"x=2", items[0].Solver!.ResultLatex);
        Assert.Empty(items[0].Errors);
        Assert.False(items[1].Solver!.Solved);
        Assert.NotEmpty(items[1].Errors);
        Assert.Equal(1, report.ErrorCount);
    }
}
