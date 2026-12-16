using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

/// <summary>Protected sections, as Mathcad's locked areas.</summary>
public class ProtectedSectionTests
{
    private static Region Section(double y, double height) => new(RegionId.New(), RegionKind.Section, 0, y, "Checked") { Height = height };

    [Fact]
    public void What_a_protected_section_covers_is_protected()
    {
        var section = Section(100, 200);
        var inside = new Region(RegionId.New(), RegionKind.Math, 0, 150, @"a\coloneq2");
        var outside = new Region(RegionId.New(), RegionKind.Math, 0, 400, @"b\coloneq3");
        var editor = new WorksheetEditor(new WorksheetDocument([section, inside, outside]));
        Assert.False(Sections.IsProtected(editor.Document, inside));

        Assert.True(editor.SetLocked([section.Id], true));
        Assert.True(Sections.IsProtected(editor.Document, editor.Document.Regions[1]));
        Assert.True(Sections.IsProtected(editor.Document, editor.Document.Regions[0]));    // the section itself
        Assert.False(Sections.IsProtected(editor.Document, editor.Document.Regions[2]));

        Assert.True(editor.Undo());
        Assert.False(editor.Document.Regions[0].Locked);
    }

    [Fact]
    public void Protection_is_saved_with_the_worksheet()
    {
        var document = new WorksheetDocument([Section(0, 100) with { Locked = true }]);
        using var stream = new MemoryStream();
        WorksheetFile.Save(document, stream);
        stream.Position = 0;
        Assert.True(WorksheetFile.Load(stream).Document.Regions.Single().Locked);
    }
}
