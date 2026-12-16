using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

/// <summary>Hyperlinks: only what cannot run code is followed.</summary>
public class HyperlinkTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "calcs");

    [Theory]
    [InlineData("https://example.com/ec2", LinkKind.Web)]
    [InlineData("http://example.com", LinkKind.Web)]
    [InlineData("#Loads", LinkKind.Heading)]
    [InlineData("beam.ocp", LinkKind.Worksheet)]
    [InlineData("old/column.mcdx", LinkKind.Worksheet)]
    [InlineData("drawings/B1.pdf", LinkKind.Document)]
    [InlineData("loads.xlsx", LinkKind.Document)]
    [InlineData("setup.exe", LinkKind.Refused)]
    [InlineData("run.bat", LinkKind.Refused)]
    [InlineData("script.ps1", LinkKind.Refused)]
    [InlineData("javascript:alert(1)", LinkKind.Refused)]
    [InlineData("mailto:a@b.c", LinkKind.Refused)]
    [InlineData(@"\\server\share\a.pdf", LinkKind.Refused)]
    [InlineData("#", LinkKind.Refused)]
    [InlineData("", LinkKind.Refused)]
    public void Only_web_pages_worksheets_documents_and_headings_are_followed(string link, LinkKind expected) =>
        Assert.Equal(expected, Hyperlinks.Resolve(link, Folder).Kind);

    [Fact]
    public void A_relative_file_is_found_beside_the_worksheet()
    {
        Assert.Equal(Path.Combine(Folder, "drawings", "B1.pdf"), Hyperlinks.Resolve("drawings/B1.pdf", Folder).Target);
        Assert.Equal(LinkKind.Refused, Hyperlinks.Resolve("drawings/B1.pdf", null).Kind);   // an unsaved worksheet has no folder
        Assert.Equal("Loads", Hyperlinks.Resolve("# Loads ", Folder).Target);
    }

    [Fact]
    public void A_link_is_set_as_one_undo_step_and_saved()
    {
        var text = new Region(RegionId.New(), RegionKind.Text, 0, 0, "Eurocode 2");
        var editor = new WorksheetEditor(new WorksheetDocument([text]));
        Assert.True(editor.SetLink([text.Id], " https://example.com/ec2 "));
        Assert.Equal("https://example.com/ec2", editor.Document.Regions[0].Link);

        using var stream = new MemoryStream();
        WorksheetFile.Save(editor.Document, stream);
        stream.Position = 0;
        Assert.Equal("https://example.com/ec2", WorksheetFile.Load(stream).Document.Regions[0].Link);

        Assert.True(editor.SetLink([text.Id], null));
        Assert.Null(editor.Document.Regions[0].Link);
        Assert.True(editor.Undo());
        Assert.NotNull(editor.Document.Regions[0].Link);
    }
}
