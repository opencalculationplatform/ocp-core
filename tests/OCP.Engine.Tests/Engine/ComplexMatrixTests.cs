using System.Numerics;
using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Reports;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Matrices with complex elements: an AC circuit's admittances, solved with lsolve.</summary>
public class ComplexMatrixTests
{
    private static EvaluationResult Evaluate(string text)
    {
        var parsed = Parser.ParseExpression(text);
        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        return Evaluator.Evaluate(parsed.Node!, DictionaryScope.Empty);
    }

    private static Complex[] Elements(string text)
    {
        var result = Evaluate(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        var m = result.Matrix!;
        return Enumerable.Range(0, m.Elements.Count).Select(i => new Complex(m.Elements[i].Magnitude, m.Imaginary(i))).ToArray();
    }

    private static void Same(Complex[] expected, Complex[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Real, actual[i].Real, 10);
            Assert.Equal(expected[i].Imaginary, actual[i].Imaginary, 10);
        }
    }

    private static string Error(string text)
    {
        var result = Evaluate(text);
        Assert.False(result.IsSuccess, text);
        return result.Diagnostics[0].Message;
    }

    [Fact]
    public void Complex_elements_are_kept_and_indexed()
    {
        Same([new(1, 2), new(3, 0)], Elements("[1 + 2i; 3]"));
        Assert.Equal((1, 2), (Evaluate("[1 + 2i; 3][0]").Complex!.Re, Evaluate("[1 + 2i; 3][0]").Complex!.Im));
        Same([new(1, 2), new(3, 0)], Elements("transpose([1 + 2i; 3])"));            // the functions that move elements keep them
        Same([new(3, 0), new(1, 2)], Elements("reverse([1 + 2i; 3])"));
    }

    [Fact]
    public void Arithmetic()
    {
        Same([new(2, 3), new(4, -1)], Elements("[1 + 2i; 3] + [1 + 1i; 1 - 1i]"));
        Same([new(-4, 2), new(0, 6)], Elements("[1 + 2i; 3] * 2i"));                   // × a complex value
        Same([new(0, 10)], Elements("[1i, 2] * [2; 4i]"));                                // a product: 1i·2 + 2·4i
        Same([new(0, -1), new(1, 0)], Elements("[1; 1i] / 1i"));
        Same([new(-1, -2), new(-3, 0)], Elements("-[1 + 2i; 3]"));
    }

    [Fact]
    public void Inverse_det_and_lsolve()
    {
        // [[2, 1i], [−1i, 2]]: det = 4 − 1 = 3, its inverse is [[2, −1i], [1i, 2]] / 3.
        Assert.Equal(3, Evaluate("det([2, 1i; -1i, 2])").Value!.Value.Magnitude, 12);
        Same([new(2.0 / 3, 0), new(0, -1.0 / 3), new(0, 1.0 / 3), new(2.0 / 3, 0)], Elements("[2, 1i; -1i, 2]^-1"));
        Same([new(1, 0), new(0, 1)], Elements("[2, 1i; -1i, 2] * lsolve([2, 1i; -1i, 2], [1; 1i])"));
    }

    [Fact]
    public void An_AC_circuit_is_solved_with_its_units()
    {
        // Two nodes: Y·V = I, admittances in S, currents in A, voltages in V.
        var lines = SheetEvaluator.Evaluate([
            "Y := [0.1 - 0.05j, -0.05; -0.05, 0.1 + 0.02j] * 1 S",
            "I := [1; 0] * 1 A",
            "V := lsolve(Y, I)",
            "Y * V - I =",
            "abs(V) =",
        ], UnitPreferences.Si);
        Assert.All(lines, l => Assert.False(l.HasErrors, string.Join("; ", l.Diagnostics.Select(d => d.Message))));
        var residual = lines[3].Matrix!;
        Assert.All(Enumerable.Range(0, 2), i => Assert.True(Math.Abs(residual.Elements[i].Magnitude) < 1e-12 && Math.Abs(residual.Imaginary(i)) < 1e-12));
        Assert.Equal(Evaluate("1 V").Value!.Value.Dimension, lines[4].Matrix!.Elements[0].Dimension);
        Assert.False(lines[4].Matrix!.HasComplex);                                         // abs element by element: real
    }

    [Fact]
    public void Element_functions_and_display()
    {
        Assert.Equal([3, 0], Evaluate("Re([3 + 4i; 4i])").Matrix!.Elements.Select(e => e.Magnitude));
        Assert.Equal([5, 4], Evaluate("abs([3 + 4i; 4i])").Matrix!.Elements.Select(e => e.Magnitude));
        Same([new(3, -4)], Elements("conj([3 + 4i])"));
        var latex = ResultFormatting.ToLatex(SheetEvaluator.Evaluate(["[3 + 4i; 2] ="], UnitPreferences.Si)[0], new NumberFormat(4))!;
        Assert.Contains("3+4i", latex.Replace(" ", ""));
        var lines = SheetEvaluator.Evaluate(["k := 0..2", "z[k] := k * 1i", "z ="], UnitPreferences.Si);
        Assert.True(lines[2].Matrix!.HasComplex);
    }

    [Fact]
    public void What_takes_real_values_says_so()
    {
        Assert.Contains("complex", Error("max([1 + 1i; 2])"));
        Assert.Contains("complex", Error("sort([1 + 1i; 2])"));
        Assert.Contains("Comparisons", Error("[1i; 2] < 3"));
    }
}
