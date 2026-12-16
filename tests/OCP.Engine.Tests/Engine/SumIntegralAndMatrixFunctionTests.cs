using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Finite sums, numerical integrals, matrix functions and matrix powers.</summary>
public class SumIntegralAndMatrixFunctionTests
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

    private static MatrixValue Matrix(string text)
    {
        var result = Evaluate(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return Assert.IsType<MatrixValue>(result.Result);
    }

    private static string Error(string text)
    {
        var result = Evaluate(text);
        Assert.False(result.IsSuccess);
        return result.Diagnostics[0].Message;
    }

    // --- Sums ---

    [Theory]
    [InlineData("sum(i, 1, 4, i^2)", 30)]
    [InlineData("sum(i, 1, 100, i)", 5050)]
    [InlineData("sum(k, 0, 3, 2^k)", 15)]
    [InlineData("sum(i, 5, 4, i)", 0)]                // an empty sum
    [InlineData("sum(i, -2, 2, i)", 0)]
    [InlineData("2 * sum(i, 1, 3, i) + 1", 13)]
    [InlineData("sum(i, 1, 3, sum(j, 1, i, 1))", 6)]  // nested
    public void Adds_up_terms(string text, double expected) => Assert.Equal(expected, Scalar(text).Magnitude, 9);

    [Fact]
    public void Sums_keep_units_and_index_vectors()
    {
        var results = SheetEvaluator.Evaluate(["F := [10 kN; 25 kN; 5 kN]", "sum(i, 0, rows(F) - 1, F[i]) = kN"]);

        Assert.Empty(results[1].Diagnostics);
        Assert.Equal(40, results[1].DisplayMagnitude!.Value, 9);
    }

    [Fact]
    public void The_index_is_only_bound_inside_the_sum()
    {
        var results = SheetEvaluator.Evaluate(["i := 100", "sum(i, 1, 3, i) =", "i ="]);

        Assert.Equal(6, results[1].Value!.Value.Magnitude);
        Assert.Equal(100, results[2].Value!.Value.Magnitude);
    }

    [Theory]
    [InlineData("sum(i, 1.5, 3, i)", "whole number")]
    [InlineData("sum(i, 1 m, 3, i)", "whole number")]
    [InlineData("sum(i, 1, 3, i * 1 m + (i == 2) * 1 s)", "not compatible")]
    [InlineData("sum(i, 1, 1000000, i)", "at most")]
    public void Explains_invalid_sums(string text, string fragment) => Assert.Contains(fragment, Error(text));

    // --- Integrals ---

    [Theory]
    [InlineData("integral(x, 0, 1, x^2)", 1.0 / 3)]
    [InlineData("integral(x, 0, π, sin(x))", 2)]
    [InlineData("integral(t, 0, 1, exp(t))", 1.718281828459045)]
    [InlineData("integral(x, 1, 0, x)", -0.5)]                   // reversed bounds
    [InlineData("integral(x, 0, 4, sqrt(x))", 16.0 / 3)]         // infinite slope at 0
    [InlineData("integral(x, 2, 2, x)", 0)]
    [InlineData("integral(x, 0, 1, (x < 0.5) * 1)", 0.5)]        // a step inside the interval
    public void Integrates_numerically(string text, double expected) =>
        Assert.Equal(expected, Scalar(text).Magnitude, 8);

    [Fact]
    public void Integrals_combine_units()
    {
        // ∫ w dx over 6 m of a 25 kN/m load: 150 kN.
        var results = SheetEvaluator.Evaluate(["w := 25 kN/m", "integral(x, 0 m, 6 m, w) = kN"]);
        Assert.Empty(results[1].Diagnostics);
        Assert.Equal(150, results[1].DisplayMagnitude!.Value, 8);

        // ∫ x dx over 0..2 m: 2 m².
        var area = Scalar("integral(x, 0 m, 2 m, x)");
        Assert.Equal(2, area.Magnitude, 10);
        Assert.Equal(Dimensions.Area, area.Dimension);
    }

    [Theory]
    [InlineData("integral(x, 0 m, 1 s, x)", "compatible units")]
    [InlineData("integral(x, 0, 1, 1/x)", "not")]                // singular: reported, not approximated
    [InlineData("integral(x, 0, 1, [x, x])", "single value")]
    [InlineData("integral(x, 0, 1, y)", "'y' is not defined")]
    public void Explains_invalid_integrals(string text, string fragment) => Assert.Contains(fragment, Error(text));

    // --- Matrix functions ---

    [Fact]
    public void Transposes_and_counts()
    {
        var t = Matrix("transpose([1, 2, 3; 4, 5, 6])");
        Assert.Equal((3, 2), (t.Rows, t.Columns));
        Assert.Equal([1.0, 4, 2, 5, 3, 6], t.Elements.Select(e => e.Magnitude));
        Assert.Equal(2, Scalar("rows([1, 2, 3; 4, 5, 6])").Magnitude);
        Assert.Equal(3, Scalar("cols([1, 2, 3; 4, 5, 6])").Magnitude);
    }

    [Fact]
    public void Computes_determinants_with_units()
    {
        Assert.Equal(-2, Scalar("det([1, 2; 3, 4])").Magnitude, 12);
        Assert.Equal(0, Scalar("det([1, 2; 2, 4])").Magnitude, 12);
        var d = Scalar("det([2 m, 0 m; 0 m, 3 m])");
        Assert.Equal(6, d.Magnitude, 12);
        Assert.Equal(Dimensions.Area, d.Dimension);
    }

    [Fact]
    public void Inverts_and_raises_matrices()
    {
        var inverse = Matrix("[4, 7; 2, 6]^-1");
        Assert.Equal([0.6, -0.7, -0.2, 0.4], inverse.Elements.Select(e => Math.Round(e.Magnitude, 12)));

        // M M⁻¹ = I
        var identity = Matrix("[4, 7; 2, 6] * [4, 7; 2, 6]^-1");
        Assert.Equal([1.0, 0, 0, 1], identity.Elements.Select(e => Math.Round(e.Magnitude, 12)));

        Assert.Equal([7.0, 10, 15, 22], Matrix("[1, 2; 3, 4]^2").Elements.Select(e => e.Magnitude));
        Assert.Equal([1.0, 0, 0, 1], Matrix("[1, 2; 3, 4]^0").Elements.Select(e => e.Magnitude));

        // A stiffness-like matrix in kN/m inverts to m/kN.
        var flexibility = Matrix("[2 kN/m, 0 kN/m; 0 kN/m, 4 kN/m]^-1");
        Assert.Equal(Dimensions.Length.Divide(Dimensions.Force), flexibility[0, 0].Dimension);
    }

    [Theory]
    [InlineData("det([1, 2, 3])", "square")]
    [InlineData("det([1 m, 2; 3, 4])", "same unit")]
    [InlineData("[1, 2; 2, 4]^-1", "singular")]
    [InlineData("[1, 2; 3, 4]^0.5", "whole power")]
    [InlineData("transpose(3)", "takes a matrix")]
    [InlineData("rows([1, 2], [3])", "takes 1 argument")]
    public void Explains_invalid_matrix_functions(string text, string fragment) => Assert.Contains(fragment, Error(text));

    [Fact]
    public void Special_names_warn_when_redefined()
    {
        var results = SheetEvaluator.Evaluate(["det := 3"]);

        Assert.Equal(DiagnosticCode.HidesBuiltIn, results[0].Diagnostics.Single().Code);
    }

    // --- LaTeX ---

    [Theory]
    [InlineData(@"\sum_{i=1}^{n}\left(i^2\right)", "sum(i,1,n,((i^2)))")]
    [InlineData(@"\sum_{k=0}^{3}2^{k}+1", "sum(k,0,3,(2^(k)))+1")]
    [InlineData(@"\sum^{3}_{j=1}j", "sum(j,1,3,(j))")]
    [InlineData(@"\int_{0}^{1}\left(x^2\right)\,\mathrm{d}x", "integral(x,0,1,((x^2)))")]
    [InlineData(@"\int_{0}^{L}w\,\mathrm{d}x", "integral(x,0,L,(w))")]
    [InlineData(@"\int_{0}^{\pi}\sin\left(\theta\right)\,d\theta", "integral(θ,0,π,(sin (θ)))")]
    [InlineData(@"\int_{a}^{b}x^2+1\,\mathrm{d}x", "integral(x,a,b,(x^2+1))")]   // the integrand runs to the differential
    [InlineData(@"\int_{2}^{4}\left(x\right)\,\mathrm{dx}", "integral(x,2,4,((x)))")]          // the editor's own form when x is typed after the upright d
    [InlineData(@"\int_{2}^{4}\left(x\right)\,\operatorname{d x}", "integral(x,2,4,((x)))")]
    [InlineData(@"\int_{2}^{4}\left(x\right)\,\mathrm{d}\mathrm{x}", "integral(x,2,4,((x)))")]
    [InlineData(@"\det\left(M\right)", "det (M)")]
    [InlineData(@"M^{-1}", "M^-1")]
    public void Translates_sums_integrals_and_matrix_functions(string latex, string expected)
    {
        var translation = LatexTranslator.Translate(latex);

        Assert.True(translation.IsSuccess, translation.Error?.Message);
        Assert.Equal(expected, translation.Text);
    }

    [Theory]
    [InlineData(@"\sum_{i}^{n}i", "index")]
    [InlineData(@"\sum_{i=1}i", "limits")]
    [InlineData(@"\int_{0}^{1}x", "differential")]
    [InlineData(@"\int_{0}^{1}xdx", "differential")]   // dx straight after x reads as d·x, so it is refused
    public void Rejects_incomplete_sums_and_integrals(string latex, string fragment)
    {
        var translation = LatexTranslator.Translate(latex);

        Assert.False(translation.IsSuccess);
        Assert.Contains(fragment, translation.Error!.Message);
    }
}
