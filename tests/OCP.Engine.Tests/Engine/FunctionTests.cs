using System.Diagnostics;
using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine;
using OCP.Engine.Evaluation;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

public class FunctionTests
{
    public static TheoryData<string, double, Dimension> BuiltInResults => new()
    {
        { "sqrt(16)", 4, Dimensions.None },
        { "sqrt(4 m^2)", 2, Dimensions.Length },
        { "sqrt(2 m)", Math.Sqrt(2), Dimensions.Length.Pow(new Rational(1, 2)) },
        { "abs(-3 kN)", 3_000, Dimensions.Force },
        { "min(1 m, 50 cm, 2 m)", 0.5, Dimensions.Length },
        { "max(1, 5, 3)", 5, Dimensions.None },
        { "sin(30 deg)", 0.5, Dimensions.None },
        { "cos(0)", 1, Dimensions.None },
        { "tan(45 deg)", 1, Dimensions.None },
        { "asin(1)", Math.PI / 2, Dimensions.None },
        { "atan(1)", Math.PI / 4, Dimensions.None },
        { "ln(exp(2))", 2, Dimensions.None },
        { "log(1000)", 3, Dimensions.None },
        { "π", Math.PI, Dimensions.None },
        { "2 * pi", 2 * Math.PI, Dimensions.None },
        { "sqrt(3^2 + 4^2) * 1 m", 5, Dimensions.Length },
    };

    [Theory]
    [MemberData(nameof(BuiltInResults))]
    public void Evaluates_built_in_functions_and_constants(string expression, double magnitude, Dimension dimension)
    {
        var result = ExpressionEngine.Evaluate(expression);

        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics));
        Assert.Equal(magnitude, result.Value!.Value.Magnitude, precision: 12);
        Assert.Equal(dimension, result.Value.Value.Dimension);
    }

    [Theory]
    [InlineData("sin(1 m)", DiagnosticCode.DimensionMismatch)]
    [InlineData("ln(2 kg)", DiagnosticCode.DimensionMismatch)]
    [InlineData("max(1 m, 2 kg)", DiagnosticCode.DimensionMismatch)]
    [InlineData("sqrt(1, 2)", DiagnosticCode.WrongArgumentCount)]
    [InlineData("min()", DiagnosticCode.WrongArgumentCount)]
    [InlineData("foo(1)", DiagnosticCode.UndefinedFunction)]
    [InlineData("sqrt + 1", DiagnosticCode.FunctionUsedAsValue)]
    [InlineData("acos(2)", DiagnosticCode.NonFiniteResult)]     // sqrt(-1) is the complex 1i
    [InlineData("sqrt(x)", DiagnosticCode.UndefinedVariable)]     // only the root cause, no knock-on error
    [InlineData("sqrt(1", DiagnosticCode.MissingClosingParenthesis)]
    [InlineData("max(1 2)", DiagnosticCode.UnexpectedToken)]
    public void Reports_function_errors(string expression, DiagnosticCode expected)
    {
        var result = ExpressionEngine.Evaluate(expression);

        Assert.False(result.IsSuccess);
        Assert.Equal(expected, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Points_an_argument_unit_error_at_that_argument()
    {
        var diagnostic = Assert.Single(ExpressionEngine.Evaluate("max(1 m, 2 kg)").Diagnostics);

        Assert.Equal(new TextSpan(9, 4), diagnostic.Span);
    }

    [Fact]
    public void Defines_and_calls_user_functions()
    {
        var results = SheetEvaluator.Evaluate(
        [
            "f(x) := x^2 + 1",
            "f(3) =",
            "area(b, h) := b * h",
            "area(300 mm, 0.5 m) =",
            "k() := 5 kN",
            "k() =",
        ]);

        Assert.Equal(LineKind.FunctionDefinition, results[0].Kind);
        Assert.Equal(["x"], results[0].Parameters!);
        Assert.Equal(10, results[1].Value!.Value.Magnitude, precision: 12);
        Assert.Equal(new Quantity(0.15, Dimensions.Area), results[3].Value!.Value with { Magnitude = Math.Round(results[3].Value!.Value.Magnitude, 12) });
        Assert.Equal(5_000, results[5].Value!.Value.Magnitude);
        Assert.All(results, r => Assert.False(r.HasErrors, string.Join("; ", r.Diagnostics)));
    }

    [Fact]
    public void A_function_sees_values_as_they_were_where_it_was_defined()
    {
        var results = SheetEvaluator.Evaluate(["a := 2", "f(x) := a * x", "a := 10", "f(1) ="]);

        Assert.Equal(2, results[3].Value!.Value.Magnitude);
    }

    [Fact]
    public void Parameters_shadow_variables_of_the_same_name()
    {
        var results = SheetEvaluator.Evaluate(["x := 100", "f(x) := x + 1", "f(1) ="]);

        Assert.Equal(2, results[2].Value!.Value.Magnitude);
    }

    [Fact]
    public void Reports_an_error_inside_a_function_at_the_call()
    {
        var results = SheetEvaluator.Evaluate(["f(x) := x + 1 m", "f(2) ="]);

        Assert.False(results[0].HasErrors);   // the body is only checked when called
        var diagnostic = Assert.Single(results[1].Diagnostics);
        Assert.Equal(DiagnosticCode.FunctionEvaluationFailed, diagnostic.Code);
        Assert.Equal(new TextSpan(0, 4), diagnostic.Span);
        Assert.StartsWith("In f:", diagnostic.Message);
        Assert.Contains("not compatible", diagnostic.Message);
    }

    [Fact]
    public void A_function_cannot_call_itself()
    {
        var results = SheetEvaluator.Evaluate(["f(x) := f(x)", "f(1) ="]);

        var diagnostic = Assert.Single(results[1].Diagnostics);
        Assert.Equal(DiagnosticCode.FunctionEvaluationFailed, diagnostic.Code);
        Assert.Contains("not defined", diagnostic.Message);
    }

    [Theory]
    [InlineData("f(x, y) := x + y", "f(1) =", DiagnosticCode.WrongArgumentCount)]
    [InlineData("a := 1", "a(2) =", DiagnosticCode.NotAFunction)]
    [InlineData("f(x) := x", "f + 1 =", DiagnosticCode.FunctionUsedAsValue)]
    public void Reports_misused_names(string definition, string use, DiagnosticCode expected)
    {
        var results = SheetEvaluator.Evaluate([definition, use]);

        Assert.Equal(expected, Assert.Single(results[1].Diagnostics).Code);
    }

    [Fact]
    public void Rejects_duplicate_parameters()
    {
        var result = Assert.Single(SheetEvaluator.Evaluate(["f(x, x) := 1"]));

        Assert.Equal(DiagnosticCode.DuplicateParameter, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void A_user_definition_hides_a_built_in_with_a_warning()
    {
        var results = SheetEvaluator.Evaluate(["max(a, b) := a", "max(1, 2) =", "π := 3", "π ="]);

        Assert.Equal(DiagnosticCode.HidesBuiltIn, Assert.Single(results[0].Diagnostics).Code);
        Assert.False(results[0].HasErrors);
        Assert.Equal(1, results[1].Value!.Value.Magnitude);
        Assert.Equal(DiagnosticCode.HidesBuiltIn, Assert.Single(results[2].Diagnostics).Code);
        Assert.Equal(3, results[3].Value!.Value.Magnitude);
    }

    [Fact]
    public void Stops_calls_nested_deeper_than_the_limit()
    {
        var lines = new List<string> { "f0(x) := x" };
        for (var i = 1; i < 100; i++)
            lines.Add($"f{i}(x) := f{i - 1}(x)");
        lines.Add("f10(1) =");
        lines.Add("f99(1) =");

        var results = SheetEvaluator.Evaluate(lines);

        Assert.Equal(1, results[^2].Value!.Value.Magnitude);
        Assert.Equal(DiagnosticCode.CallDepthExceeded, Assert.Single(results[^1].Diagnostics).Code);
        Assert.True(Evaluator.MaxCallDepth < 99);
    }

    [Fact]
    public void Stops_exponentially_expensive_calculations_quickly()
    {
        // Each function calls the previous one twice: g40 would need 2^40 calls.
        var lines = new List<string> { "g0(x) := x" };
        for (var i = 1; i <= 40; i++)
            lines.Add($"g{i}(x) := g{i - 1}(x) + g{i - 1}(x)");
        lines.Add("g10(1) =");
        lines.Add("g40(1) =");

        var stopwatch = Stopwatch.StartNew();
        var results = SheetEvaluator.Evaluate(lines);
        stopwatch.Stop();

        Assert.Equal(1024, results[^2].Value!.Value.Magnitude);
        Assert.Equal(DiagnosticCode.EvaluationTooComplex, Assert.Single(results[^1].Diagnostics).Code);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void Deeply_nested_function_bodies_fail_cleanly_instead_of_crashing()
    {
        // 60 functions whose bodies are each nested ~190 parentheses deep.
        var nesting = 190;
        var lines = new List<string> { "h0(x) := x" };
        for (var i = 1; i <= 60; i++)
            lines.Add($"h{i}(x) := {new string('(', nesting)}h{i - 1}(x){new string(')', nesting)}");
        lines.Add("h60(1) =");

        var result = SheetEvaluator.Evaluate(lines)[^1];

        if (result.HasErrors)
            Assert.Contains(Assert.Single(result.Diagnostics).Code, new[] { DiagnosticCode.ExpressionTooDeep, DiagnosticCode.CallDepthExceeded });
        else
            Assert.Equal(1, result.Value!.Value.Magnitude);
    }
}
