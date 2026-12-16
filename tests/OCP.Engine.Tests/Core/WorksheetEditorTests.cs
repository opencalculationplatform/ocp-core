using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

public class WorksheetEditorTests
{
    private static (WorksheetEditor Editor, RegionId A, RegionId B, RegionId C) ThreeRegions()
    {
        var a = new Region(RegionId.New(), RegionKind.Math, 40, 40, @"a\coloneq1");
        var b = new Region(RegionId.New(), RegionKind.Math, 40, 80, @"b\coloneq2");
        var c = new Region(RegionId.New(), RegionKind.Text, 300, 40, "note");
        return (new WorksheetEditor(new WorksheetDocument([a, b, c])), a.Id, b.Id, c.Id);
    }

    private static Region Get(WorksheetEditor editor, RegionId id) => editor.Document.Regions.Single(r => r.Id == id);

    // --- Selection ---

    [Fact]
    public void Selects_replaces_adds_and_toggles()
    {
        var (editor, a, b, c) = ThreeRegions();

        editor.Select([a]);
        Assert.Equal([a], editor.Selection);
        editor.Select([b], SelectionMode.Add);
        Assert.Equal(new HashSet<RegionId> { a, b }, editor.Selection);
        editor.Select([a, c], SelectionMode.Toggle);
        Assert.Equal(new HashSet<RegionId> { b, c }, editor.Selection);
        editor.Select([c]);
        Assert.Equal([c], editor.Selection);
        editor.SelectAll();
        Assert.Equal(3, editor.Selection.Count);
        editor.ClearSelection();
        Assert.Empty(editor.Selection);
    }

    [Fact]
    public void Ignores_unknown_ids_when_selecting()
    {
        var (editor, a, _, _) = ThreeRegions();

        editor.Select([a, RegionId.New()]);

        Assert.Equal([a], editor.Selection);
    }

    [Fact]
    public void Selecting_is_not_an_undo_step_and_does_not_change_the_revision()
    {
        var (editor, a, _, _) = ThreeRegions();

        editor.Select([a]);

        Assert.False(editor.CanUndo);
        Assert.Equal(0, editor.Revision);
    }

    // --- Insert and delete ---

    [Fact]
    public void Inserts_a_region_and_selects_it()
    {
        var (editor, _, _, _) = ThreeRegions();

        var id = editor.Insert(RegionKind.Math, 100, 200, "x=");

        var region = Get(editor, id);
        Assert.Equal((RegionKind.Math, 100.0, 200.0, "x="), (region.Kind, region.X, region.Y, region.Content));
        Assert.Equal([id], editor.Selection);
        Assert.Equal("Insert", editor.UndoDescription);
    }

    [Fact]
    public void Insert_keeps_positions_on_the_worksheet()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());

        var id = editor.Insert(RegionKind.Text, -50, 2e9);

        Assert.Equal((0.0, WorksheetFile.MaxCoordinate), (Get(editor, id).X, Get(editor, id).Y));
    }

    [Fact]
    public void Deletes_the_selection_or_given_regions()
    {
        var (editor, a, b, c) = ThreeRegions();
        editor.Select([a, b]);

        Assert.True(editor.Delete());
        Assert.Equal([c], editor.Document.Regions.Select(r => r.Id));
        Assert.Empty(editor.Selection);

        Assert.True(editor.Delete([c]));
        Assert.Empty(editor.Document.Regions);
    }

    [Fact]
    public void Deleting_nothing_records_nothing()
    {
        var (editor, _, _, _) = ThreeRegions();

        Assert.False(editor.Delete());                    // empty selection
        Assert.False(editor.Delete([RegionId.New()]));    // unknown id
        Assert.False(editor.CanUndo);
    }

    // --- Move, resize, format ---

    [Fact]
    public void Moves_the_selected_regions_together()
    {
        var (editor, a, b, c) = ThreeRegions();
        editor.Select([a, b]);

        Assert.True(editor.Move(20, -10));

        Assert.Equal((60.0, 30.0), (Get(editor, a).X, Get(editor, a).Y));
        Assert.Equal((60.0, 70.0), (Get(editor, b).X, Get(editor, b).Y));
        Assert.Equal((300.0, 40.0), (Get(editor, c).X, Get(editor, c).Y));
        Assert.Equal(new HashSet<RegionId> { a, b }, editor.Selection);   // still selected
    }

    [Fact]
    public void Moving_stops_at_the_edge_of_the_worksheet()
    {
        var (editor, a, _, _) = ThreeRegions();

        editor.Move(-1000, -1000, [a]);

        Assert.Equal((0.0, 0.0), (Get(editor, a).X, Get(editor, a).Y));
    }

    [Fact]
    public void A_move_that_changes_nothing_is_not_recorded()
    {
        var (editor, a, _, _) = ThreeRegions();

        Assert.False(editor.Move(0, 0, [a]));
        Assert.False(editor.Move(10, 10, [RegionId.New()]));
        Assert.False(editor.Move(10, 10));     // empty selection
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void Rejects_a_move_by_a_non_finite_offset()
    {
        var (editor, a, _, _) = ThreeRegions();

        Assert.Throws<ArgumentException>(() => editor.Move(double.NaN, 0, [a]));
    }

    [Fact]
    public void Resizes_and_clears_a_size()
    {
        var (editor, _, _, c) = ThreeRegions();

        Assert.True(editor.Resize(c, 320, null));
        Assert.Equal(320, Get(editor, c).Width);

        Assert.True(editor.Resize(c, null, null));
        Assert.Null(Get(editor, c).Width);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.PositiveInfinity)]
    public void Rejects_an_invalid_size(double width)
    {
        var (editor, _, _, c) = ThreeRegions();

        Assert.Throws<ArgumentOutOfRangeException>(() => editor.Resize(c, width, null));
    }

    [Fact]
    public void Sets_the_format_of_the_selection()
    {
        var (editor, a, b, c) = ThreeRegions();
        editor.Select([a, c]);
        var bold = new RegionFormat(14, Bold: true);

        Assert.True(editor.SetFormat(bold));

        Assert.Equal(bold, Get(editor, a).Format);
        Assert.Equal(RegionFormat.Default, Get(editor, b).Format);
        Assert.Equal(bold, Get(editor, c).Format);
        Assert.Throws<ArgumentException>(() => editor.SetFormat(new RegionFormat(200)));
    }

    // --- Content ---

    [Fact]
    public void Typing_into_one_region_is_a_single_undo_step()
    {
        var (editor, a, _, _) = ThreeRegions();

        editor.SetContent(a, @"a\coloneq1");      // unchanged: nothing recorded
        editor.SetContent(a, @"a\coloneq12");
        editor.SetContent(a, @"a\coloneq123");
        editor.EndContentEditing();

        Assert.Equal(@"a\coloneq123", Get(editor, a).Content);
        Assert.True(editor.Undo());
        Assert.Equal(@"a\coloneq1", Get(editor, a).Content);   // back to before the session
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void A_new_session_or_another_region_starts_a_new_undo_step()
    {
        var (editor, a, b, _) = ThreeRegions();

        editor.SetContent(a, @"a\coloneq5");
        editor.SetContent(b, @"b\coloneq6");      // another region
        editor.SetContent(b, @"b\coloneq7");
        editor.EndContentEditing();
        editor.SetContent(b, @"b\coloneq8");      // new session on the same region

        editor.Undo();
        Assert.Equal(@"b\coloneq7", Get(editor, b).Content);
        editor.Undo();
        Assert.Equal(@"b\coloneq2", Get(editor, b).Content);
        editor.Undo();
        Assert.Equal(@"a\coloneq1", Get(editor, a).Content);
    }

    [Fact]
    public void Another_edit_ends_the_content_session()
    {
        var (editor, a, _, _) = ThreeRegions();

        editor.SetContent(a, @"a\coloneq5");
        editor.Move(10, 0, [a]);
        editor.SetContent(a, @"a\coloneq6");

        editor.Undo();
        Assert.Equal((@"a\coloneq5", 50.0), (Get(editor, a).Content, Get(editor, a).X));
    }

    [Fact]
    public void Rejects_content_over_the_file_limit()
    {
        var (editor, a, _, _) = ThreeRegions();

        Assert.Throws<ArgumentException>(() => editor.SetContent(a, new string('x', WorksheetFile.MaxContentLength + 1)));
        Assert.Throws<ArgumentException>(() => editor.Insert(RegionKind.Text, 0, 0, new string('x', WorksheetFile.MaxContentLength + 1)));
    }

    [Fact]
    public void Content_of_an_unknown_region_changes_nothing()
    {
        var (editor, _, _, _) = ThreeRegions();

        Assert.False(editor.SetContent(RegionId.New(), "x"));
        Assert.False(editor.CanUndo);
    }

    // --- Undo and redo ---

    [Fact]
    public void Undo_and_redo_restore_regions_and_selection()
    {
        var (editor, a, b, _) = ThreeRegions();
        editor.Select([a]);
        var original = editor.Document.Regions.ToList();

        editor.Delete();
        Assert.Equal("Delete region", editor.UndoDescription);

        Assert.True(editor.Undo());
        Assert.Equal(original, editor.Document.Regions);
        Assert.Equal([a], editor.Selection);
        Assert.Equal("Delete region", editor.RedoDescription);

        Assert.True(editor.Redo());
        Assert.DoesNotContain(editor.Document.Regions, r => r.Id == a);
        Assert.Empty(editor.Selection);
        Assert.Contains(editor.Document.Regions, r => r.Id == b);
    }

    [Fact]
    public void A_new_edit_clears_redo()
    {
        var (editor, a, _, _) = ThreeRegions();
        editor.Move(10, 0, [a]);
        editor.Undo();
        Assert.True(editor.CanRedo);

        editor.Move(0, 10, [a]);

        Assert.False(editor.CanRedo);
        Assert.False(editor.Redo());
    }

    [Fact]
    public void Undo_of_an_insert_removes_the_region_from_the_selection()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());
        editor.Insert(RegionKind.Math, 0, 0, "1=");

        editor.Undo();

        Assert.Empty(editor.Document.Regions);
        Assert.Empty(editor.Selection);
    }

    [Fact]
    public void Undo_and_redo_with_nothing_to_do_return_false()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());

        Assert.False(editor.Undo());
        Assert.False(editor.Redo());
    }

    [Fact]
    public void Keeps_a_bounded_number_of_undo_steps()
    {
        var (editor, a, _, _) = ThreeRegions();
        for (var i = 0; i < WorksheetEditor.MaxUndoSteps + 50; i++)
            editor.Move(1, 0, [a]);

        var undone = 0;
        while (editor.Undo())
            undone++;

        Assert.Equal(WorksheetEditor.MaxUndoSteps, undone);
        Assert.Equal(40.0 + 50, Get(editor, a).X);   // the oldest 50 moves can no longer be undone
    }

    [Fact]
    public void Undoing_everything_returns_the_document_it_started_with()
    {
        var (editor, a, b, c) = ThreeRegions();
        var original = editor.Document.Regions.ToList();

        editor.Insert(RegionKind.Text, 10, 10, "t");
        editor.Select([a, c]);
        editor.Move(5, 5);
        editor.SetContent(b, "changed");
        editor.EndContentEditing();
        editor.Resize(c, 200, 40);
        editor.SetFormat(new RegionFormat(Italic: true), [b]);
        editor.Delete([a]);
        while (editor.Undo())
        {
        }

        Assert.Equal(original, editor.Document.Regions);
    }

    // --- Revision and notifications ---

    [Fact]
    public void Every_change_increases_the_revision_and_raises_Changed()
    {
        var (editor, a, _, _) = ThreeRegions();
        var raised = 0;
        editor.Changed += (_, _) => raised++;

        editor.Move(1, 0, [a]);
        editor.Undo();
        editor.Redo();
        editor.Move(0, 0, [a]);         // no change

        Assert.Equal(3, editor.Revision);
        Assert.Equal(3, raised);
    }

    [Fact]
    public void Edits_keep_the_document_valid_for_saving()
    {
        var (editor, a, _, _) = ThreeRegions();
        editor.Insert(RegionKind.Math, 0, 0, "1=");
        editor.Resize(a, 100, 50);

        using var stream = new MemoryStream();
        WorksheetFile.Save(editor.Document, stream);
        stream.Position = 0;

        Assert.Equal(4, WorksheetFile.Load(stream).Document.Regions.Count);
    }
}
