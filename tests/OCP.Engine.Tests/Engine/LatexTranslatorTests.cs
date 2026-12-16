using OCP.Core.Diagnostics;
using OCP.Engine.Syntax;

namespace OCP.Tests.Engine;

public class LatexTranslatorTests
{
    [Theory]
    [InlineData(@"b\coloneq300mm", "b:=300mm")]
    [InlineData(@"b:=300\,\mathrm{mm}", "b:=300mm")]
    [InlineData(@"w\coloneq25\frac{kN}{m}", "w:=25kN/m")]                   // unit fraction after a number
    [InlineData(@"q\coloneq\frac{5kN}{m^2}", "q:=5kN/m^2")]                  // quantity over a unit
    [InlineData(@"v\coloneq3\frac{m}{s\cdot s}", "v:=3m/s/s")]
    [InlineData(@"r=\frac{kN}{m}", "r=kN/m")]                                // display unit typed as kN/m
    [InlineData(@"p=\frac{kN}{m^2}", "p=kN/m^2")]
    [InlineData(@"M\coloneq\frac{w\cdot L^2}{8}", "M:=(w*L^2)/(8)")]          // an ordinary fraction
    [InlineData(@"I\coloneq\frac{b\cdot h^{3}}{12}", "I:=(b*h^3)/(12)")]
    [InlineData(@"x^{-1}", "x^-1")]
    [InlineData(@"x^{n+1}", "x^(n+1)")]
    [InlineData(@"W_{el}\left(b,h\right)\coloneq\frac{b\cdot h^2}{6}", "W_el(b,h):=(b*h^2)/(6)")]
    [InlineData(@"f_{yd}", "f_yd")]
    [InlineData(@"\sigma_{max}", "σ_max")]
    [InlineData(@"\Delta x", "Δx")]                                           // Greek letters join names
    [InlineData(@"2\pi", "2π")]
    [InlineData(@"\sqrt{x^2+1}", "sqrt(x^2+1)")]
    [InlineData(@"\sqrt[3]{8}", "((8)^(1/(3)))")]
    [InlineData(@"\sin\left(30^{\circ}\right)", "sin (30 deg)")]
    [InlineData(@"\sin\left(30\degree\right)", "sin (30 deg)")]
    [InlineData(@"\max\left(a,b\right)", "max (a,b)")]
    [InlineData(@"\left|x\right|", "abs(x)")]
    [InlineData(@"\left\vert x\right\vert", "abs(x)")]
    [InlineData(@"a\times b\div c", "a*b/c")]
    [InlineData(@"M=\mathrm{kN}\cdot\mathrm{m}", "M=kN*m")]
    [InlineData(@"\sigma=\mathrm{MPa}", "σ=MPa")]
    [InlineData(@"\text{area}\coloneq1", "area:=1")]
    [InlineData(@"x=\placeholder{}", "x=")]
    [InlineData(@"3{,}5", "3.5")]                                             // decimal comma
    [InlineData(@"\operatorname{f}\left(x\right)", "f(x)")]
    [InlineData(@"  a \, + \; b  ", "a+b")]
    [InlineData(@"I_{rect\left(b,h\right)}", "I_rect(b,h)")]                  // call typed inside the subscript
    public void Translates_supported_notation(string latex, string expected)
    {
        var translation = LatexTranslator.Translate(latex);

        Assert.True(translation.IsSuccess, translation.Error?.Message);
        Assert.Equal(expected, translation.Text);
    }

    [Theory]
    [InlineData(@"\infty")]
    [InlineData(@"a\pm b")]
    [InlineData(@"\left\{a\right\}")]
    [InlineData(@"\begin{cases}a\end{cases}")]
    [InlineData(@"|x|")]
    [InlineData(@"x_{a+b}")]
    [InlineData(@"x_{i+1(2)}")]                                               // not a name followed by a call
    [InlineData(@"\frac{1}")]
    [InlineData(@"{a")]
    [InlineData(@"a}")]
    [InlineData(@"x^{}")]
    [InlineData(@"\")]
    public void Reports_unsupported_notation(string latex)
    {
        var translation = LatexTranslator.Translate(latex);

        Assert.False(translation.IsSuccess);
        Assert.Equal(DiagnosticCode.UnsupportedNotation, translation.Error!.Code);
    }

    [Fact]
    public void Rejects_overly_long_and_deeply_nested_input()
    {
        Assert.Equal(DiagnosticCode.ExpressionTooLong,
            LatexTranslator.Translate(new string('1', LatexTranslator.MaxLength + 1)).Error!.Code);
        Assert.Equal(DiagnosticCode.ExpressionTooDeep,
            LatexTranslator.Translate(new string('{', 500) + "1" + new string('}', 500)).Error!.Code);
    }

    [Theory]
    [InlineData(@"\frac{kN}{m}")]            // no number before it: not a quantity
    [InlineData(@"2\cdot\frac{kN}{m}")]
    [InlineData(@"w\coloneq\frac{kN}{m}")]   // after := it is an expression, not a display unit
    public void Keeps_unit_names_as_an_ordinary_fraction_when_no_number_precedes(string latex)
    {
        var translation = LatexTranslator.Translate(latex);

        Assert.Contains("(kN)/(m)", translation.Text);
    }
}
