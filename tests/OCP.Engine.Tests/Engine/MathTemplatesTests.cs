using OCP.Core.Documents;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Every template the ribbon inserts must be something the engine reads and evaluates.</summary>
public class MathTemplatesTests
{
    public static TheoryData<string, string> Samples()
    {
        var data = new TheoryData<string, string>();
        foreach (var template in MathTemplates.All.Concat(MathTemplates.Units))
            data.Add($"{template.Group}: {template.Label}", template.Sample);
        return data;
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Each_sample_translates_and_evaluates_without_problems(string template, string sample)
    {
        // A program is read line by line; each line is a formula like any other.
        var translation = OCP.Engine.Worksheet.ProgramLatex.IsProgram(sample)
            ? new LatexTranslation(OCP.Engine.Worksheet.ProgramLatex.Text(sample), null)
            : LatexTranslator.Translate(sample);
        Assert.True(translation.IsSuccess, $"{template}: {translation.Error?.Message}");

        var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, sample);
        var result = new DocumentCalculator().Update(new WorksheetDocument([region]))[region.Id];

        Assert.True(result.Diagnostics.Count == 0, $"{template} ({translation.Text}): {string.Join("; ", result.Diagnostics.Select(d => d.Message))}");
    }

    [Fact]
    public void Each_template_is_used_in_its_own_sample()
    {
        foreach (var template in MathTemplates.All.Concat(MathTemplates.Units))
        {
            // A loop's block may be the second line of a sample's program.
            var fixedPart = template.Latex.Split(@"\placeholder{}")[0].Replace(OCP.Engine.Worksheet.ProgramLatex.Begin, "");
            Assert.True(fixedPart.Length == 0 || template.Sample.Contains(fixedPart, StringComparison.Ordinal), template.Label);
        }
    }

    [Fact]
    public void Lists_defined_names_in_reading_order_once_each()
    {
        Region Math(double y, string latex) => new(RegionId.New(), RegionKind.Math, 0, y, latex);
        var document = new WorksheetDocument(
        [
            Math(80, @"\sigma\coloneq\frac{M}{W}"),
            Math(0, @"b\coloneq300mm"),
            Math(40, @"W_{el}\left(b,h\right)\coloneq\frac{b\cdot h^2}{6}"),
            Math(120, "b="),
            Math(160, @"b\coloneq400mm"),
            new Region(RegionId.New(), RegionKind.Text, 0, 200, @"x\coloneq1"),
        ]);

        var names = MathTemplates.DefinedNames(document);

        Assert.Equal(["b", "W_el", "σ"], names.Select(n => n.Name));
        Assert.Equal("b", names[0].Latex);
        Assert.Equal(@"W_{el}\left(\placeholder{},\placeholder{}\right)", names[1].Latex);
        Assert.Equal(@"\sigma", names[2].Latex);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 1)]
    [InlineData(1, 1)]
    public void The_matrix_grid_inserts_an_empty_matrix_that_fills_in_as_any(int rows, int columns)
    {
        var latex = MathTemplates.MatrixLatex(rows, columns);
        Assert.Equal(rows * columns, latex.Split(@"\placeholder{}").Length - 1);
        // Filled with numbers, it is a matrix of that size.
        var filled = latex.Replace(@"\placeholder{}", "1") + "=";
        var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, filled);
        var line = new DocumentCalculator().Update(new WorksheetDocument([region]))[region.Id].Line!;
        Assert.False(line.HasErrors);
        Assert.Equal((rows, columns), (line.Matrix?.Rows ?? 1, line.Matrix?.Columns ?? 1));
    }
}
