using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

/// <summary>Copying selected regions and pasting them elsewhere.</summary>
public class CopyPasteTests
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");

    [Fact]
    public void Pasted_regions_are_new_ones_placed_together_at_the_point_as_one_step()
    {
        var a = new Region(RegionId.New(), RegionKind.Math, 40, 100, @"a\coloneq 1");
        var b = new Region(RegionId.New(), RegionKind.Math, 200, 140, @"b\coloneq a+1");
        var editor = new WorksheetEditor(new WorksheetDocument([a, b]));

        var pasted = editor.Paste(RegionClipboard.Read(RegionClipboard.Write([a, b])), 60, 400);

        Assert.Equal(2, pasted.Count);
        Assert.DoesNotContain(a.Id, pasted);
        var copies = editor.Document.Regions.Where(r => pasted.Contains(r.Id)).OrderBy(r => r.Y).ToList();
        Assert.Equal([(60.0, 400.0, a.Content), (220.0, 440.0, b.Content)], copies.Select(r => (r.X, r.Y, r.Content)));
        Assert.True(editor.Selection.SetEquals(pasted));

        editor.Undo();
        Assert.Equal(2, editor.Document.Regions.Count);
    }

    [Fact]
    public void Pictures_and_their_format_are_copied_whole()
    {
        var picture = new Region(RegionId.New(), RegionKind.Image, 40, 40, "p.png") { Image = new ImageData("image/png", Png), Width = 50, Height = 30 };
        var text = new Region(RegionId.New(), RegionKind.Text, 40, 90, "Note") { Format = RegionFormat.Default with { Bold = true } };

        var read = RegionClipboard.Read(RegionClipboard.Write([picture, text]));

        Assert.Equal(Png, read.Single(r => r.Kind == RegionKind.Image).Image!.Bytes);
        Assert.True(read.Single(r => r.Kind == RegionKind.Text).Format.Bold);
    }

    [Fact]
    public void A_pasted_input_table_is_a_table_of_its_own()
    {
        var first = new Region(RegionId.New(), RegionKind.Math, 40, 40, "x") { Input = new InputColumn("t1", 0) };
        var second = new Region(RegionId.New(), RegionKind.Math, 100, 40, "y") { Input = new InputColumn("t1", 1) };
        var editor = new WorksheetEditor(new WorksheetDocument([first, second]));

        var pasted = editor.Paste([first, second], 40, 300);

        var tables = editor.Document.Regions.Where(r => pasted.Contains(r.Id)).Select(r => r.Input!.Table).Distinct().ToList();
        Assert.Single(tables);
        Assert.NotEqual("t1", tables[0]);
    }

    [Fact]
    public void Other_programs_get_the_formulas_as_text() =>
        Assert.Equal(@"a\coloneq 1" + Environment.NewLine + "Note", RegionClipboard.Text([
            new Region(RegionId.New(), RegionKind.Text, 40, 90, "Note"),
            new Region(RegionId.New(), RegionKind.Math, 40, 40, @"a\coloneq 1"),
        ]));
}
