using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Tests.Engine;

/// <summary>Logarithms as the formula editor writes them: log (base 10), ln, and a base written below log.</summary>
public class LogarithmTests
{
    private static EvaluationResult Evaluate(string latex)
    {
        var translated = LatexTranslator.Translate(latex);
        Assert.True(translated.Text is not null, translated.Error?.Message);
        var parsed = Parser.ParseExpression(translated.Text!);
        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        return Evaluator.Evaluate(parsed.Node!, DictionaryScope.Empty);
    }

    private static double Number(string latex)
    {
        var result = Evaluate(latex);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!.Value.Magnitude;
    }

    [Theory]
    [InlineData(@"\log\left(1000\right)", 3)]
    [InlineData(@"\ln\left(e\right)", 1)]
    [InlineData(@"\log_{2}\left(8\right)", 3)]
    [InlineData(@"\log_2\left(1024\right)", 10)]
    [InlineData(@"\log_{2}64", 6)]
    [InlineData(@"\log_{3}\left(\frac{81}{3}\right)", 3)]
    [InlineData(@"\log_{2}\left(\left(4\right)\cdot 2\right)+1", 4)]
    [InlineData(@"\frac{6}{\log_{2}\left(8\right)}", 2)]
    [InlineData(@"\log_{10}\left(0.01\right)", -2)]
    public void Logarithms_give_their_value(string latex, double expected) =>
        Assert.Equal(expected, Number(latex), 12);

    [Fact]
    public void A_base_below_log_is_its_second_argument()
    {
        Assert.Equal("log(8,2)", LatexTranslator.Translate(@"\log_{2}\left(8\right)").Text!.Replace(" ", ""));
        Assert.Equal(Math.Log(5) / Math.Log(1.5), Number(@"\log_{1.5}\left(5\right)"), 12);
        Assert.Equal(3, Number("log(125, 5)".Replace("log", @"\log")), 12);
    }

    [Theory]
    [InlineData(@"\log_{1}\left(8\right)")]
    [InlineData(@"\log_{0}\left(8\right)")]
    [InlineData(@"\log\left(2\,\mathrm{m}\right)")]
    public void Bad_logarithms_are_errors(string latex) =>
        Assert.False(Evaluate(latex).IsSuccess);
}
