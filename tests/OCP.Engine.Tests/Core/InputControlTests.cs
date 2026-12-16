using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

/// <summary>Sliders and check boxes on definitions: what they hold, how they snap, saving and editing.</summary>
public class InputControlTests
{
    [Fact]
    public void A_slider_snaps_to_its_steps_and_writes_its_unit()
    {
        var slider = new InputControl(ControlKind.Slider, 4, 40, 2, "mm");
        Assert.Equal(12, slider.Snap(12.7));
        Assert.Equal(40, slider.Snap(99));
        Assert.Equal(4, slider.Snap(-5));
        Assert.Equal("12 mm", slider.Typed(12));
        Assert.Equal(0.3, new InputControl(ControlKind.Slider, 0, 1, 0.1).Snap(0.31));   // not 0.30000000000000004
        Assert.Equal("0.3", new InputControl(ControlKind.Slider, 0, 1, 0.1).Typed(0.3));
    }

    [Theory]
    [InlineData(5, 5, 1, "")]
    [InlineData(0, 10, 0, "")]
    [InlineData(0, 10, -1, "")]
    [InlineData(0, 1e6, 1e-3, "")]
    [InlineData(0, 10, 1, "m\"")]
    public void A_slider_that_cannot_work_is_refused(double min, double max, double step, string unit) =>
        Assert.NotNull(new InputControl(ControlKind.Slider, min, max, step, unit).Validate());

    [Fact]
    public void Controls_are_saved_and_read_back()
    {
        var slider = new Region(RegionId.New(), RegionKind.Math, 0, 0, @"t\coloneq 12\,\mathrm{mm}") { Control = new InputControl(ControlKind.Slider, 4, 40, 2, "mm") };
        var box = new Region(RegionId.New(), RegionKind.Math, 0, 40, @"c\coloneq 1") { Control = InputControl.CheckBox };
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([slider, box]), memory);
        memory.Position = 0;
        var back = WorksheetFile.Load(memory).Document.Regions;

        Assert.Equal(slider.Control, back[0].Control);
        Assert.Equal(InputControl.CheckBox, back[1].Control);
    }

    [Fact]
    public void Setting_a_control_is_one_undo_step_and_replaces_a_drop_down_list()
    {
        var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, @"c\coloneq 5") { Options = new ChoiceList(["5", "6"]) };
        var editor = new WorksheetEditor(new WorksheetDocument([region]));

        Assert.True(editor.SetControl(region.Id, InputControl.CheckBox, @"c\coloneq 0"));
        var now = editor.Document.Regions.Single();
        Assert.Equal(InputControl.CheckBox, now.Control);
        Assert.Null(now.Options);
        Assert.Equal(@"c\coloneq 0", now.Content);

        editor.Undo();
        Assert.Null(editor.Document.Regions.Single().Control);
        Assert.Equal(@"c\coloneq 5", editor.Document.Regions.Single().Content);

        var text = new Region(RegionId.New(), RegionKind.Text, 0, 60, "note");
        var other = new WorksheetEditor(new WorksheetDocument([text]));
        Assert.False(other.SetControl(text.Id, InputControl.CheckBox));   // only formulas
    }
}
