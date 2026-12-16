using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine;
using OCP.Engine.Evaluation;
using OCP.Engine.Solving;

namespace OCP.Tests.Engine;

/// <summary>The equation solver: analytical and numerical modes, every method, failures and units.</summary>
public class EquationSolverTests
{
    private static SolverData Numerical(string equation, string guess = "", SolverMethod method = SolverMethod.Automatic, string lower = "", string upper = "", string variable = "x") =>
        SolverData.Default with { Equation = equation, Variable = variable, Guess = guess, Method = method, Lower = lower, Upper = upper };

    private static SolverData Analytical(string equation, string variable = "x", string guess = "") =>
        SolverData.Default with { Equation = equation, Variable = variable, Mode = SolverMode.Analytical, Guess = guess };

    private static IScope Scope(params (string Name, string Value)[] variables) =>
        DictionaryScope.FromVariables(variables.ToDictionary(v => v.Name, v => ExpressionEngine.Evaluate(v.Value).Value!.Value));

    private static SolverReport Solve(SolverData data, IScope? scope = null) => EquationSolver.Solve(data, scope ?? DictionaryScope.Empty);

    private static double Root(SolverReport report)
    {
        Assert.True(report.Solved, report.Message);
        return Assert.Single(report.Roots).Magnitude;
    }

    // Analytical mode

    [Fact]
    public void Solves_a_linear_equation_exactly()
    {
        var report = Solve(Analytical("3*x - 6 = 0"));

        Assert.True(report.Solved);
        Assert.Equal(2, Root(report), 12);
        Assert.Equal("Closed form (linear)", report.Method);
        Assert.True(report.Residual <= 1e-15);
    }

    [Fact]
    public void Solves_a_quadratic_with_two_real_roots_as_a_vector()
    {
        var report = Solve(Analytical("x^2 - 5*x + 6 = 0"));

        Assert.True(report.Solved);
        Assert.Equal([2, 3], report.Roots.Select(r => Math.Round(r.Magnitude, 12)));
        var vector = Assert.IsType<MatrixValue>(report.Binding);
        Assert.Equal((2, 1), (vector.Rows, vector.Columns));
        Assert.Contains(report.Notes, n => n.Contains("Two real roots"));
    }

    [Fact]
    public void Reports_a_repeated_root_once()
    {
        var report = Solve(Analytical("x^2 - 4*x + 4 = 0"));

        Assert.True(report.Solved);
        Assert.Equal(2, Root(report), 12);
        Assert.Contains(report.Notes, n => n.Contains("repeated"));
    }

    [Fact]
    public void Reports_complex_roots_and_stores_nothing()
    {
        var report = Solve(Analytical("x^2 + 2*x + 5 = 0"));

        Assert.False(report.Solved);
        Assert.Equal(SolveStatus.NoRealSolution, report.Status);
        Assert.Null(report.Binding);
        var (re, im) = report.Complex!.Value;
        Assert.Equal(-1, re.Magnitude, 12);
        Assert.Equal(2, im.Magnitude, 12);
    }

    [Fact]
    public void Names_identities_and_contradictions()
    {
        Assert.Equal(SolveStatus.InfiniteSolutions, Solve(Analytical("2*(x + 1) = 2*x + 2")).Status);
        Assert.Equal(SolveStatus.NoSolution, Solve(Analytical("x + 1 = x + 2")).Status);
    }

    [Fact]
    public void Refuses_equations_that_are_not_linear_or_quadratic()
    {
        var nonPolynomial = Solve(Analytical("sin(x) = 0.5"));
        var cubic = Solve(Analytical("x^3 = 8"));

        Assert.Equal(SolveStatus.Unsupported, nonPolynomial.Status);
        Assert.Contains("Numerical mode", nonPolynomial.Message);
        Assert.Equal(SolveStatus.Unsupported, cubic.Status);
        Assert.Contains("degree 3", cubic.Message);
    }

    [Fact]
    public void Infers_the_unit_of_the_unknown_from_the_equation()
    {
        // w·L²/8 = M for L, with w = 25 kN/m and M = 112.5 kN·m: L = ±6 m.
        var report = Solve(Analytical(@"\frac{w\cdot L^2}{8} = M", "L"), Scope(("w", "25 kN/m"), ("M", "112.5 kN*m")));

        Assert.True(report.Solved, report.Message);
        Assert.Equal([-6, 6], report.Roots.Select(r => Math.Round(r.Magnitude, 9)));
        Assert.Equal(Dimensions.Length, report.Roots[0].Dimension);
    }

    // Numerical mode

    [Fact]
    public void Newton_uses_the_exact_derivative_and_says_so()
    {
        var report = Solve(Numerical("x^2 = 2", "1", SolverMethod.Newton));

        Assert.True(report.Solved);
        Assert.Equal(Math.Sqrt(2), Root(report), 9);
        Assert.Equal("Newton–Raphson", report.Method);
        Assert.Contains("exact derivative", report.Message);
        Assert.InRange(report.Iterations, 1, 10);
        Assert.True(report.Residual <= 1e-10);
    }

    [Fact]
    public void Newton_falls_back_to_a_numerical_derivative_for_user_functions_and_says_so()
    {
        var f = new UserFunction("f", ["t"], OCP.Engine.Syntax.Parser.ParseExpression("t^3 - 2").Node!, DictionaryScope.Empty);
        var scope = new DictionaryScope(new Dictionary<string, Binding> { ["f"] = new FunctionBinding(f) });

        var report = Solve(Numerical("f(x) = 0", "1", SolverMethod.Newton), scope);

        Assert.True(report.Solved);
        Assert.Equal(Math.Cbrt(2), Root(report), 9);
        Assert.Contains("numerical", report.Message);
    }

    [Fact]
    public void Solves_a_nonlinear_equation_with_one_root()
    {
        var report = Solve(Numerical("cos(x) = x", "1"));

        Assert.True(report.Solved);
        Assert.Equal(0.7390851332151607, Root(report), 10);
    }

    [Fact]
    public void Different_guesses_reach_different_roots_and_the_note_says_others_may_exist()
    {
        var left = Solve(Numerical("x^2 - 5*x + 6 = 0", "0"));
        var right = Solve(Numerical("x^2 - 5*x + 6 = 0", "10"));

        Assert.Equal(2, Root(left), 9);
        Assert.Equal(3, Root(right), 9);
        Assert.Contains(left.Notes, n => n.Contains("may have other roots"));
    }

    [Fact]
    public void Root_search_finds_every_sign_change_in_the_interval()
    {
        var data = SolverData.Default with { Equation = "sin(x) = 0", Mode = SolverMode.RootSearch, Lower = "-1", Upper = "10", Guess = "" };

        var report = Solve(data);

        Assert.True(report.Solved);
        Assert.Equal([0, Math.PI, 2 * Math.PI, 3 * Math.PI], report.Roots.Select(r => Math.Round(r.Magnitude, 9)).Select(r => Math.Round(r / Math.PI, 9) * Math.PI));
        Assert.Contains(report.Notes, n => n.Contains("can be missed"));
    }

    [Fact]
    public void Brent_and_bisection_solve_within_a_bracket()
    {
        var brent = Solve(Numerical("x^3 - x - 2 = 0", "", SolverMethod.Brent, "1", "2"));
        var bisection = Solve(Numerical("x^3 - x - 2 = 0", "", SolverMethod.Bisection, "1", "2"));

        Assert.Equal(1.5213797068045676, Root(brent), 9);
        Assert.Equal(1.5213797068045676, Root(bisection), 8);
        Assert.True(brent.Iterations < bisection.Iterations);
    }

    [Fact]
    public void Automatic_prefers_brent_when_the_bounds_bracket_a_root_and_reports_it()
    {
        var report = Solve(Numerical("x^2 = 2", "1", SolverMethod.Automatic, "0", "3"));

        Assert.Equal("Brent's method", report.Method);
        Assert.Contains(report.Notes, n => n.Contains("Brent's method was used"));
    }

    [Fact]
    public void Secant_converges_from_a_guess()
    {
        var report = Solve(Numerical("exp(x) = 3", "0", SolverMethod.Secant));

        Assert.True(report.Solved);
        Assert.Equal(Math.Log(3), Root(report), 10);
        Assert.Equal("Secant method", report.Method);
    }

    // Failures

    [Fact]
    public void A_zero_derivative_is_reported_not_stepped_over()
    {
        var report = Solve(Numerical("x^2 = 4", "0", SolverMethod.Newton));

        Assert.False(report.Solved);
        Assert.Equal(SolveStatus.SingularDerivative, report.Status);
        Assert.Null(report.Binding);
    }

    [Fact]
    public void An_interval_without_a_sign_change_is_invalid()
    {
        var report = Solve(Numerical("x^2 = 4", "", SolverMethod.Brent, "3", "5"));

        Assert.Equal(SolveStatus.InvalidInterval, report.Status);
        Assert.Contains("same sign", report.Message);
        Assert.Equal(SolveStatus.InvalidInterval, Solve(Numerical("x^2 = 4", "", SolverMethod.Bisection, "5", "1")).Status);
    }

    [Fact]
    public void Non_convergence_is_a_failure_with_no_value()
    {
        // x² + 1 has no real root: Newton wanders and never converges.
        var report = Solve(Numerical("x^2 + 1 = 0", "0.5", SolverMethod.Newton));

        Assert.False(report.Solved);
        Assert.Contains(report.Status, new[] { SolveStatus.NoConvergence, SolveStatus.SingularDerivative });
        Assert.Null(report.Binding);
    }

    [Fact]
    public void The_iteration_limit_is_respected()
    {
        var data = Numerical("x^3 - x - 2 = 0", "", SolverMethod.Bisection, "1", "2") with { MaxIterations = 5 };

        var report = Solve(data);

        Assert.Equal(SolveStatus.NoConvergence, report.Status);
        Assert.Equal(5, report.Iterations);
    }

    [Fact]
    public void A_looser_tolerance_takes_fewer_iterations()
    {
        var tight = Solve(Numerical("x^3 - x - 2 = 0", "", SolverMethod.Bisection, "1", "2") with { Tolerance = 1e-12 });
        var loose = Solve(Numerical("x^3 - x - 2 = 0", "", SolverMethod.Bisection, "1", "2") with { Tolerance = 1e-3 });

        Assert.True(loose.Solved && tight.Solved);
        Assert.True(loose.Iterations < tight.Iterations);
        Assert.Equal(1.5213797068045676, Root(loose), 2);
    }

    [Fact]
    public void Division_by_zero_at_the_guess_is_reported()
    {
        var report = Solve(Numerical("1/x = 2", "0"));

        Assert.Equal(SolveStatus.DivisionByZero, report.Status);
    }

    [Fact]
    public void Needs_a_guess_or_bounds_in_numerical_mode()
    {
        Assert.Equal(SolveStatus.InvalidGuess, Solve(Numerical("x^2 = 2")).Status);
        Assert.Equal(SolveStatus.InvalidInput, Solve(Numerical("x^2 = 2 = 3", "1")).Status);
        Assert.Equal(SolveStatus.InvalidInput, Solve(Numerical("y^2 = 2", "1")).Status);
    }

    [Fact]
    public void Uses_the_worksheet_value_of_the_unknown_as_the_guess()
    {
        var report = Solve(Numerical("x^2 = 2", ""), Scope(("x", "-1")));

        Assert.Equal(-Math.Sqrt(2), Root(report), 10);
        Assert.Contains(report.Notes, n => n.Contains("worksheet's value"));
    }

    // Units

    [Fact]
    public void Solves_with_units_and_returns_the_root_with_its_unit()
    {
        // Deflection-type equation: k·d = F for d, with k = 2 kN/mm and F = 10 kN.
        var report = Solve(Numerical("k*d = F", "1 mm", variable: "d"), Scope(("k", "2 kN/mm"), ("F", "10 kN")));

        Assert.True(report.Solved, report.Message);
        Assert.Equal(0.005, Root(report), 12);                // 5 mm in SI
        Assert.Equal(Dimensions.Length, report.Roots[0].Dimension);
        Assert.Equal(Dimensions.Force, report.ResidualQuantity!.Value.Dimension);
    }

    [Fact]
    public void Uses_the_exact_derivative_when_the_sides_have_units()
    {
        var report = Solve(Numerical("w*L^2/8 = 150 kN*m", "5 m", SolverMethod.Newton, variable: "L"), Scope(("w", "25 kN/m")));

        Assert.Equal(Math.Sqrt(48), Root(report), 9);
        Assert.Contains("exact derivative", report.Message);
        Assert.DoesNotContain("numerical", report.Message);
    }

    [Fact]
    public void The_tolerance_means_the_same_in_any_unit()
    {
        var inMetres = Solve(Numerical("x^2 = 2 m^2", "1 m", SolverMethod.Newton));
        var inMillimetres = Solve(Numerical("x^2 = 2000000 mm^2", "1000 mm", SolverMethod.Newton));

        Assert.Equal(Root(inMetres), Root(inMillimetres), 12);
        Assert.Equal(inMetres.Iterations, inMillimetres.Iterations);
    }

    [Fact]
    public void Rejects_a_guess_with_the_wrong_unit_and_suggests_the_right_one()
    {
        var report = Solve(Numerical("x^2 = 2 m^2", "1"));

        Assert.Equal(SolveStatus.InvalidUnits, report.Status);
        Assert.Contains("consistent with x in m", report.Message);
    }

    [Fact]
    public void Rejects_sides_with_different_units()
    {
        var report = Solve(Numerical("x = 2 kN", "1 m"));

        Assert.Equal(SolveStatus.InvalidUnits, report.Status);
    }

    [Fact]
    public void Rejects_bounds_whose_unit_differs_from_the_guess()
    {
        var report = Solve(Numerical("x = 2 m", "1 m", SolverMethod.Automatic, "0 s", "5 m"));

        Assert.Equal(SolveStatus.InvalidUnits, report.Status);
    }

    [Fact]
    public void Lists_the_candidate_unknowns_of_an_equation()
    {
        Assert.Equal(["w", "L", "M"], EquationSolver.Unknowns(@"\frac{w\cdot L^2}{8} = M"));
        Assert.Equal(["x"], EquationSolver.Unknowns("sin(x) = pi/4"));
    }
}
