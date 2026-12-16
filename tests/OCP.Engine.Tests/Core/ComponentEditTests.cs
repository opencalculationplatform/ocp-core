using OCP.Core.Documents;
using OCP.Core.Documents.Editing;

namespace OCP.Tests.Core;

/// <summary>Component regions edited from the page: the message the page sends, applied as one undo step.</summary>
public class ComponentEditTests
{
    private static (EditSession Session, Region Region) Session()
    {
        var region = new Region(RegionId.New(), RegionKind.Component, 0, 0, "Steel beam")
        {
            Component = new ComponentData("ocp.structural-engineering", "steel-beam", 1, new Dictionary<string, string> { ["span"] = "6 m" }) { Name = "U_beam" },
        };
        var editor = new WorksheetEditor(new WorksheetDocument([region]));
        return (new EditSession(editor), region);
    }

    [Fact]
    public void The_pages_component_message_changes_values_name_and_expansion_as_one_undo_step()
    {
        var (session, region) = Session();
        var json = $$"""{"type":"component","doc":"d","baseRevision":{{session.SyncedRevision}},"id":"{{region.Id}}","values":{"span":"L_beam","section":"IPE 360"},"name":"U_1","expanded":false}""";

        Assert.True(EditMessages.TryParse(json, out var message, out var error), error);
        var outcome = session.Apply(message!.Intent, message.BaseRevision);

        var changed = session.Editor.Document.Regions.Single().Component!;
        Assert.True(outcome.Changed);
        Assert.Equal(("L_beam", "IPE 360", "U_1", false), (changed.Values["span"], changed.Values["section"], changed.Name, changed.Expanded));
        Assert.Equal(("ocp.structural-engineering", "steel-beam"), (changed.Plugin, changed.Type));
        Assert.True(session.Editor.Undo());
        Assert.Equal("6 m", session.Editor.Document.Regions.Single().Component!.Values["span"]);
    }

    [Theory]
    [InlineData("""{"span":5}""")]
    [InlineData("""[]""")]
    public void A_malformed_component_message_is_rejected(string values)
    {
        var (session, region) = Session();
        var json = $$"""{"type":"component","doc":"d","baseRevision":0,"id":"{{region.Id}}","values":{{values}}}""";

        Assert.False(EditMessages.TryParse(json, out _, out _));
    }

    [Fact]
    public void An_invalid_name_is_refused()
    {
        var (session, region) = Session();

        Assert.Throws<ArgumentException>(() => session.Editor.SetComponent(region.Id, region.Component!.Values, "1bad name", true));
    }
}
