using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Results with the values put into their formula: σ := M/W = 45 kN·m / 300 cm³ = 150 MPa.</summary>
public class ShowValuesTests
{
    private static readonly NumberFormat On = new NumberFormat(4) { ShowValues = true };

    private static string? Shown(NumberFormat format, params string[] lines) =>
        ResultFormatting.ToLatex(SheetEvaluator.Evaluate(lines, UnitPreferences.Si)[^1], format);

    [Fact]
    public void Off_by_default_a_result_is_its_value_alone() =>
        Assert.Equal(@"6\,\mathrm{m}^{2}", Shown(new NumberFormat(4), "a := 2 m", "b := 3 m", "a*b ="));

    [Fact]
    public void On_the_formula_shows_with_the_values_then_the_result()
    {
        Assert.Equal(@"\left(2\,\mathrm{m}\right)\cdot \left(3\,\mathrm{m}\right)=6\,\mathrm{m}^{2}", Shown(On, "a := 2 m", "b := 3 m", "a*b ="));
        Assert.Equal(@"\left(-3\right)^{2}+2\cdot \left(-3\right)=3", Shown(On, "x := -3", "x^2 + 2*x ="));
        Assert.Equal(@"\sqrt{2}\cdot \sin\left(2\right)=1.286", Shown(On, "x := 2", "sqrt(x)*sin(x) ="));
    }

    [Fact]
    public void A_definition_that_shows_its_value_shows_the_values_too() =>
        Assert.StartsWith(@"\frac{", Shown(On, "M := 45 kN*m", "W := 300 cm^3", "σ := M/W ="));

    [Theory]
    [InlineData("a =")]                       // a name alone: nothing to put in
    [InlineData("2 m + 3 m =")]               // no names
    public void Nothing_is_added_when_there_are_no_values_to_show(string line) =>
        Assert.DoesNotContain("=", Shown(On, "a := 2 m", line)!);

    [Fact]
    public void A_matrix_value_is_not_put_in() =>
        Assert.Equal(@"\begin{bmatrix}2\\4\end{bmatrix}", Shown(On, "v := [1;2]", "v*2 ="));

    [Fact]
    public void The_setting_is_saved_with_the_worksheet()
    {
        var document = new WorksheetDocument([], DocumentSettings.Default with { ShowValues = true });
        using var stream = new MemoryStream();
        WorksheetFile.Save(document, stream);
        stream.Position = 0;
        Assert.True(WorksheetFile.Load(stream).Document.Settings.ShowValues);
    }
}
