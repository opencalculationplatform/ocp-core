using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Reports;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Matrices that hold texts: tables of section names beside their sizes.</summary>
public class TextMatrixTests
{
    // A section table: name, height in mm, flange width in mm.
    private const string Table = "T := [\"HEB 200\", 200 mm, 200 mm; \"HEB 300\", 300 mm, 300 mm; \"IPE 300\", 300 mm, 150 mm]";

    private static IReadOnlyList<LineResult> Sheet(params string[] lines) => SheetEvaluator.Evaluate([Table, .. lines], UnitPreferences.Si);

    private static LineResult Last(params string[] lines)
    {
        var result = Sheet(lines)[^1];
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result;
    }

    private static string Error(params string[] lines)
    {
        var result = Sheet(lines)[^1];
        Assert.True(result.HasErrors);
        return result.Diagnostics.First(d => d.IsError).Message;
    }

    [Fact]
    public void A_table_holds_texts_and_values_side_by_side()
    {
        var lines = Sheet("T[1, 0] =", "T[1, 1] =", "rows(T) =");
        Assert.All(lines, l => Assert.False(l.HasErrors, string.Join("; ", l.Diagnostics.Select(d => d.Message))));
        Assert.Equal("HEB 300", lines[1].Text);
        Assert.Equal(0.3, lines[2].Value!.Value.Magnitude, 12);
        Assert.Equal(3, lines[3].Value!.Value.Magnitude);
    }

    [Fact]
    public void Values_are_looked_up_by_name()
    {
        var h = Last("h := vlookup(\"HEB 300\", T, 1)[0]", "h =");
        Assert.Equal(0.3, h.Value!.Value.Magnitude, 12);
        Assert.Equal([2], Last("match(\"IPE 300\", matcol(T, 0)) =").Matrix!.Elements.Select(e => e.Magnitude));   // the third row, from 0
        // Two sections are 300 mm high.
        var names = Last("vlookup(300 mm, submatrix(T, 0, 2, 1, 1), 0) =").Matrix!;
        Assert.Equal(2, names.Rows);
        var found = Last("lookup(\"HEB 200\", matcol(T, 0), matcol(T, 2)) =").Matrix!;
        Assert.Equal(0.2, found.Elements[0].Magnitude, 12);
        var section = Last("vlookup(300 mm, augment(matcol(T, 1), matcol(T, 0)), 1) =").Matrix!;
        Assert.Equal("HEB 300", section.TextAt(0));
        Assert.Equal("IPE 300", section.TextAt(1));
        Assert.Contains("did not find", Error("vlookup(\"HEA 100\", T, 1) ="));
    }

    [Fact]
    public void Moving_elements_keeps_the_texts()
    {
        Assert.Equal("HEB 300", Last("transpose(T)[0, 1] =").Text);
        Assert.Equal("IPE 300", Last("reverse(T)[0, 0] =").Text);
        Assert.Equal("HEB 300", Last("submatrix(T, 1, 2, 0, 0)[0] =").Text);
        Assert.Equal("IPE 300", Last("csort(T, 2)[0, 0] =").Text);                 // by flange width
        Assert.Equal("IPE 300", Last("csort(reverse(T), 0)[2, 0] =").Text);        // by name
        Assert.Equal("x", Last("stack(matrow(T, 0), [\"x\", 1 mm, 1 mm])[1, 0] =").Text);
        Assert.Contains("all values or all texts", Error("rsort(T, 0) ="));
    }

    [Fact]
    public void Arithmetic_on_a_table_of_texts_is_refused_clearly()
    {
        Assert.Contains("holds texts", Error("T * 2 ="));
        Assert.Contains("holds texts", Error("-T ="));
        Assert.Contains("holds texts", Error("max(T) ="));
        Assert.Contains("holds texts", Error("det(submatrix(T, 0, 1, 0, 1)) ="));
        // The values of the table still calculate once taken out of it.
        Assert.Equal(0.6, Last("submatrix(T, 0, 2, 1, 1)[1] * 2 =").Value!.Value.Magnitude, 12);
        Assert.Equal(0.3, Last("max(submatrix(T, 0, 2, 1, 1)) =").Value!.Value.Magnitude, 12);
    }

    [Fact]
    public void Several_names_take_texts_and_values()
    {
        var lines = SheetEvaluator.Evaluate(["[name, h] := [\"HEB 300\", 300 mm]", "name =", "h ="], UnitPreferences.Si);
        Assert.Equal("HEB 300", lines[1].Text);
        Assert.Equal(0.3, lines[2].Value!.Value.Magnitude, 12);
    }

    [Fact]
    public void A_table_of_texts_is_shown_with_its_texts()
    {
        var line = Last("T =");
        var latex = ResultFormatting.ToLatex(line, new NumberFormat(4))!;
        Assert.Contains(@"\text{", latex);
        Assert.Contains("HEB 300", latex);
        Assert.StartsWith(@"\begin{bmatrix}", latex);
    }

    [Fact]
    public void The_editor_writes_a_table_of_texts()
    {
        var text = LatexTranslator.Translate(@"T\coloneq\begin{bmatrix}\text{""HEB 200""}&200\,\mathrm{mm}\\\text{""HEB 300""}&300\,\mathrm{mm}\end{bmatrix}").Text!;
        var lines = SheetEvaluator.Evaluate([text, "vlookup(\"HEB 300\", T, 1)[0] ="], UnitPreferences.Si);
        Assert.False(lines[1].HasErrors, string.Join("; ", lines[1].Diagnostics.Select(d => d.Message)));
        Assert.Equal(0.3, lines[1].Value!.Value.Magnitude, 12);
    }
}
