using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Reports;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Complex numbers, as Mathcad's: 3+4i, roots of negative numbers, Re, Im, arg, conj.</summary>
public class ComplexNumberTests
{
    private static EvaluationResult Evaluate(string text)
    {
        var parsed = Parser.ParseExpression(text);
        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        return Evaluator.Evaluate(parsed.Node!, DictionaryScope.Empty);
    }

    private static (double Re, double Im) Complex(string text)
    {
        var result = Evaluate(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Complex is { } c ? (c.Re, c.Im) : (result.Value!.Value.Magnitude, 0);
    }

    private static string Error(string text)
    {
        var result = Evaluate(text);
        Assert.False(result.IsSuccess, text);
        return result.Diagnostics[0].Message;
    }

    [Theory]
    [InlineData("3 + 4i", 3, 4)]
    [InlineData("2j", 0, 2)]
    [InlineData("(1 + 2i) * (3 - 1i)", 5, 5)]
    [InlineData("(1 + 2i) / (1 - 1i)", -0.5, 1.5)]
    [InlineData("1i^2", -1, 0)]
    [InlineData("sqrt(-4)", 0, 2)]
    [InlineData("(-8)^(1/3)", 1, 1.7320508075688772)]          // the principal root, as Mathcad gives
    [InlineData("ln(-1)", 0, Math.PI)]
    [InlineData("exp(1i * pi)", -1, 0)]
    [InlineData("conj(3 + 4i)", 3, -4)]
    [InlineData("-(1 + 1i)", -1, -1)]
    [InlineData("sqrt(-1i)", 0.70710678118654757, -0.70710678118654757)]
    public void Complex_arithmetic_and_functions(string text, double re, double im)
    {
        var (r, i) = Complex(text);
        Assert.Equal(re, r, 12);
        Assert.Equal(im, i, 12);
    }

    [Fact]
    public void The_parts_are_real_values()
    {
        Assert.Equal(5, Evaluate("abs(3 + 4i)").Value!.Value.Magnitude, 12);
        Assert.Equal(3, Evaluate("Re(3 + 4i)").Value!.Value.Magnitude);
        Assert.Equal(4, Evaluate("Im(3 + 4i)").Value!.Value.Magnitude);
        Assert.Equal(Math.Atan2(4, 3), Evaluate("arg(3 + 4i)").Value!.Value.Magnitude, 12);
        Assert.Equal(Math.PI, Evaluate("arg(-2)").Value!.Value.Magnitude, 12);
        Assert.Equal(25, Evaluate("(3 + 4i) * conj(3 + 4i)").Value!.Value.Magnitude, 12);   // a real value again
        Assert.Equal(1, Evaluate("(1 + 1i) == (1 + 1i)").Value!.Value.Magnitude);
    }

    [Fact]
    public void Complex_values_keep_units()
    {
        // An impedance: R + jωL.
        var lines = SheetEvaluator.Evaluate(["R := 3 Ω", "Z := R + 4j * 1 Ω", "Z =", "abs(Z) =", "Z * 2 A ="], UnitPreferences.Si);
        Assert.All(lines, l => Assert.False(l.HasErrors, string.Join("; ", l.Diagnostics.Select(d => d.Message))));
        Assert.Equal((3, 4), (lines[2].Complex!.Re, lines[2].Complex!.Im));
        Assert.Equal(Evaluate("1 Ω").Value!.Value.Dimension, lines[2].Complex!.Dimension);
        Assert.Equal(5, lines[3].Value!.Value.Magnitude, 12);
        Assert.Equal((6, 8), (lines[4].Complex!.Re, lines[4].Complex!.Im));
        Assert.Contains("compatible", Error("(1 + 1i) * 1 m + 1 s"));
    }

    [Fact]
    public void Results_show_as_Mathcad_shows_them()
    {
        var format = new NumberFormat(4);
        string Shown(string line) => ResultFormatting.ToLatex(SheetEvaluator.Evaluate([line], UnitPreferences.Si)[0], format)!;
        Assert.Equal("3+4i", Shown("3 + 4i =").Replace(" ", ""));
        Assert.Equal("3-i", Shown("3 - 1i =").Replace(" ", ""));
        Assert.Equal("-1", Shown("exp(1i * pi) =").Replace(" ", ""));      // the 1e−16i of rounding is left out
        Assert.Contains(@"\left(", Shown("(2 + 1i) * 1 m ="));
    }

    [Fact]
    public void What_takes_only_real_values_says_so()
    {
        Assert.Contains("no order", Error("(1 + 1i) < 2"));
        Assert.Contains("real values", Error("floor(1 + 1i)"));
        Assert.False(SheetEvaluator.Evaluate(["x := 1i", "y := x + 1"], UnitPreferences.Si)[1].HasErrors);   // a definition holds a complex value
        Assert.Contains("complex number", Evaluate("1i").Problem);
    }

    [Fact]
    public void A_lone_i_is_still_a_name()
    {
        var lines = SheetEvaluator.Evaluate(["i := 3", "2 * i ="], UnitPreferences.Si);
        Assert.Equal(6, lines[1].Value!.Value.Magnitude);
        Assert.Equal("3+4i", LatexTranslator.Translate("3+4i").Text!.Replace(" ", ""));
    }
}
