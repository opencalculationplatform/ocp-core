using OCP.Core.Documents;

namespace OCP.Tests.Core;

public class PageGeometryTests
{
    private static Region At(double y) => new(RegionId.New(), RegionKind.Math, 40, y, "x");

    [Fact]
    public void Converts_A4_to_device_independent_pixels()
    {
        var a4 = PageGeometry.From(PageSetup.A4);

        Assert.Equal(793.70, a4.PageWidth, 2);
        Assert.Equal(1122.52, a4.PageHeight, 2);
        Assert.Equal(75.59, a4.MarginLeft, 2);
        Assert.Equal(642.52, a4.ContentWidth, 2);
        Assert.Equal(971.34, a4.ContentHeight, 2);
    }

    [Fact]
    public void Converts_Letter_with_one_inch_margins()
    {
        var letter = PageGeometry.From(PageSetup.Letter);

        Assert.Equal(816, letter.PageWidth, 6);
        Assert.Equal(1056, letter.PageHeight, 6);
        Assert.Equal(96, letter.MarginTop, 6);
        Assert.Equal(624, letter.ContentWidth, 6);
        Assert.Equal(864, letter.ContentHeight, 6);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(863.9, 0)]
    [InlineData(864, 1)]
    [InlineData(1727.9, 1)]
    [InlineData(1728, 2)]
    public void A_position_belongs_to_the_page_its_top_is_on(double y, int expected) =>
        Assert.Equal(expected, PageGeometry.From(PageSetup.Letter).PageOf(y));

    [Fact]
    public void Counts_the_pages_regions_need()
    {
        var letter = PageGeometry.From(PageSetup.Letter);

        Assert.Equal(1, letter.PageCount([]));
        Assert.Equal(1, letter.PageCount([At(40), At(800)]));
        Assert.Equal(3, letter.PageCount([At(40), At(1800)]));
    }

    [Fact]
    public void Serialises_with_the_names_the_page_reads()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(PageGeometry.From(PageSetup.A4), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        foreach (var name in new[] { "pageWidth", "pageHeight", "marginTop", "marginBottom", "marginLeft", "marginRight" })
            Assert.Contains($"\"{name}\":", json);
    }
}
