using OCP.Core.Documents;
using OCP.Core.Documents.Editing;

namespace OCP.Tests.Core;

/// <summary>Find and replace: names whole in formulas, text as typed.</summary>
public class FindReplaceTests
{
    private static Region Math(double y, string latex) => new(RegionId.New(), RegionKind.Math, 0, y, latex);

    private static Region Text(double y, string text) => new(RegionId.New(), RegionKind.Text, 0, y, text);

    [Theory]
    [InlineData(@"M\coloneq45\,kN\cdot m", "M", "N", @"N\coloneq45\,kN\cdot m")]                       // the unit m is not M (case)
    [InlineData(@"M_{Ed}\coloneq M\cdot2", "M", "Q", @"M_{Ed}\coloneq Q\cdot2")]                         // M_Ed is another name
    [InlineData(@"\sigma\coloneq\frac{M_{Ed}}{W}", "M_Ed", "M_y", @"\sigma\coloneq\frac{M_{y}}{W}")]
    [InlineData(@"\sigma_{Ed}\coloneq2\cdot\sigma", "σ_Ed", "τ", @"\tau\coloneq2\cdot\sigma")]
    [InlineData(@"Mx\coloneq3\cdot M", "M", "N", @"Mx\coloneq3\cdot N")]
    [InlineData(@"a\coloneq5kN", "kN", "MN", @"a\coloneq5MN")]
    public void A_name_is_found_whole_in_formulas(string latex, string find, string replace, string expected) =>
        Assert.Equal(expected, FindReplace.Replace(Math(0, latex), find, replace, new FindOptions()));

    [Fact]
    public void Commands_are_not_names() =>
        Assert.Equal(@"\frac{x}{b}+\cdot c", FindReplace.Replace(Math(0, @"\frac{a}{b}+\cdot c"), "a", "x", new FindOptions()));

    [Fact]
    public void Text_matches_case_and_words_as_asked()
    {
        var region = Text(0, "Beam B1: the beam and its beams.");
        Assert.Equal("girder B1: the girder and its girders.", FindReplace.Replace(region, "beam", "girder", new FindOptions()));   // as typed, as Word does
        Assert.Equal("Beam B1: the girder and its beams.", FindReplace.Replace(region, "beam", "girder", new FindOptions(MatchCase: true, WholeWords: true)));
    }

    [Fact]
    public void Find_lists_the_regions_in_reading_order_and_respects_where_to_look()
    {
        var below = Math(200, @"F\coloneq2");
        var above = Text(10, "F is the load");
        var document = new WorksheetDocument([below, above, Math(100, @"G\coloneq1")]);
        Assert.Equal([above.Id, below.Id], FindReplace.Find(document, "F", new FindOptions()));
        Assert.Equal([below.Id], FindReplace.Find(document, "F", new FindOptions(InText: false)));
    }

    [Fact]
    public void Replace_all_is_one_undo_step()
    {
        var a = Math(0, @"F\coloneq2");
        var b = Math(40, @"G\coloneq F\cdot3");
        var editor = new WorksheetEditor(new WorksheetDocument([a, b]));
        var contents = editor.Document.Regions.Select(r => (r.Id, Content: FindReplace.Replace(r, "F", "P", new FindOptions())))
            .Where(r => r.Content is not null).ToDictionary(r => r.Id, r => r.Content!);
        Assert.True(editor.ReplaceContents(contents, "Replace F"));
        Assert.Equal(@"G\coloneq P\cdot3", editor.Document.Regions[1].Content);
        Assert.True(editor.Undo());
        Assert.Equal(@"F\coloneq2", editor.Document.Regions[0].Content);
        Assert.Equal(@"G\coloneq F\cdot3", editor.Document.Regions[1].Content);
    }
}
