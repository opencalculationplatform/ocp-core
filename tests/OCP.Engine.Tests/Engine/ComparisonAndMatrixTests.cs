using OCP.Core.Diagnostics;
using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Comparison operators, matrix literals, matrix arithmetic and indexing.</summary>
public class ComparisonAndMatrixTests
{
    private static EvaluationResult Evaluate(string text)
    {
        var parsed = Parser.ParseExpression(text);
        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        return Evaluator.Evaluate(parsed.Node!, DictionaryScope.Empty);
    }

    private static double Number(string text)
    {
        var result = Evaluate(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!.Value.Magnitude;
    }

    private static MatrixValue Matrix(string text)
    {
        var result = Evaluate(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return Assert.IsType<MatrixValue>(result.Result);
    }

    private static Diagnostic Error(string text)
    {
        var result = Evaluate(text);
        Assert.False(result.IsSuccess);
        return result.Diagnostics[0];
    }

    // --- Comparisons ---

    [Theory]
    [InlineData("1 < 2", 1)]
    [InlineData("2 < 1", 0)]
    [InlineData("2 <= 2", 1)]
    [InlineData("3 > 2", 1)]
    [InlineData("2 >= 3", 0)]
    [InlineData("2 == 2", 1)]
    [InlineData("2 != 2", 0)]
    [InlineData("2 ≠ 3", 1)]
    [InlineData("3 ≥ 3", 1)]
    [InlineData("0.1 + 0.2 == 0.3", 1)]        // within the relative tolerance
    [InlineData("0.1 + 0.2 > 0.3", 0)]
    [InlineData("1 + 1 < 1 + 2", 1)]            // comparisons bind loosest
    [InlineData("(1 < 2) + (3 < 4)", 2)]        // true is 1, false is 0
    public void Compares_numbers(string text, double expected) => Assert.Equal(expected, Number(text));

    [Fact]
    public void Compares_quantities_in_any_compatible_units()
    {
        Assert.Equal(1, Number("300 mm < 1 m"));
        Assert.Equal(1, Number("1000 mm == 1 m"));
        Assert.Equal(1, Number("235 MPa >= 235 N/mm^2"));
    }

    [Fact]
    public void Refuses_to_compare_incompatible_units() =>
        Assert.Equal(DiagnosticCode.DimensionMismatch, Error("1 m < 1 kN").Code);

    [Fact]
    public void Chained_comparisons_hold_when_each_comparison_does()
    {
        var parsed = Parser.ParseExpression("1 < 2 < 3");

        Assert.True(parsed.IsSuccess);
        Assert.True(parsed.Node is BinaryExpression { Operator: BinaryOperator.And, IsChain: true });
    }

    [Fact]
    public void Comparisons_work_in_a_worksheet_and_from_latex()
    {
        var results = SheetEvaluator.Evaluate(["σ := 200 MPa", "f := 235 MPa", "σ <= f =", "σ > f ="]);

        Assert.Equal(1, results[2].Value!.Value.Magnitude);
        Assert.Equal(0, results[3].Value!.Value.Magnitude);

        Assert.Equal("a<=b", LatexTranslator.Translate(@"a\le b").Text!.Replace(" ", ""));
        Assert.Equal("a>=b", LatexTranslator.Translate(@"a\geq b").Text!.Replace(" ", ""));
        Assert.Equal("a!=b", LatexTranslator.Translate(@"a\ne b").Text!.Replace(" ", ""));
        Assert.Equal("a<b", LatexTranslator.Translate(@"a\lt b").Text!.Replace(" ", ""));
        Assert.Equal("a==b", LatexTranslator.Translate("a==b").Text);
    }

    // --- Matrices ---

    [Fact]
    public void Builds_matrices_and_vectors_with_units()
    {
        var m = Matrix("[1, 2; 3, 4]");
        Assert.Equal((2, 2), (m.Rows, m.Columns));
        Assert.Equal([1.0, 2, 3, 4], m.Elements.Select(e => e.Magnitude));

        var loads = Matrix("[10 kN; 25 kN; 5 kN]");
        Assert.Equal((3, 1), (loads.Rows, loads.Columns));
        Assert.Equal(25_000, loads[1, 0].Magnitude);
        Assert.Equal(Dimensions.Force, loads[1, 0].Dimension);
    }

    [Fact]
    public void Adds_scales_and_multiplies_matrices()
    {
        Assert.Equal([6.0, 8, 10, 12], Matrix("[1, 2; 3, 4] + [5, 6; 7, 8]").Elements.Select(e => e.Magnitude));
        Assert.Equal([-4.0, -4], Matrix("[1, 2] - [5, 6]").Elements.Select(e => e.Magnitude));
        Assert.Equal([2.0, 4, 6, 8], Matrix("2 * [1, 2; 3, 4]").Elements.Select(e => e.Magnitude));
        Assert.Equal([0.5, 1], Matrix("[1, 2] / 2").Elements.Select(e => e.Magnitude));
        Assert.Equal([-1.0, -2], Matrix("-[1, 2]").Elements.Select(e => e.Magnitude));

        // [1 2; 3 4] [5 6; 7 8] = [19 22; 43 50]
        var product = Matrix("[1, 2; 3, 4] * [5, 6; 7, 8]");
        Assert.Equal([19.0, 22, 43, 50], product.Elements.Select(e => e.Magnitude));

        // A 2 × 2 matrix times a column vector.
        Assert.Equal([5.0, 11], Matrix("[1, 2; 3, 4] * [1; 2]").Elements.Select(e => e.Magnitude));
    }

    [Fact]
    public void A_single_value_goes_to_every_element_as_in_mathcad()
    {
        Assert.Equal([2.0, 3], Matrix("[1, 2] + 1").Elements.Select(e => e.Magnitude));
        Assert.Equal([0.0, -1], Matrix("1 - [1, 2]").Elements.Select(e => e.Magnitude));

        var sum = Matrix("[1 m; 2 m] + 500 mm");
        Assert.Equal((2, 1), (sum.Rows, sum.Columns));
        Assert.Equal([1.5, 2.5], sum.Elements.Select(e => e.Magnitude));
        Assert.Equal(Dimensions.Length, sum[0, 0].Dimension);
    }

    [Fact]
    public void Multiplies_vectors_to_their_dot_product()
    {
        Assert.Equal(32, Number("[1; 2; 3] * [4; 5; 6]"));
        Assert.Equal(32, Number("[1, 2, 3] * [4; 5; 6]"));   // a row times a column

        // Moments of forces about a point: Σ F·a in kN·m.
        var moment = Evaluate("[10 kN; 20 kN] * [2 m; 3 m]");
        Assert.Equal(80_000, moment.Value!.Value.Magnitude);
        Assert.Equal(Dimensions.Force.Multiply(Dimensions.Length), moment.Value.Value.Dimension);
    }

    [Fact]
    public void Indexes_from_zero()
    {
        Assert.Equal(3, Number("[1, 2; 3, 4][1, 0]"));
        Assert.Equal(20, Number("[10; 20; 30][1]"));
        Assert.Equal(30, Number("[10, 20, 30][2]"));

        var results = SheetEvaluator.Evaluate(["v := [4 m; 5 m]", "v[1] ="]);
        Assert.Equal(5, results[1].Value!.Value.Magnitude);
    }

    [Theory]
    [InlineData("[1, 2] + [1, 2, 3]", "sizes differ")]
    [InlineData("[1 m, 2 m] + 1 kN", "not compatible")]
    [InlineData("[1, 2; 3, 4] * [1, 2, 3]", "columns")]
    [InlineData("[1 m, 2 kN] + [1 m, 2 m]", "not compatible")]
    [InlineData("[1 m; 1 s] * [1; 1]", "different units")]
    [InlineData("2 / [1, 2]", "divide by a matrix")]
    [InlineData("[1, 2] < [3, 4]", "single values")]
    [InlineData("[1, 2][2]", "outside the matrix")]
    [InlineData("[1, 2; 3, 4][1]", "row and a column")]
    [InlineData("[1, 2][0.5]", "whole number")]
    [InlineData("[1, 2][-1]", "whole number")]
    [InlineData("[[1, 2], 3]", "single value")]
    public void Explains_invalid_matrix_operations(string text, string fragment) =>
        Assert.Contains(fragment, Error(text).Message);

    [Theory]
    [InlineData("[1, 2; 3]", "same number")]
    [InlineData("[1, 2", "Missing ']'")]
    [InlineData("v[1", "Missing ']'")]
    [InlineData("[]", "Unexpected ']'")]
    public void Rejects_malformed_matrices(string text, string fragment)
    {
        var parsed = Parser.ParseExpression(text);

        Assert.False(parsed.IsSuccess);
        Assert.Contains(fragment, parsed.Error!.Message);
    }

    [Fact]
    public void Matrices_come_from_latex_and_show_as_latex()
    {
        Assert.Equal("[1,2;3,4]", LatexTranslator.Translate(@"\begin{bmatrix}1&2\\3&4\end{bmatrix}").Text);
        Assert.Equal("[a;b]", LatexTranslator.Translate(@"\begin{pmatrix}a\\b\end{pmatrix}").Text);
        Assert.Equal("M[1,0]", LatexTranslator.Translate(@"M\left[1,0\right]").Text);
        // As the formula editor writes M[1,0] typed.
        Assert.Equal("M[1,0]", LatexTranslator.Translate(@"M\left\lbrack1,0\right\rbrack").Text);

        var a = new Region(RegionId.New(), RegionKind.Math, 0, 0, @"F\coloneq\begin{bmatrix}10kN\\25kN\end{bmatrix}");
        var b = new Region(RegionId.New(), RegionKind.Math, 0, 40, "F=");
        var results = new DocumentCalculator(UnitPreferences.Structural).Update(new WorksheetDocument([a, b]));

        Assert.Empty(results[b.Id].Diagnostics);
        var latex = OCP.Engine.Reports.ResultFormatting.ToLatex(results[b.Id].Line, new OCP.Core.Formatting.NumberFormat(4));
        Assert.StartsWith(@"\begin{bmatrix}", latex);
        Assert.Contains(@"\\", latex);
        Assert.Contains("kN", latex);
    }

    [Fact]
    public void A_matrix_definition_that_did_not_change_does_not_recalculate_its_users()
    {
        var sheet = new Sheet();
        sheet.Update(["v := [1; 2]", "w := v * 2", "w ="]);

        sheet.Update(["v := [1; 2]", "w := v * 2", "w ="]);

        Assert.Empty(sheet.LastEvaluatedLines);
    }

    [Fact]
    public void Display_units_apply_to_every_element()
    {
        var results = SheetEvaluator.Evaluate(["v := [1 m; 2 m]", "v = mm", "u := [1 m; 1 s]", "u = mm"]);

        Assert.Empty(results[1].Diagnostics);
        Assert.All(results[1].MatrixUnits!, unit => Assert.Equal("mm", unit.Symbol));
        Assert.Equal(DiagnosticCode.DisplayUnitMismatch, results[3].Diagnostics.Single().Code);
    }
}
