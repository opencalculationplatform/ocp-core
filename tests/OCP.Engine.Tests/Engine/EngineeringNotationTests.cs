using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Names as engineers write them: subscripts with commas, accented letters, and text values.</summary>
public class EngineeringNotationTests
{
    private static IReadOnlyList<LineResult> Run(params string[] latex) =>
        SheetEvaluator.Evaluate(latex.Select(l => LatexTranslator.Translate(l).Text ?? throw new InvalidOperationException(LatexTranslator.Translate(l).Error!.Message)), UnitPreferences.Si);

    [Theory]
    [InlineData(@"M_{c,Rd}\coloneq 5", "M_c‚Rd:=5")]
    [InlineData(@"W_{pl,y}\coloneq 1", "W_pl‚y:=1")]
    [InlineData(@"\bar{\lambda}_{LT}\coloneq 0.5", "λ̄_LT:=0.5")]
    [InlineData(@"\overline{\lambda}\coloneq 1", "λ̄:=1")]
    [InlineData(@"\hat{x}\coloneq 1", "x̂:=1")]
    public void Engineering_names_are_read(string latex, string text) =>
        Assert.Equal(text, LatexTranslator.Translate(latex).Text);

    [Fact]
    public void They_calculate_like_any_name()
    {
        var lines = Run(@"W_{pl,y}\coloneq 628.4\,\mathrm{cm}^3", @"f_{y}\coloneq 355\,\mathrm{MPa}", @"\gamma_{M0}\coloneq 1",
            @"M_{c,Rd}\coloneq\frac{W_{pl,y}\cdot f_{y}}{\gamma_{M0}}=", @"\bar{\lambda}_{LT}\coloneq 1.48", @"U\coloneq\frac{90\,\mathrm{kN}\cdot\mathrm{m}}{M_{c,Rd}}=");

        Assert.Equal(223_082, lines[3].Value!.Value.Magnitude, 0);
        Assert.Equal(90 / 223.082, lines[5].Value!.Value.Magnitude, 4);
        Assert.All(lines, l => Assert.False(l.HasErrors));
    }

    [Fact]
    public void Text_values_and_conditions_give_a_verdict()
    {
        var lines = Run(@"Section\coloneq\text{""IPE 300""}", @"U\coloneq 1.2", @"Check\coloneq\mathrm{if}\left(U\le 1,\text{""OK""},\text{""NOT OK""}\right)=");

        Assert.Equal("IPE 300", lines[0].Text);
        Assert.Equal("NOT OK", lines[2].Text);
    }

    [Theory]
    [InlineData("M_c‚Rd", "M_{c,Rd}")]
    [InlineData("λ̄_LT", @"\bar{\lambda}_{LT}")]
    [InlineData("γ_M0", @"\gamma_{M0}")]
    [InlineData("σ_x‚Ed", @"\sigma_{x,Ed}")]
    [InlineData("L", "L")]
    public void Names_are_written_back_as_the_editor_writes_them(string name, string latex)
    {
        Assert.Equal(latex, Names.Latex(name));
        Assert.Equal(name, LatexTranslator.Translate(latex + @"\coloneq 1").Text![..^3]);
    }

    [Fact]
    public void An_accent_goes_over_one_letter() =>
        Assert.Contains("one letter", LatexTranslator.Translate(@"\bar{ab}\coloneq 1").Error!.Message);
}
