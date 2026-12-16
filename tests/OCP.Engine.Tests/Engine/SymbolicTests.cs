using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Reports;
using OCP.Engine.Symbolic;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Symbolic evaluation, as Mathcad's →: simplified as written, d/dx and expand.</summary>
public class SymbolicTests
{
    private static string Symbolic(string expression, params string[] above)
    {
        var lines = SheetEvaluator.Evaluate([.. above, expression + " →"], UnitPreferences.Si);
        var last = lines[^1];
        Assert.False(last.HasErrors, string.Join("; ", last.Diagnostics.Select(d => d.Message)));
        return last.SymbolicLatex!.Replace(" ", "");
    }

    private static string Error(string expression, params string[] above)
    {
        var last = SheetEvaluator.Evaluate([.. above, expression + " →"], UnitPreferences.Si)[^1];
        Assert.True(last.HasErrors);
        return last.Diagnostics[0].Message;
    }

    [Theory]
    [InlineData("x + x", @"2\cdotx")]
    [InlineData("x * x", "x^{2}")]
    [InlineData("3*x + 2*y - x", @"2\cdotx+2\cdoty")]
    [InlineData("x/3 + x/6", @"\frac{x}{2}")]
    [InlineData("2*(x + 1)", @"2\cdotx+2")]
    [InlineData("x^2 / x", "x")]
    [InlineData("x - x", "0")]
    [InlineData("(a*b^2)^3", @"a^{3}\cdotb^{6}")]
    [InlineData("sqrt(x) * sqrt(x)", "x")]
    [InlineData("sqrt(9) + sin(0)", "3")]
    [InlineData("1/(x + 1) + 1/(x + 1)", @"\frac{2}{x+1}")]
    public void Expressions_are_simplified(string expression, string expected) =>
        Assert.Equal(expected, Symbolic(expression));

    [Fact]
    public void Plain_values_above_are_put_in_and_other_names_stay()
    {
        Assert.Equal(@"5\cdotx", Symbolic("a*x + x", "a := 4"));
        Assert.Equal(@"L\cdotw", Symbolic("w*L", "L := 6 m"));       // a value with a unit stays a symbol
    }

    [Fact]
    public void Expand_multiplies_out()
    {
        Assert.Equal(@"x^{2}+2\cdotx+1", Symbolic("expand((x + 1)^2)"));
        Assert.Equal(@"x^{2}-y^{2}", Symbolic("expand((x + y)*(x - y))"));
        Assert.Equal(@"\left(x+1\right)^{2}", Symbolic("(x + 1)^2"));   // kept whole without expand
    }

    [Fact]
    public void Derivatives_are_simplified()
    {
        Assert.Equal(@"3\cdotx^{2}", Symbolic("derivative(x, x^3)"));
        Assert.Equal(@"2\cdotx+3", Symbolic("derivative(x, x^2 + 3*x + 7)"));
        Assert.Equal(@"\cos\left(x\right)", Symbolic("derivative(x, sin(x))"));
        Assert.Equal(@"6\cdotx", Symbolic("derivative(x, f(x))", "f(t) := 3*t^2"));   // a worksheet's function, opened up
        // The variable stays a symbol even when it has a value above.
        Assert.Equal(@"2\cdotx", Symbolic("derivative(x, x^2)", "x := 5"));
    }

    [Fact]
    public void Derivatives_give_a_slope_at_a_value()
    {
        var lines = SheetEvaluator.Evaluate(["x := 2 m", "derivative(x, x^3) =", "derivative(x, floor(x/(1 m) + 0.5) * (1 m)^2 + x^2) ="], UnitPreferences.Si);
        Assert.All(lines, l => Assert.False(l.HasErrors, string.Join("; ", l.Diagnostics.Select(d => d.Message))));
        Assert.Equal(12, lines[1].Value!.Value.Magnitude, 9);
        Assert.Equal(Dimensions.Length.Pow(2), lines[1].Value!.Value.Dimension);
        Assert.Equal(4, lines[2].Value!.Value.Magnitude, 4);            // floor has no derivative: a central difference
        Assert.Contains("needs a value", SheetEvaluator.Evaluate(["derivative(t, t^2) ="], UnitPreferences.Si)[0].Diagnostics[0].Message);
    }

    [Fact]
    public void The_editor_writes_the_arrow_and_d_dx()
    {
        Assert.Equal("x+x→", LatexTranslator.Translate(@"x+x\rightarrow").Text!.Replace(" ", ""));
        Assert.Equal("derivative(x,(x^3))", LatexTranslator.Translate(@"\frac{\mathrm{d}}{\mathrm{d}x}x^3").Text!.Replace(" ", ""));
        Assert.Equal("derivative(x,(x^2))+1", LatexTranslator.Translate(@"\frac{d}{dx}x^2+1").Text!.Replace(" ", ""));
        var shown = ResultFormatting.ToLatex(SheetEvaluator.Evaluate(["x + x →"], UnitPreferences.Si)[0], new NumberFormat(4));
        Assert.Equal(@"2\cdotx", shown!.Replace(" ", ""));
    }

    [Fact]
    public void What_it_cannot_do_is_said()
    {
        Assert.Contains("real numbers", Error("x + 1i"));
        Assert.Contains("matrices", Error("[1, 2] * x"));
        Assert.Contains("does not know", Error("nosuch(x)"));
    }

    [Theory]
    [InlineData("solve(2*x - 6 = 0, x)", "3")]
    [InlineData("solve(a*x + b, x)", @"-\frac{b}{a}")]
    [InlineData("solve(x^2 - 5*x + 6 = 0, x)", @"\begin{bmatrix}2\\3\end{bmatrix}")]
    [InlineData("solve(x^2 = 2, x)", @"\begin{bmatrix}-\sqrt{2}\\\sqrt{2}\end{bmatrix}")]   // √8/2 = √2
    [InlineData("solve(x^2 - 2*x + 1 = 0, x)", "1")]
    public void Solve_finds_the_unknown(string expression, string expected) =>
        Assert.Equal(expected, Symbolic(expression));

    [Theory]
    [InlineData("factor(6*x^2 + 3*x)", @"3\cdotx\cdot\left(2\cdotx+1\right)")]
    [InlineData("factor(x^2 - 5*x + 6)", @"\left(x-2\right)\cdot\left(x-3\right)")]
    [InlineData("factor(2*x^2 - 8)", @"2\cdot\left(x+2\right)\cdot\left(x-2\right)")]
    [InlineData("factor(x^2 + 2*x + 1)", @"\left(x+1\right)^{2}")]
    [InlineData("factor(a*b + a*c)", @"a\cdot\left(b+c\right)")]
    public void Factor_takes_out_what_is_common(string expression, string expected) =>
        Assert.Equal(expected, Symbolic(expression));

    [Theory]
    [InlineData("integral(x, 0, 2, x^2)", @"\frac{8}{3}")]
    [InlineData("integral(x, 0, L, w*x)", @"\frac{L^{2}\cdotw}{2}")]
    [InlineData("integral(x, 1, 2, 1/x)", @"\ln\left(2\right)")]
    [InlineData("integral(x, 0, pi, sin(x))", "2")]
    [InlineData("integral(t, 0, 1, exp(2*t))", @"\frac{\exp\left(2\right)}{2}-\frac{1}{2}")]
    public void Definite_integrals_are_found_symbolically(string expression, string expected) =>
        Assert.Equal(expected, Symbolic(expression));

    [Fact]
    public void Solve_and_integrals_explain_what_they_cannot_do()
    {
        Assert.Contains("up to", Error("solve(x^4 = 1, x)"));
        Assert.Contains("no real", Error("solve(x^2 + 1 = 0, x)"));
        Assert.Contains("cannot integrate", Error("integral(x, 0, 1, sin(x^2))"));
        Assert.Contains("with →", SheetEvaluator.Evaluate(["solve(x = 1, x) ="], UnitPreferences.Si)[0].Diagnostics[0].Message);
        Assert.Equal(10, SheetEvaluator.Evaluate(["x := 2", "factor(x^2 + 3*x) ="], UnitPreferences.Si)[1].Value!.Value.Magnitude);
    }

    [Theory]
    [InlineData("limit(x, 0, sin(x)/x)", "1")]
    [InlineData("limit(x, 1, (x^2 - 1)/(x - 1))", "2")]
    [InlineData("limit(x, 0, (1 - cos(x))/x^2)", @"\frac{1}{2}")]
    [InlineData("limit(x, 2, x^2 + 1)", "5")]
    [InlineData("limit(x, infinity, (3*x^2 + 1)/(x^2 - 5))", "3")]
    [InlineData("limit(x, infinity, x/(x^2 + 1))", "0")]
    [InlineData("limit(x, -infinity, (2*x + 1)/(4*x))", @"\frac{1}{2}")]
    public void Limits(string expression, string expected) =>
        Assert.Equal(expected, Symbolic(expression));

    [Theory]
    [InlineData("antiderivative(x, x^2)", @"\frac{x^{3}}{3}")]
    [InlineData("antiderivative(x, 3*x^2 + 2*x + 1)", @"x^{3}+x^{2}+x")]
    [InlineData("antiderivative(x, cos(2*x))", @"\frac{\sin\left(2\cdotx\right)}{2}")]
    [InlineData("antiderivative(t, 1/t)", @"\ln\left(t\right)")]
    public void Integrals_without_limits_give_an_antiderivative(string expression, string expected) =>
        Assert.Equal(expected, Symbolic(expression));

    [Fact]
    public void Units_are_kept_as_symbols()
    {
        Assert.Equal(@"5\,\mathrm{m}", Symbolic("2 m + 3 m"));
        Assert.Equal(@"6\,\mathrm{m}^{2}", Symbolic("2 m * 3 m"));
        Assert.Equal(@"\frac{L^{2}\cdotw}{8}", Symbolic("w*L^2/8", "L := 6 m", "w := 10 kN/m"));
    }

    [Fact]
    public void The_editor_writes_limits_and_integrals_without_limits()
    {
        Assert.Equal("limit(x,(0),(sin(x)/x))", LatexTranslator.Translate(@"\lim_{x\to0}\frac{\sin\left(x\right)}{x}").Text!.Replace(" ", "").Replace("((sin(x))/(x))", "(sin(x)/x)"));
        Assert.Contains("infinity", LatexTranslator.Translate(@"\lim_{x\to\infty}\frac{1}{x}").Text!);
        Assert.Equal("antiderivative(x,(x^2))", LatexTranslator.Translate(@"\int x^2\,\mathrm{d}x").Text!.Replace(" ", ""));
        Assert.Contains("with →", SheetEvaluator.Evaluate(["limit(x, 0, x) ="], UnitPreferences.Si)[0].Diagnostics[0].Message);
        Assert.Contains("infinite", Error("limit(x, 0, 1/x)"));
    }

    [Fact]
    public void Definitions_with_an_arrow_define_and_show_the_result()
    {
        var lines = SheetEvaluator.Evaluate(["a := 2", "b := a*x + x →", "f(x) := x^2 + x*x →", "c := 3", "d := c + c →", "d ="], UnitPreferences.Si);
        Assert.Equal(@"3\cdotx", lines[1].SymbolicLatex!.Replace(" ", ""));       // x undefined: shown, and an error for its value
        Assert.Equal(@"2\cdotx^{2}", lines[2].SymbolicLatex!.Replace(" ", ""));
        Assert.Equal("6", lines[4].SymbolicLatex);
        Assert.Equal(6, lines[5].Value!.Value.Magnitude);                          // still defined as usual
        Assert.Equal("6", ResultFormatting.ToLatex(lines[4], new NumberFormat(4)));
        Assert.Equal(@"2\cdotx^{2}", ResultFormatting.ToLatex(lines[2], new NumberFormat(4))!.Replace(" ", ""));
        Assert.Equal(@"0.031\cdotx-0.31", Symbolic("0.0155*2*x - 0.31"));        // decimals stay decimals
    }

    [Fact]
    public void Float_and_substitute_work_as_Mathcads_keywords()
    {
        Assert.Equal("1.414", Symbolic("float(sqrt(2), 4)"));
        Assert.StartsWith("1.04719755119", Symbolic("float(pi/3)"));
        Assert.Equal(@"1.41\cdotx", Symbolic("float(sqrt(2)*x, 3)"));
        Assert.Equal(@"4\cdota", Symbolic("substitute(a*x^2, x = 2)"));
        Assert.Equal(@"2\cdotb+1", Symbolic("substitute(a + 1, a = 2*b)"));
        Assert.Equal(2, SheetEvaluator.Evaluate(["float(2, 3) ="], UnitPreferences.Si)[0].Value!.Value.Magnitude);
        Assert.Contains("→", SheetEvaluator.Evaluate(["substitute(x, x = 2) ="], UnitPreferences.Si)[0].Diagnostics[0].Message);
    }
    [Theory]
    [InlineData("series(exp(x), x, 4)", @"\frac{x^{3}}{6}+\frac{x^{2}}{2}+x+1")]
    [InlineData("series(sin(x), x, 6)", @"\frac{x^{5}}{120}-\frac{x^{3}}{6}+x")]
    [InlineData("series(ln(x), x = 1, 3)", @"-\frac{\left(x-1\right)^{2}}{2}+x-1")]
    [InlineData("collect(a*x + b*x + c + d*x^2, x)", @"d\cdotx^{2}+\left(a+b\right)\cdotx+c")]
    [InlineData("collect(x - 3*x^2 + 2, x)", @"-3\cdotx^{2}+x+2")]
    [InlineData("parfrac(1/(x^2 - 1), x)", @"-\frac{1}{2\cdot\left(x+1\right)}+\frac{1}{2\cdot\left(x-1\right)}")]
    [InlineData("parfrac((x + 1)/(x^2 - 1), x)", @"\frac{1}{x-1}")]
    [InlineData("parfrac((x^3 + 1)/(x^2 - 3*x + 2), x)", @"x+3-\frac{2}{x-1}+\frac{9}{x-2}")]
    [InlineData("parfrac(1/(x^2*(x + 1)), x)", @"\frac{1}{x+1}+\frac{1}{x^{2}}-\frac{1}{x}")]
    [InlineData("assume(sqrt(x^2), x < 0)", "-x")]
    [InlineData("assume(abs(x) + sqrt(y^2), x < 0, y > 0)", "-x+y")]
    public void Mathcads_keywords_series_collect_parfrac_and_assume(string expression, string expected) =>
        Assert.Equal(expected, Symbolic(expression));

    [Theory]
    [InlineData("solve(x^3 - 6*x^2 + 11*x - 6 = 0, x)", @"\begin{bmatrix}1\\2\\3\end{bmatrix}")]
    [InlineData("solve((x - 1)^2*(x + 2) = 0, x)", @"\begin{bmatrix}-2\\1\end{bmatrix}")]
    [InlineData("solve(x^3 + x + 1 = 0, x)", "-0.682328")]
    public void Cubics_are_solved(string expression, string expected) =>
        Assert.Equal(expected, Symbolic(expression));

    [Theory]
    [InlineData("parfrac(1/(x^2 + 1), x)", "complex")]
    [InlineData("series(x, x, 0)", "order")]
    [InlineData("assume(x, x = 2)", "signs")]
    [InlineData("collect(sin(x) + x, x)", "inside a function")]
    public void Keyword_problems_are_explained(string expression, string expected) =>
        Assert.Contains(expected, Error(expression));

    [Theory]
    [InlineData("solve([x + y = 3; x - y = 1], [x; y])", @"\begin{bmatrix}2\\1\end{bmatrix}")]
    [InlineData("solve([2*x + y - z = 8; -3*x - y + 2*z = -11; -2*x + y + 2*z = -3], [x; y; z])", @"\begin{bmatrix}2\\3\\-1\end{bmatrix}")]
    [InlineData("solve([a*x + b*y = c; x - y = 0], [x; y])", @"\begin{bmatrix}\frac{c}{a+b}\\\frac{c}{a+b}\end{bmatrix}")]
    public void Several_linear_equations_are_solved_together(string expression, string expected) =>
        Assert.Equal(expected, Symbolic(expression));

    [Theory]
    [InlineData("solve([x + y = 1; 2*x + 2*y = 2], [x; y])", "one value")]
    [InlineData("solve([x*y = 1; x = 2], [x; y])", "linear")]
    [InlineData("solve([x + y = 3], [x; y])", "1 equation, 2 unknowns")]
    public void Systems_that_cannot_be_solved_are_explained(string expression, string expected) =>
        Assert.Contains(expected, Error(expression));
}
