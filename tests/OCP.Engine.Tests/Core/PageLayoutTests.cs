using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Core;

/// <summary>Paper size, orientation and margins: changed as undo steps, saved, and used by reports.</summary>
public class PageLayoutTests
{
    [Theory]
    [InlineData("A4", 210, 297)]
    [InlineData("A3", 297, 420)]
    [InlineData("A2", 420, 594)]
    [InlineData("A1", 594, 841)]
    [InlineData("A0", 841, 1189)]
    public void Knows_the_A_sizes(string name, double width, double height)
    {
        var page = PageSetup.Default.WithPaper(name);

        Assert.Equal((width, height), (page.WidthMm, page.HeightMm));
        Assert.Equal(name, page.PaperName);
        Assert.Null(page.Validate());
        Assert.Equal(name, page.WithOrientation(landscape: true).PaperName);   // the name holds in landscape too
    }

    [Fact]
    public void Turning_the_page_swaps_width_and_height_and_keeps_the_margins()
    {
        var page = PageSetup.Default with { MarginLeftMm = 30 };

        var landscape = page.WithOrientation(landscape: true);

        Assert.True(landscape.IsLandscape);
        Assert.Equal((297.0, 210.0), (landscape.WidthMm, landscape.HeightMm));
        Assert.Equal(30, landscape.MarginLeftMm);
        Assert.Equal((420.0, 297.0), (landscape.WithPaper("A3").WidthMm, landscape.WithPaper("A3").HeightMm));   // a new size keeps the orientation
    }

    [Fact]
    public void A_custom_size_has_no_name()
    {
        Assert.Null((PageSetup.Default with { WidthMm = 250 }).PaperName);
    }

    [Fact]
    public void Page_changes_are_undo_steps()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());
        editor.Insert(RegionKind.Math, 40, 40, "a:=1");

        Assert.True(editor.SetPageSetup(PageSetup.Default.WithPaper("A3").WithOrientation(true)));
        Assert.False(editor.SetPageSetup(editor.Document.PageSetup));   // no change, no step
        Assert.Equal("Page setup", editor.UndoDescription);

        editor.Undo();
        Assert.Equal(PageSetup.Default, editor.Document.PageSetup);
        Assert.Single(editor.Document.Regions);
        editor.Redo();
        Assert.Equal(420, editor.Document.PageSetup.WidthMm);

        editor.Undo();
        editor.Undo();   // the insert: the page stays as it was then
        Assert.Empty(editor.Document.Regions);
        Assert.Equal(PageSetup.Default, editor.Document.PageSetup);
    }

    [Fact]
    public void Rejects_margins_that_leave_no_room()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());

        Assert.Throws<ArgumentException>(() => editor.SetPageSetup(PageSetup.Default with { MarginLeftMm = 120, MarginRightMm = 80 }));
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void Saves_the_page_and_reports_print_on_it()
    {
        var document = new WorksheetDocument { PageSetup = PageSetup.Default.WithPaper("A1").WithOrientation(true) with { MarginTopMm = 12.5 } };
        using var stream = new MemoryStream();
        WorksheetFile.Save(document, stream);
        stream.Position = 0;

        var loaded = WorksheetFile.Load(stream).Document;
        var report = ReportBuilder.Build(loaded, new DocumentCalculator().Update(loaded), new DateOnly(2026, 10, 30));

        Assert.Equal(document.PageSetup, loaded.PageSetup);
        Assert.Equal(document.PageSetup, report.Page);
    }
}
