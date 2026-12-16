using OCP.Core.Diagnostics;
using OCP.Engine;
using OCP.Engine.Evaluation;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>matrow and matcol, numbered as Mathcad's ORIGIN says.</summary>
public class MatrixRowTests
{
    private static MatrixValue Matrix(string text)
    {
        var result = ExpressionEngine.Evaluate(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return Assert.IsType<MatrixValue>(result.Result);
    }

    [Fact]
    public void Takes_one_row_or_column()
    {
        var row = Matrix("matrow([1, 2; 3, 4], 1)");
        Assert.Equal((1, 2), (row.Rows, row.Columns));
        Assert.Equal([3.0, 4], row.Elements.Select(e => e.Magnitude));

        var column = Matrix("matcol([1, 2; 3, 4], 0)");
        Assert.Equal((2, 1), (column.Rows, column.Columns));
        Assert.Equal([1.0, 3], column.Elements.Select(e => e.Magnitude));
    }

    [Fact]
    public void Follows_origin_and_keeps_units()
    {
        var lines = SheetEvaluator.Evaluate(["ORIGIN := 1", "M := [1 kN, 2 kN; 3 kN, 4 kN]", "max(matrow(M, 1)) ="]);

        Assert.Equal(2000, lines[2].Value!.Value.Magnitude, 9);
    }

    [Theory]
    [InlineData("matrow([1, 2], 1)", "numbered from 0")]
    [InlineData("matcol([1, 2], 2)", "numbered from 0")]
    [InlineData("matrow([1, 2], 0.5)", "whole number")]
    [InlineData("matrow(1, 0)", "matrix or a vector")]
    [InlineData("matrow([1, 2])", "takes a matrix and a row number")]
    public void Explains_what_is_wrong(string text, string fragment) =>
        Assert.Contains(fragment, ExpressionEngine.Evaluate(text).Diagnostics[0].Message);
}
