using OCP.Core.Units;
using OCP.Engine;
using OCP.Engine.Evaluation;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Level 3 plugins: a Python file's functions, called from worksheets with units.</summary>
public class PythonFunctionTests
{
    private const string Beam = """
        import math

        def moment(w: "kN/m", L: "m") -> "kN*m":
            '''Mid-span moment of a simply supported beam.

            More detail here.'''
            return w * L**2 / 8

        def deflection(w: "kN/m", L: "m", E: "GPa" = 210, I: "cm^4" = 8356) -> "mm":
            return 5 * w * (L * 1000)**4 / (384 * E * 1000 * I * 1e4)

        def grade(fy) -> str:
            return "S355" if fy >= 355e6 else "S235"

        def _helper(x):
            return x

        def spread(*values):
            return 0

        def odd(x: "furlongs/fortnight"):
            return x
        """;

    // Stands in for Python: knows the answers of the calls these tests make.
    private sealed class Fake : IScriptHost
    {
        public int Runs;

        public ScriptOutcome Run(ScriptRequest request)
        {
            Runs++;
            var args = (List<object>)request.Inputs["__ocp_args__"];
            var w = Convert.ToDouble(args[0]);
            var json = request.Code.Contains("= moment(", StringComparison.Ordinal) ? $"{w * Math.Pow(Convert.ToDouble(args[1]), 2) / 8}" : "\"S355\"";
            return new ScriptOutcome(new Dictionary<string, System.Text.Json.JsonElement> { ["__ocp_result__"] = System.Text.Json.JsonDocument.Parse(json).RootElement }, null);
        }
    }

    [Fact]
    public void A_files_top_level_functions_are_offered_with_their_units_and_the_others_say_why_not()
    {
        var (functions, problems) = PythonFunction.Read("beam", Beam, null);

        Assert.Equal(["moment", "deflection", "grade"], functions.Select(f => f.Name));
        Assert.Equal("moment(w [kN/m], L [m]) → kN*m", functions[0].Usage);
        Assert.Equal("Mid-span moment of a simply supported beam.", functions[0].Description);
        Assert.Equal(2, functions[1].MinArguments);
        Assert.Null(functions[2].ResultUnit);   // -> str is not a unit: a plain value
        Assert.Contains(problems, p => p.StartsWith("spread:", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("odd:", StringComparison.Ordinal) && p.Contains("furlongs", StringComparison.Ordinal));
    }

    [Fact]
    public void A_worksheet_calls_a_python_function_with_units_and_the_same_call_runs_once()
    {
        var fake = new Fake();
        var library = FunctionLibrary.Empty.With(PythonFunction.Read("beam", Beam, fake).Functions);

        var first = (ScalarValue)ExpressionEngine.Evaluate("moment(10 kN/m, 6 m)", null, library).Result!;
        var again = (ScalarValue)ExpressionEngine.Evaluate("moment(10000 N/m, 600 cm)", null, library).Result!;

        Assert.Equal(45_000, first.Quantity.Magnitude, 6);   // 45 kN·m, in N·m
        Assert.Equal(Dimensions.Force.Multiply(Dimensions.Length), first.Quantity.Dimension);
        Assert.Equal(45_000, again.Quantity.Magnitude, 6);
        Assert.Equal(1, fake.Runs);   // the same numbers: Python is not run again
        Assert.Equal("S355", ((TextValue)ExpressionEngine.Evaluate("grade(355 MPa)", null, library).Result!).Text);
    }

    [Theory]
    [InlineData("moment(10 kN/m)", "'moment' takes 2 arguments: moment(w [kN/m], L [m]) → kN*m")]
    [InlineData("moment(10 kN, 6 m)", "'w' is in units of kN/m")]
    [InlineData("moment", "'moment' is a Python function; call it with arguments")]
    public void A_wrong_call_says_how_to_call_it(string call, string message)
    {
        var library = FunctionLibrary.Empty.With(PythonFunction.Read("beam", Beam, new Fake()).Functions);
        Assert.Contains(ExpressionEngine.Evaluate(call, null, library).Diagnostics, d => d.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void Without_python_a_call_says_where_python_functions_run()
    {
        var library = FunctionLibrary.Empty.With(PythonFunction.Read("beam", Beam, null).Functions);
        Assert.Contains(ExpressionEngine.Evaluate("moment(10 kN/m, 6 m)", null, library).Diagnostics, d => d.Message.Contains("run in OCP for Windows", StringComparison.Ordinal));
    }

    [Fact]
    public void The_installed_python_runs_a_function_with_its_defaults_and_its_files_other_code()
    {
        var python = new PythonScriptHost();
        if (python.Run(new ScriptRequest("x = 1", new Dictionary<string, object>(), ["x"])).Outputs is null)
            return;   // no Python on this computer
        var library = FunctionLibrary.Empty.With(PythonFunction.Read("beam", Beam, python).Functions);

        var deflection = (ScalarValue)ExpressionEngine.Evaluate("deflection(10 kN/m, 6 m)", null, library).Result!;
        var error = ExpressionEngine.Evaluate("moment(0 kN/m, \"x\")", null, library);

        Assert.Equal(5 * 10 * Math.Pow(6000, 4) / (384 * 210_000 * 8356e4) / 1000, deflection.Quantity.Magnitude, 9);   // in m
        Assert.Contains(error.Diagnostics, d => d.Message.Contains("'L' is in units of m", StringComparison.Ordinal));
    }
}
