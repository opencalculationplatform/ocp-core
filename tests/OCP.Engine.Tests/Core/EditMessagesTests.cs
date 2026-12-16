using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

public class EditMessagesTests
{
    [Fact]
    public void A_picture_message_is_not_an_edit_of_the_page() =>
        Assert.False(EditMessages.IsEditType("pastePicture"));

    private const string Resize = """{ "type": "resize", "doc": "d", "baseRevision": 0, "id": "{ID}", "width": {W}, "height": {H} }""";

    private static string ResizeMessage(RegionId id, string width, string height) =>
        Resize.Replace("{ID}", id.ToString(), StringComparison.Ordinal).Replace("{W}", width, StringComparison.Ordinal).Replace("{H}", height, StringComparison.Ordinal);

    [Fact]
    public void A_resize_message_changes_the_size_as_one_step()
    {
        var region = new Region(RegionId.New(), RegionKind.Excel, 0, 0, "S") { Workbook = new ExcelData("b", [1]), Width = 400, Height = 200 };
        var editor = new WorksheetEditor(new WorksheetDocument([region]));
        var session = new EditSession(editor);

        Assert.True(EditMessages.TryParse(ResizeMessage(region.Id, "640", "320"), out var message, out _));
        Assert.True(session.Apply(message!.Intent, 0).Changed);

        Assert.Equal((640, 320), (editor.Document.Regions[0].Width, editor.Document.Regions[0].Height));
        editor.Undo();
        Assert.Equal((400, 200), (editor.Document.Regions[0].Width, editor.Document.Regions[0].Height));
    }

    [Theory]
    [InlineData(320, 370)]   // bigger: pushed down
    [InlineData(100, 250)]   // smaller: nothing moves
    public void What_stands_below_a_sheet_makes_room_but_never_moves_up(double height, double expected)
    {
        var sheet = new Region(RegionId.New(), RegionKind.Excel, 0, 0, "S") { Workbook = new ExcelData("b", [1]), Width = 400, Height = 200 };
        var beside = new Region(RegionId.New(), RegionKind.Text, 500, 100, "beside");
        var below = new Region(RegionId.New(), RegionKind.Text, 0, 250, "below");
        var editor = new WorksheetEditor(new WorksheetDocument([sheet, beside, below]));

        Assert.True(editor.ResizeShown(sheet.Id, 400, height));

        Assert.Equal(expected, editor.Document.Regions.Single(r => r.Id == below.Id).Y);
        Assert.Equal(100, editor.Document.Regions.Single(r => r.Id == beside.Id).Y);
    }

    [Theory]
    [InlineData("0", "100")]
    [InlineData("100", "-5")]
    [InlineData("1e12", "100")]
    [InlineData("\"wide\"", "100")]
    public void A_resize_to_no_size_is_refused(string width, string height) =>
        Assert.False(EditMessages.TryParse(ResizeMessage(RegionId.New(), width, height), out _, out _));

    private static readonly string Id1 = RegionId.New().ToString();
    private static readonly string Id2 = RegionId.New().ToString();

    private static EditMessage Parse(string json)
    {
        Assert.True(EditMessages.TryParse(json, out var message, out var error), error);
        return message!;
    }

    private static string Rejected(string json)
    {
        Assert.False(EditMessages.TryParse(json, out var message, out var error));
        Assert.Null(message);
        Assert.False(string.IsNullOrEmpty(error));
        return error!;
    }

    [Fact]
    public void Parses_every_edit_type_with_its_envelope()
    {
        var insert = Parse($$"""{"type":"insert","doc":"d1","baseRevision":3,"id":"{{Id1}}","kind":"math","x":40,"y":60.5,"content":"a\\coloneq1"}""");
        Assert.Equal("d1", insert.DocumentId);
        Assert.Equal(3, insert.BaseRevision);
        Assert.Equal(new InsertIntent(RegionId.TryParse(Id1, out var id1) ? id1 : default, RegionKind.Math, 40, 60.5, @"a\coloneq1"), insert.Intent);

        Assert.IsType<ContentIntent>(Parse($$"""{"type":"content","doc":"d","baseRevision":0,"id":"{{Id1}}","content":"x"}""").Intent);
        Assert.IsType<EndEditIntent>(Parse($$"""{"type":"endEdit","doc":"d","baseRevision":0,"id":"{{Id1}}"}""").Intent);
        var move = Assert.IsType<MoveIntent>(Parse($$"""{"type":"move","doc":"d","baseRevision":0,"ids":["{{Id1}}","{{Id2}}"],"dx":-20,"dy":40}""").Intent);
        Assert.Equal(2, move.Ids.Count);
        Assert.Equal((-20.0, 40.0), (move.Dx, move.Dy));
        Assert.Single(Assert.IsType<DeleteIntent>(Parse($$"""{"type":"delete","doc":"d","baseRevision":0,"ids":["{{Id2}}"]}""").Intent).Ids);
        Assert.Equal(new RemoveSpaceIntent(120, 20), Parse("""{"type":"removeSpace","doc":"d","baseRevision":0,"y":120,"height":20}""").Intent);
        Assert.True(EditMessages.IsEditType("removeSpace"));   // the bridge only passes on edits it knows
        Assert.Equal(new InsertSpaceIntent(120, 20), Parse("""{"type":"insertSpace","doc":"d","baseRevision":0,"y":120,"height":20}""").Intent);
        Assert.True(EditMessages.IsEditType("insertSpace"));
        Assert.IsType<UndoIntent>(Parse("""{"type":"undo","doc":"d","baseRevision":0}""").Intent);
        Assert.IsType<RedoIntent>(Parse("""{"type":"redo","doc":"d","baseRevision":0}""").Intent);
    }

    [Fact]
    public void Parses_selection_and_insert_formats()
    {
        var select = Assert.IsType<SelectIntent>(Parse($$"""{"type":"select","doc":"d","baseRevision":0,"ids":["{{Id1}}"],"insertX":40,"insertY":120,"endY":400}""").Intent);
        Assert.Single(select.Ids);
        Assert.Equal((40.0, 120.0, 400.0), (select.InsertX, select.InsertY, select.EndY));

        var heading = Assert.IsType<InsertIntent>(Parse($$$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{{Id1}}}","kind":"text","x":0,"y":0,"content":"Loads","format":{"style":"heading1","bold":null,"color":"#1F4E79"}}""").Intent);
        Assert.Equal(new RegionFormat(Color: "#1F4E79", Style: TextStyle.Heading1), heading.Format);

        Assert.Null(Assert.IsType<InsertIntent>(Parse($$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{Id1}}","kind":"text","x":0,"y":0,"content":"a"}""").Intent).Format);
    }

    [Theory]
    [InlineData("""{"style":"title"}""")]
    [InlineData("""{"color":"javascript:x"}""")]
    [InlineData("""{"fontFamily":"Wingdings"}""")]
    [InlineData("""{"bold":"yes"}""")]
    [InlineData("""{"fontSize":1}""")]
    [InlineData("""[]""")]
    public void Rejects_invalid_insert_formats(string format) =>
        Rejected($$$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{{Id1}}}","kind":"text","x":0,"y":0,"content":"a","format":{{{format}}}}""");

    [Fact]
    public void Pages_cannot_insert_pictures() =>
        Rejected($$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{Id1}}","kind":"image","x":0,"y":0,"content":"a"}""");

    [Fact]
    public void Text_regions_are_accepted()
    {
        var intent = Assert.IsType<InsertIntent>(Parse($$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{Id1}}","kind":"text","x":0,"y":0,"content":"note"}""").Intent);
        Assert.Equal(RegionKind.Text, intent.Kind);
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""not json""")]
    [InlineData("""{"type":"undo","baseRevision":0}""")]                       // no document id
    [InlineData("""{"type":"undo","doc":"d"}""")]                              // no revision
    [InlineData("""{"type":"undo","doc":"d","baseRevision":-1}""")]
    [InlineData("""{"type":"undo","doc":"d","baseRevision":1.5}""")]
    [InlineData("""{"type":"undo","doc":"d","baseRevision":"1"}""")]
    [InlineData("""{"type":"document","doc":"d","baseRevision":0}""")]          // not an edit
    [InlineData("""{"type":"content","doc":"d","baseRevision":0,"id":"nope","content":"x"}""")]
    [InlineData("""{"type":"content","doc":"d","baseRevision":0,"id":42,"content":"x"}""")]
    [InlineData("""{"type":"move","doc":"d","baseRevision":0,"ids":"all","dx":1,"dy":1}""")]
    [InlineData("""{"type":"move","doc":"d","baseRevision":0,"ids":[1],"dx":1,"dy":1}""")]
    public void Rejects_malformed_messages(string json) => Rejected(json);

    [Fact]
    public void Rejects_bad_fields()
    {
        Rejected($$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{Id1}}","kind":"image","x":0,"y":0,"content":""}""");
        Rejected($$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{Id1}}","kind":"math","x":-1,"y":0,"content":""}""");
        Rejected($$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{Id1}}","kind":"math","x":0,"y":1e7,"content":""}""");
        Rejected($$"""{"type":"insert","doc":"d","baseRevision":0,"id":"{{Id1}}","kind":"math","x":0,"y":0}""");
        Rejected($$"""{"type":"move","doc":"d","baseRevision":0,"ids":[],"dx":1e9,"dy":0}""");
        Rejected($$"""{"type":"move","doc":"d","baseRevision":0,"ids":[],"dx":"1","dy":0}""");
        var tooLong = new string('x', WorksheetFile.MaxContentLength + 1);
        Assert.Contains("limited", Rejected($$"""{"type":"content","doc":"d","baseRevision":0,"id":"{{Id1}}","content":"{{tooLong}}"}"""));
    }

    [Fact]
    public void Rejects_too_many_ids_and_oversized_messages()
    {
        var ids = string.Join(",", Enumerable.Range(0, WorksheetFile.MaxRegions + 1).Select(_ => $"\"{Id1}\""));
        Rejected($$"""{"type":"delete","doc":"d","baseRevision":0,"ids":[{{ids}}]}""");
        Assert.Contains("too large", Rejected(new string(' ', EditMessages.MaxMessageLength + 1)));
    }

    [Fact]
    public void Knows_which_types_are_edits()
    {
        Assert.True(EditMessages.IsEditType("content"));
        Assert.True(EditMessages.IsEditType("undo"));
        Assert.False(EditMessages.IsEditType("ready"));
        Assert.False(EditMessages.IsEditType("document"));
        Assert.False(EditMessages.IsEditType(null));
    }
}

public class EditSessionTests
{
    private static (EditSession Session, RegionId A) OneRegion()
    {
        var a = new Region(RegionId.New(), RegionKind.Math, 40, 40, @"a\coloneq1");
        return (new EditSession(new WorksheetEditor(new WorksheetDocument([a]))), a.Id);
    }

    private static string ContentOf(EditSession session, RegionId id) =>
        session.Editor.Document.Regions.Single(r => r.Id == id).Content;

    [Fact]
    public void Edits_made_by_the_page_need_no_sync()
    {
        var (session, a) = OneRegion();
        var b = RegionId.New();

        var outcomes = new[]
        {
            session.Apply(new InsertIntent(b, RegionKind.Math, 40, 80, "b"), 0),
            session.Apply(new ContentIntent(a, @"a\coloneq2"), 0),
            session.Apply(new MoveIntent([a], 0, 20), 0),
            session.Apply(new DeleteIntent([b]), 0),
        };

        Assert.All(outcomes, o => Assert.Equal(new EditOutcome(true, false, false), o));
        Assert.Equal(@"a\coloneq2", ContentOf(session, a));
        Assert.Single(session.Editor.Document.Regions);
    }

    [Fact]
    public void Typing_in_one_region_is_one_undo_step_until_the_page_ends_editing()
    {
        var (session, a) = OneRegion();

        foreach (var content in new[] { @"a\coloneq1", @"a\coloneq12", @"a\coloneq123" })
            session.Apply(new ContentIntent(a, content), 0);
        session.Apply(new EndEditIntent(a), 0);
        session.Apply(new ContentIntent(a, @"a\coloneq9"), 0);

        Assert.True(session.Apply(new UndoIntent(), 0).PageNeedsSync);
        Assert.Equal(@"a\coloneq123", ContentOf(session, a));
        session.MarkSynced();
        session.Apply(new UndoIntent(), session.SyncedRevision);
        Assert.Equal(@"a\coloneq1", ContentOf(session, a));
    }

    [Fact]
    public void Content_equal_to_the_current_content_changes_nothing()
    {
        var (session, a) = OneRegion();

        Assert.Equal(new EditOutcome(false, false, false), session.Apply(new ContentIntent(a, @"a\coloneq1"), 0));
        Assert.False(session.Editor.CanUndo);
    }

    [Fact]
    public void Undo_and_redo_require_a_sync()
    {
        var (session, a) = OneRegion();
        session.Apply(new MoveIntent([a], 20, 0), 0);

        Assert.Equal(new EditOutcome(true, true, false), session.Apply(new UndoIntent(), 0));
        session.MarkSynced();
        Assert.Equal(new EditOutcome(true, true, false), session.Apply(new RedoIntent(), session.SyncedRevision));
        session.MarkSynced();
        // Nothing left to redo: the page already shows the current state.
        Assert.Equal(new EditOutcome(false, false, false), session.Apply(new RedoIntent(), session.SyncedRevision));
    }

    [Fact]
    public void Intents_based_on_a_replaced_state_are_ignored()
    {
        var (session, a) = OneRegion();
        session.Apply(new ContentIntent(a, @"a\coloneq5"), 0);
        session.Apply(new UndoIntent(), 0);
        session.MarkSynced();

        // Typed on the page before it received the undo's sync.
        var outcome = session.Apply(new ContentIntent(a, @"a\coloneq55"), 0);

        Assert.True(outcome.Stale);
        Assert.False(outcome.Changed);
        Assert.Equal(@"a\coloneq1", ContentOf(session, a));

        // Once the page has the new state, its edits apply again.
        Assert.True(session.Apply(new ContentIntent(a, @"a\coloneq7"), session.SyncedRevision).Changed);
    }

    [Fact]
    public void Undo_and_redo_count_even_when_based_on_a_replaced_state()
    {
        var (session, a) = OneRegion();
        session.Apply(new MoveIntent([a], 20, 0), 0);
        session.Apply(new MoveIntent([a], 20, 0), 0);
        session.Apply(new UndoIntent(), 0);
        session.MarkSynced();

        // A second Ctrl+Z pressed before the first undo's state reached the page.
        Assert.Equal(new EditOutcome(true, true, false), session.Apply(new UndoIntent(), 0));
        Assert.Equal(40, session.Editor.Document.Regions.Single().X);
    }

    [Fact]
    public void Edits_after_a_sync_keep_their_base_revision()
    {
        var (session, a) = OneRegion();
        session.Apply(new MoveIntent([a], 20, 0), 0);
        session.Apply(new UndoIntent(), 0);
        session.MarkSynced();
        var synced = session.SyncedRevision;

        // The page keeps editing; its own edits raise the host's revision but not its base.
        Assert.True(session.Apply(new ContentIntent(a, "x"), synced).Changed);
        Assert.True(session.Apply(new MoveIntent([a], 0, 20), synced).Changed);
        Assert.True(session.Editor.Revision > synced);
    }

    [Fact]
    public void Moving_or_deleting_a_selection_is_one_undo_step()
    {
        var a = new Region(RegionId.New(), RegionKind.Math, 40, 40, "a");
        var b = new Region(RegionId.New(), RegionKind.Math, 40, 80, "b");
        var c = new Region(RegionId.New(), RegionKind.Text, 300, 40, "note");
        var session = new EditSession(new WorksheetEditor(new WorksheetDocument([a, b, c])));
        double Y(RegionId id) => session.Editor.Document.Regions.Single(r => r.Id == id).Y;

        Assert.True(session.Apply(new MoveIntent([a.Id, b.Id, c.Id], 20, 1000), 0).Changed);
        Assert.Equal([1040.0, 1080.0, 1040.0], new[] { Y(a.Id), Y(b.Id), Y(c.Id) });
        Assert.True(session.Apply(new DeleteIntent([a.Id, c.Id]), 0).Changed);
        Assert.Single(session.Editor.Document.Regions);

        session.Apply(new UndoIntent(), 0);
        Assert.Equal(3, session.Editor.Document.Regions.Count);
        session.Apply(new UndoIntent(), 0);
        Assert.Equal([40.0, 80.0, 40.0], new[] { Y(a.Id), Y(b.Id), Y(c.Id) });
        Assert.False(session.Editor.CanUndo);
    }

    [Fact]
    public void Inserting_a_taken_id_asks_for_a_sync()
    {
        var (session, a) = OneRegion();

        Assert.Equal(new EditOutcome(false, true, false), session.Apply(new InsertIntent(a, RegionKind.Math, 0, 0, "dup"), 0));
        Assert.Single(session.Editor.Document.Regions);
    }

    [Fact]
    public void Edits_to_regions_that_no_longer_exist_are_ignored()
    {
        var (session, _) = OneRegion();
        var gone = RegionId.New();

        Assert.False(session.Apply(new ContentIntent(gone, "x"), 0).Changed);
        Assert.False(session.Apply(new MoveIntent([gone], 1, 1), 0).Changed);
        Assert.False(session.Apply(new DeleteIntent([gone]), 0).Changed);
        Assert.False(session.Editor.CanUndo);
    }
}
