using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;
using Xunit;

namespace OCP.Tests.Engine;

/// <summary>The ribbon's tool tips show each entry's sample with the answer OCP works out.</summary>
public class TemplateExamplesTests
{
    [Fact]
    public void Every_entry_has_a_real_example()
    {
        var missing = MathTemplates.All.Concat(MathTemplates.Units)
            .Where(t => t.Group != MathTemplates.Greek && TemplateExamples.Of(t) is null)
            .Select(t => $"{t.Group}: {t.Label}").ToList();
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData(@"\sin\left(30\deg\right)=", "sin(30 deg) = 0.5")]
    [InlineData(@"\sqrt{16}=", "√16 = 4")]
    [InlineData(@"2^3=", "2³ = 8")]
    [InlineData(@"2-3=", "2 − 3 = −1")]
    [InlineData(@"a\coloneq2", "a := 2")]
    [InlineData(@"5mm^2=", "5 mm² = 5×10⁻⁶ m²")]
    [InlineData(@"\operatorname{factor}\left(6\cdot t^2+3\cdot t\right)\rightarrow", "factor(6 · t² + 3 · t) → 3 · t · (2 · t + 1)")]
    [InlineData(@"\operatorname{solve}\left(t^2-5\cdot t+6=0,t\right)\rightarrow", "solve(t² − 5 · t + 6 = 0, t) → [2; 3]")]
    [InlineData(@"\begin{bmatrix}1&2\\3&4\end{bmatrix}^{-1}=", "[1, 2; 3, 4]⁻¹ = [−2, 1; 1.5, −0.5]")]
    public void Examples_read_as_written_with_their_answer(string sample, string expected) =>
        Assert.Equal(expected, TemplateExamples.Of(sample));

    [Fact]
    public void A_program_shows_its_lines_and_its_result()
    {
        var program = MathTemplates.All.Single(t => t.Label == "while");
        var example = TemplateExamples.Of(program)!;
        Assert.Contains("while k<100", example);
        Assert.EndsWith("= 128", example);
    }

    [Fact]
    public void Every_entry_has_an_example_to_draw_as_math()
    {
        var missing = MathTemplates.All.Concat(MathTemplates.Units)
            .Where(t => t.Group != MathTemplates.Greek && TemplateExamples.LatexOf(t.Sample) is null)
            .Select(t => $"{t.Group}: {t.Label}").ToList();
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData(@"\int_{0}^{1}\left(x^2\right)\,\mathrm{d}x=", @"\int_{0}^{1}\left(x^2\right)\,\mathrm{d}x= 0.333333")]
    [InlineData(@"t+t\rightarrow", @"t+t\rightarrow 2\cdot t")]
    [InlineData(@"a\coloneq2", @"a\coloneq2")]
    public void The_math_example_is_the_sample_and_the_worksheets_result(string sample, string expected) =>
        Assert.Equal(expected, TemplateExamples.LatexOf(sample));

    [Fact]
    public void A_sample_with_an_error_has_no_example() =>
        Assert.Null(TemplateExamples.Of(@"\frac{1}{0}="));
}
