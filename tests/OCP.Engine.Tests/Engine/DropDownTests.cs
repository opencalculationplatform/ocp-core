using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Drop-down lists: a definition whose value is picked from a list.</summary>
public class DropDownTests
{
    [Theory]
    [InlineData("S275", @"\text{""S275""}")]
    [InlineData("simply supported", @"\text{""simply supported""}")]
    [InlineData("\"123\"", @"\text{""123""}")]
    [InlineData("0.85", "0.85")]
    [InlineData("6 m", @"6\,\mathrm{m}")]
    [InlineData("25 kN/m", @"25\,\mathrm{kN}/\mathrm{m}")]
    [InlineData("12 frogs", @"\text{""12 frogs""}")]
    public void A_typed_value_becomes_the_formula_it_stands_for(string typed, string latex)
    {
        Assert.Equal(latex, DropDowns.ToLatex(typed));
        Assert.Equal(latex, DropDowns.ToLatex(DropDowns.Typed(latex)));   // shown in the window and read back unchanged
    }

    [Fact]
    public void Each_value_picked_calculates_as_the_definitions_value()
    {
        var options = new ChoiceList(new[] { "6 m", "8 m", "S275" }.Select(DropDowns.ToLatex));
        foreach (var value in options.Values)
        {
            var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, DropDowns.Definition("L", value)) { Options = options };
            var line = new DocumentCalculator().Update(new WorksheetDocument([region]))[region.Id].Line!;
            Assert.False(line.HasErrors, string.Join("; ", line.Diagnostics.Select(d => d.Message)));
        }
    }

    [Theory]
    [InlineData("Material", "Material")]
    [InlineData("f_ck", "f_{ck}")]
    [InlineData("M_c,Rd", "M_{c,Rd}")]
    [InlineData("2x", null)]
    [InlineData("a b", null)]
    public void A_new_lists_name_is_written_as_a_formula_name(string typed, string? latex) =>
        Assert.Equal(latex, DropDowns.NameLatex(typed));

    [Fact]
    public void A_formula_gets_a_list_and_loses_it_each_as_one_undo_step()
    {
        var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, @"Grade\coloneq \text{""S275""}");
        var editor = new WorksheetEditor(new WorksheetDocument([region]));
        var list = new ChoiceList([@"\text{""S235""}", @"\text{""S275""}"]);

        Assert.True(editor.SetOptions(region.Id, list));
        Assert.Equal(list, editor.Document.Regions.Single().Options);
        Assert.False(editor.SetOptions(region.Id, new ChoiceList(list.Values)));   // the same list
        Assert.True(editor.SetOptions(region.Id, null));
        Assert.Null(editor.Document.Regions.Single().Options);
        Assert.True(editor.Undo());
        Assert.Equal(list, editor.Document.Regions.Single().Options);
        Assert.Equal(region.Content, editor.Document.Regions.Single().Content);   // the value is untouched
        Assert.Throws<ArgumentException>(() => editor.SetOptions(region.Id, new ChoiceList([])));
    }

    [Fact]
    public void A_list_is_saved_with_its_formula()
    {
        var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, @"Grade\coloneq \text{""S275""}") { Options = new ChoiceList([@"\text{""S235""}", @"\text{""S275""}"]) };
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([region]), memory);
        memory.Position = 0;

        Assert.Equal(region.Options, WorksheetFile.Load(memory).Document.Regions.Single().Options);
    }
}
