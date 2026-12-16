using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Tests.Engine;

/// <summary>Mathcad's further built-in functions: trigonometric, hyperbolic, special, statistics, sorting and matrices.</summary>
public class BuiltInLibraryTests
{
    private static EvaluationResult Evaluate(string text)
    {
        var parsed = Parser.ParseExpression(text);
        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        return Evaluator.Evaluate(parsed.Node!, DictionaryScope.Empty);
    }

    private static Quantity Scalar(string text)
    {
        var result = Evaluate(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!.Value;
    }

    private static double Number(string text) => Scalar(text).Magnitude;

    private static double[] Elements(string text)
    {
        var result = Evaluate(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Matrix!.Elements.Select(e => e.Magnitude).ToArray();
    }

    private static void Fails(string text) => Assert.False(Evaluate(text).IsSuccess, text);

    [Theory]
    [InlineData("sec(60 deg)", 2)]
    [InlineData("csc(30 deg)", 2)]
    [InlineData("acot(1)", 0.78539816339744828)]
    [InlineData("acot(-1)", 2.3561944901923448)]          // from 0 to π, as in Mathcad
    [InlineData("atan2(-1, 1)", 2.3561944901923448)]      // the point (−1, 1)
    [InlineData("atan2(0 m, -2 m)", -1.5707963267948966)]
    [InlineData("sinh(1)", 1.1752011936438014)]
    [InlineData("cosh(1)", 1.5430806348152437)]
    [InlineData("tanh(1)", 0.76159415595576485)]
    [InlineData("coth(1)", 1.3130352854993312)]
    [InlineData("asinh(1)", 0.88137358701954305)]
    [InlineData("acosh(2)", 1.3169578969248166)]
    [InlineData("atanh(0.5)", 0.54930614433405489)]
    [InlineData("Γ(5)", 24)]
    [InlineData("Γ(0.5)", 1.7724538509055159)]           // √π
    [InlineData("Γ(-0.5)", -3.5449077018110318)]          // −2√π
    [InlineData("erf(1)", 0.84270079294971487)]
    [InlineData("erf(-0.3)", -0.32862675945912745)]
    [InlineData("erf(3.5)", 0.99999925690162765)]
    [InlineData("erfc(1)", 0.15729920705028513)]
    [InlineData("erfc(-1)", 1.8427007929497148)]
    [InlineData("sign(-3 kN)", -1)]
    [InlineData("sign(0)", 0)]
    [InlineData("gcd(12, 18)", 6)]
    [InlineData("gcd([12; 18; 27])", 3)]
    [InlineData("lcm(4, 6)", 12)]
    [InlineData("lcm(4, 6, 10)", 60)]
    public void Scalar_functions_give_their_value(string text, double expected) =>
        Assert.Equal(expected, Number(text), 9);

    [Fact]
    public void Gamma_of_a_large_value_is_accurate_relatively() =>
        Assert.Equal(1, Number("Γ(10.3)") / 716430.6890623765, 13);

    [Fact]
    public void The_far_tail_of_erfc_keeps_its_accuracy() =>
        Assert.Equal(1.5374597944280349e-12, Number("erfc(5)"), 1e-24);

    [Fact]
    public void Statistics_keep_units()
    {
        var mean = Scalar("mean([1; 2; 3; 4] * 1 m)");
        Assert.Equal(2.5, mean.Magnitude, 12);
        Assert.Equal(Dimensions.Length, mean.Dimension);
        Assert.Equal(2.5, Number("median([4; 1; 3; 2])"), 12);
        Assert.Equal(3, Number("median([5; 1; 3])"), 12);
        Assert.Equal(1.25, Number("var([1; 2; 3; 4])"), 12);                 // population
        Assert.Equal(5.0 / 3, Number("Var([1; 2; 3; 4])"), 12);              // sample
        Assert.Equal(Math.Sqrt(1.25), Number("stdev([1; 2; 3; 4])"), 12);
        Assert.Equal(Math.Sqrt(5.0 / 3), Number("Stdev([1, 2; 3, 4])"), 12);
        Assert.Equal(Dimensions.Length.Pow(2), Scalar("var([1; 3] * 1 m)").Dimension);
        Assert.Equal(4, Number("gmean([2; 8])"), 12);
        Assert.Equal(3, Number("hmean([2; 3; 6])"), 12);                      // 3 / (1/2 + 1/3 + 1/6)
        Assert.Equal(4, Number("mean([1; 2], 3, [4, 5; 6, 7])"), 12);      // every element of every argument
        Fails("mean([1 m; 2 kg])");
        Fails("Stdev(3)");
        Fails("gmean([1; -1])");
    }

    [Fact]
    public void Sorting_by_value_column_and_row()
    {
        Assert.Equal([1, 2, 3], Elements("sort([3; 1; 2])"));
        Assert.Equal([2, 1, 3], Elements("reverse([3; 1; 2])"));
        Assert.Equal([1, 10, 2, 20, 3, 30], Elements("csort([3, 30; 1, 10; 2, 20], 0)"));
        Assert.Equal([1, 2, 3, 10, 20, 30], Elements("rsort([3, 1, 2; 30, 10, 20], 0)"));
        Assert.Equal([2, 20, 1, 10, 3, 30], Elements("reverse([3, 30; 1, 10; 2, 20])"));     // the rows reversed
        Fails("sort([1, 2; 3, 4])");
        Fails("csort([1, 2; 3, 4], 2)");
    }

    [Fact]
    public void Building_and_measuring_matrices()
    {
        Assert.Equal([1, 0, 0, 1], Elements("identity(2)"));
        var augmented = Evaluate("augment([1; 2], [3, 4; 5, 6])").Matrix!;
        Assert.Equal((2, 3), (augmented.Rows, augmented.Columns));
        Assert.Equal([1, 3, 4, 2, 5, 6], augmented.Elements.Select(e => e.Magnitude));
        var stacked = Evaluate("stack([1, 2], [3, 4], [5, 6])").Matrix!;
        Assert.Equal((3, 2), (stacked.Rows, stacked.Columns));
        Assert.Equal([4, 5], Elements("submatrix([1, 2, 3; 4, 5, 6], 1, 1, 0, 1)"));
        Assert.Equal([1, 0, 0, 0, 2, 0, 0, 0, 3], Elements("diag([1; 2; 3])"));
        Assert.Equal(5, Number("tr([1, 2; 3, 4])"), 12);
        Assert.Equal(1, Number("rank([1, 2; 2, 4])"));
        Assert.Equal(2, Number("rank([1, 2; 3, 4])"));
        Assert.Equal(2, Number("rank([1, 2, 3; 4, 5, 6; 7, 8, 9])"));
        var length = Scalar("norme([3; 4] * 1 m)");
        Assert.Equal((5.0, Dimensions.Length), (length.Magnitude, length.Dimension));
        Assert.Equal(6, Number("norm1([1, -2; -3, 4])"), 12);                 // largest column sum
        Assert.Equal(7, Number("normi([1, -2; -3, 4])"), 12);                 // largest row sum
        Assert.Equal([0, 0, 1], Elements("cross([1; 0; 0], [0; 1; 0])"));
        var moment = Evaluate("cross([2; 0; 0] * 1 m, [0; 5; 0] * 1 kN)").Matrix!;
        Assert.Equal(10e3, moment[2, 0].Magnitude, 9);
        Assert.Equal(Scalar("1 m * 1 kN").Dimension, moment[2, 0].Dimension);
        Fails("augment([1; 2], [1; 2; 3])");
        Fails("stack([1, 2], [1, 2, 3])");
        Fails("cross([1; 2], [3; 4])");
        Fails("tr([1, 2])");
    }

    [Fact]
    public void Errors_are_explained()
    {
        Fails("acosh(2 m)");
        Fails("atan2(1 m, 1 s)");
        Fails("gcd(2.5, 5)");
        Fails("Γ(-2)");
        Fails("identity(0)");
    }

    [Theory]
    [InlineData(@"\sinh\left(1\right)", "sinh")]
    [InlineData(@"\sec\left(1\right)", "sec")]
    [InlineData(@"\gcd\left(4,6\right)", "gcd")]
    [InlineData(@"\Gamma\left(5\right)", "Γ")]
    [InlineData(@"\operatorname{atan2}\left(1,1\right)", "atan2")]
    [InlineData(@"\operatorname{mean}\left(\begin{bmatrix}1\\2\end{bmatrix}\right)", "mean")]
    public void The_editor_s_latex_reads_as_the_function(string latex, string name) =>
        Assert.StartsWith(name + "(", LatexTranslator.Translate(latex).Text!.Trim().Replace(" ", ""));

    [Fact]
    public void A_worksheet_s_own_definition_still_wins()
    {
        var scope = new DictionaryScope(new Dictionary<string, Binding>(StringComparer.Ordinal)
        {
            ["mean"] = new VariableBinding(Quantity.Dimensionless(7)),
        });
        var parsed = Parser.ParseExpression("mean + 1");
        Assert.Equal(8, Evaluator.Evaluate(parsed.Node!, scope).Value!.Value.Magnitude);
    }
}
