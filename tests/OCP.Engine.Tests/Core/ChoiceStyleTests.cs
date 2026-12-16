using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

/// <summary>A definition's list shown as a drop-down list, radio buttons or a list box.</summary>
public class ChoiceStyleTests
{
    private static readonly string[] Grades = [@"\text{""S235""}", @"\text{""S275""}", @"\text{""S355""}"];

    [Fact]
    public void The_style_is_part_of_the_list()
    {
        var radios = new ChoiceList(Grades, ChoiceStyle.RadioButtons);
        Assert.Equal(ChoiceStyle.RadioButtons, radios.Style);
        Assert.Equal(ChoiceStyle.DropDown, new ChoiceList(Grades).Style);
        Assert.NotEqual(new ChoiceList(Grades), radios);
        Assert.Equal(radios, new ChoiceList(Grades).WithStyle(ChoiceStyle.RadioButtons));
    }

    [Fact]
    public void Each_style_is_saved_and_read_back()
    {
        var regions = Enum.GetValues<ChoiceStyle>().Select((style, i) =>
            new Region(RegionId.New(), RegionKind.Math, 0, i * 40, @"Grade\coloneq\text{""S355""}") { Options = new ChoiceList(Grades, style) }).ToList();
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument(regions), memory);
        memory.Position = 0;

        Assert.Equal(regions.Select(r => r.Options), WorksheetFile.Load(memory).Document.Regions.Select(r => r.Options));
    }

    [Fact]
    public void Changing_only_the_style_is_an_edit()
    {
        var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, @"Grade\coloneq\text{""S355""}") { Options = new ChoiceList(Grades) };
        var editor = new WorksheetEditor(new WorksheetDocument([region]));

        Assert.True(editor.SetOptions(region.Id, new ChoiceList(Grades, ChoiceStyle.ListBox)));
        Assert.Equal(ChoiceStyle.ListBox, editor.Document.Regions.Single().Options!.Style);
        editor.Undo();
        Assert.Equal(ChoiceStyle.DropDown, editor.Document.Regions.Single().Options!.Style);
    }
}
