using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Mathcad's text functions, error(S), and the lookups in tables of values.</summary>
public class TextFunctionTests
{
    private static EvaluationResult Evaluate(string text)
    {
        var parsed = Parser.ParseExpression(text);
        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        return Evaluator.Evaluate(parsed.Node!, DictionaryScope.Empty);
    }

    private static string Text(string expression)
    {
        var result = Evaluate(expression);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Text!;
    }

    private static double Number(string expression)
    {
        var result = Evaluate(expression);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!.Value.Magnitude;
    }

    private static double[] Elements(string expression)
    {
        var result = Evaluate(expression);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Matrix!.Elements.Select(e => e.Magnitude).ToArray();
    }

    private static string Error(string expression)
    {
        var result = Evaluate(expression);
        Assert.False(result.IsSuccess, expression);
        return result.Diagnostics[0].Message;
    }

    [Fact]
    public void Texts_are_joined_cut_measured_and_searched()
    {
        Assert.Equal("HEB 300", Text("concat(\"HEB\", \" \", num2str(300))"));
        Assert.Equal("HEB", Text("substr(\"HEB 300\", 0, 3)"));
        Assert.Equal("300", Text("substr(\"HEB 300\", 4, 10)"));          // past the end: what there is
        Assert.Equal("", Text("substr(\"HEB\", 7, 2)"));
        Assert.Equal(7, Number("strlen(\"HEB 300\")"));
        Assert.Equal(4, Number("search(\"HEB 300\", \"300\", 0)"));
        Assert.Equal(-1, Number("search(\"HEB 300\", \"IPE\", 0)"));
        Assert.Equal(-1, Number("search(\"aXa\", \"X\", 2)"));             // only from the starting position
        Assert.Equal(1, Number("IsString(\"S355\")"));
        Assert.Equal(0, Number("IsString(3)"));
    }

    [Fact]
    public void Numbers_and_texts_convert()
    {
        Assert.Equal("2.5", Text("num2str(2.5)"));
        Assert.Equal("0.3", Text("num2str(0.1 + 0.2)"));
        Assert.Equal("-1E-05", Text("num2str(-0.00001)"));
        Assert.Equal(2.5, Number("str2num(\" 2.5 \")"));
        Assert.Equal(2.5, Number("str2num(\"2,5\")"));                     // a decimal comma
        Assert.Equal(1200, Number("str2num(\"1.2e3\")"));
        Assert.Equal([83, 51], Elements("str2vec(\"S3\")"));
        Assert.Equal("S3", Text("vec2str([83; 51])"));
        Assert.Equal("😀", Text("vec2str(str2vec(\"😀\"))"));
        Assert.Contains("divide a value by its unit", Error("num2str(3 m)"));
        Assert.Contains("found no number", Error("str2num(\"abc\")"));
        Assert.Contains("takes a text", Error("strlen(3)"));
        Error("vec2str([65.5])");
    }

    [Fact]
    public void Error_shows_the_worksheet_s_own_message()
    {
        Assert.Equal("Section fails", Error("error(\"Section fails\")"));
        // Only when it is reached: an if takes the branch that applies.
        Assert.Equal(0.8, Number("if(0.8 <= 1, 0.8, error(\"Section fails\"))"));
        Assert.Equal("Section fails", Error("if(1.2 <= 1, 1.2, error(\"Section fails\"))"));
    }

    [Fact]
    public void Texts_work_in_a_worksheet_with_definitions()
    {
        var lines = SheetEvaluator.Evaluate(["h := 300", "S := concat(\"HEB \", num2str(h))", "n := strlen(S)", "S", "n"], UnitPreferences.Si);
        Assert.All(lines, l => Assert.Empty(l.Diagnostics));
        Assert.Equal("HEB 300", lines[3].Text);
        Assert.Equal(7, lines[4].Value!.Value.Magnitude);
    }

    [Fact]
    public void Lookups_find_values_in_tables()
    {
        Assert.Equal([1], Elements("match(300, [200; 300; 400])"));
        Assert.Equal([0, 2], Elements("match(5, [5; 1; 5])"));               // every place it is
        Assert.Equal([1, 0], Elements("match(3, [1, 2; 3, 4])"));            // row and column, in a matrix
        Assert.Equal([11], Elements("lookup(300, [200; 300], [8; 11])"));
        Assert.Equal([11], Elements("vlookup(300, [200, 8; 300, 11], 1)"));
        Assert.Equal([11], Elements("hlookup(8, [200, 8; 300, 11], 1)"));
        Assert.Equal([300], Elements("vlookup(0.3 m, [200, 300; 300, 400] * 1 mm, 0) / 1 mm"));   // in compatible units
        Assert.Contains("did not find", Error("match(7, [1; 2])"));
        Error("vlookup(300, [200, 8; 300, 11], 2)");
        Error("lookup(1, [1; 2], [1; 2; 3])");
    }

    [Fact]
    public void Lookups_count_from_ORIGIN()
    {
        var lines = SheetEvaluator.Evaluate(["ORIGIN := 1", "match(300, [200; 300])", "vlookup(300, [200, 8; 300, 11], 2)"], UnitPreferences.Si);
        Assert.Equal(2, lines[1].Matrix!.Elements[0].Magnitude);
        Assert.Equal(11, lines[2].Matrix!.Elements[0].Magnitude);
    }

    [Theory]
    [InlineData(@"\operatorname{concat}\left(\text{""a""},\text{""b""}\right)", "concat")]
    [InlineData(@"\operatorname{vlookup}\left(1,\begin{bmatrix}1&2\end{bmatrix},1\right)", "vlookup")]
    public void The_editor_s_latex_reads_as_the_function(string latex, string name) =>
        Assert.StartsWith(name + "(", LatexTranslator.Translate(latex).Text!.Replace(" ", ""));
}
