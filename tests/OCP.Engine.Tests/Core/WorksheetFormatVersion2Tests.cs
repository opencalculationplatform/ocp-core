using System.IO.Compression;
using System.Text.Json.Nodes;
using OCP.Core.Documents;
using OCP.Core.Persistence;
using OCP.Core.Units;

namespace OCP.Tests.Core;

/// <summary>Format version 2: pages, region size and format, and the upgrade from version 1.</summary>
public class WorksheetFormatVersion2Tests
{
    private const string RegionIdText = "0f8fad5bd9cb469fa165708167e9c2f1";

    private static byte[] Archive(int version, string worksheetJson)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in new[]
            {
                (WorksheetFile.ManifestEntry, $$"""{ "format": "engcal-worksheet", "version": {{version}} }"""),
                (WorksheetFile.WorksheetEntry, worksheetJson),
            })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }

    private static WorksheetLoadResult Load(byte[] bytes) => WorksheetFile.Load(new MemoryStream(bytes));

    private static WorksheetLoadResult RoundTrip(WorksheetDocument document)
    {
        using var stream = new MemoryStream();
        WorksheetFile.Save(document, stream);
        stream.Position = 0;
        return WorksheetFile.Load(stream);
    }

    private static string Version2(string region, string page = """{ "widthMm": 210, "heightMm": 297, "margins": { "topMm": 20, "bottomMm": 20, "leftMm": 20, "rightMm": 20 } }""") =>
        $$"""{ "page": {{page}}, "regions": [{{region}}] }""";

    [Fact]
    public void Writes_the_current_version()
    {
        using var stream = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument(), stream);
        using var archive = new ZipArchive(new MemoryStream(stream.ToArray()));
        var manifest = JsonNode.Parse(new StreamReader(archive.GetEntry(WorksheetFile.ManifestEntry)!.Open()).ReadToEnd())!;

        Assert.True(WorksheetFile.CurrentVersion >= 2);
        Assert.Equal(WorksheetFile.CurrentVersion, manifest["version"]!.GetValue<int>());
    }

    [Fact]
    public void Round_trips_page_setup_region_size_and_format()
    {
        var text = new Region(RegionId.New(), RegionKind.Text, 0, 0, "Notes") { Width = 320, Format = new RegionFormat(14, Bold: true) };
        var math = new Region(RegionId.New(), RegionKind.Math, 40, 80, @"a\coloneq1") { Width = 200, Height = 48, Format = new RegionFormat(Italic: true) };
        var plain = new Region(RegionId.New(), RegionKind.Math, 40, 160, "a=");
        var document = new WorksheetDocument([text, math, plain]) { PageSetup = PageSetup.Letter with { MarginLeftMm = 30 } };

        var loaded = RoundTrip(document);

        Assert.Empty(loaded.Warnings);
        Assert.Equal(document.PageSetup, loaded.Document.PageSetup);
        Assert.Equal(document.InEvaluationOrder(), loaded.Document.InEvaluationOrder());
    }

    [Fact]
    public void Leaves_default_size_and_format_out_of_the_file()
    {
        var json = WorksheetFile.SerializeContent(new WorksheetDocument([new Region(RegionId.New(), RegionKind.Math, 40, 40, "1=")]));
        var region = JsonNode.Parse(json)!["regions"]![0]!.AsObject();

        Assert.Equal(["id", "kind", "x", "y", "content"], region.Select(p => p.Key));
        Assert.NotNull(JsonNode.Parse(json)!["page"]);   // the page setup is always written
    }

    [Fact]
    public void Opens_a_version_1_worksheet_where_it_was_with_the_default_page()
    {
        var bytes = Archive(1, $$"""
            {
              "settings": { "unitPreset": "SI", "significantDigits": 5 },
              "regions": [ { "id": "{{RegionIdText}}", "kind": "math", "x": 420, "y": 160, "content": "b\\coloneq300mm" } ]
            }
            """);

        var loaded = Load(bytes);

        Assert.Empty(loaded.Warnings);
        Assert.Equal(PageSetup.A4, loaded.Document.PageSetup);
        var region = Assert.Single(loaded.Document.Regions);
        Assert.Equal((420.0, 160.0, @"b\coloneq300mm"), (region.X, region.Y, region.Content));
        Assert.Null(region.Width);
        Assert.Equal(RegionFormat.Default, region.Format);
        Assert.Equal(new DocumentSettings("SI", 5) { UnitChoices = UnitChoices.None }, loaded.Document.Settings);   // SI had no choices
    }

    [Fact]
    public void A_version_1_worksheet_is_saved_again_as_version_2_with_the_same_content()
    {
        var original = Load(Archive(1, $$"""{ "regions": [ { "id": "{{RegionIdText}}", "kind": "text", "x": 40, "y": 40, "content": "Beam" } ] }""")).Document;

        var again = RoundTrip(original).Document;

        Assert.Equal(original.InEvaluationOrder(), again.InEvaluationOrder());
        Assert.Equal(original.PageSetup, again.PageSetup);
    }

    [Theory]
    [InlineData("\"width\": 0")]
    [InlineData("\"width\": -10")]
    [InlineData("\"height\": 2000000")]
    [InlineData("\"format\": { \"fontSize\": 1 }")]
    [InlineData("\"format\": { \"fontSize\": 500 }")]
    public void Rejects_invalid_region_size_or_format(string field)
    {
        var bytes = Archive(2, Version2($$"""{ "id": "{{RegionIdText}}", "kind": "math", "x": 40, "y": 40, {{field}}, "content": "1=" }"""));

        Assert.Throws<WorksheetFileException>(() => Load(bytes));
    }

    [Theory]
    [InlineData("""{ "widthMm": 10, "heightMm": 297 }""")]                                          // paper too small
    [InlineData("""{ "widthMm": 210, "heightMm": 297, "margins": { "leftMm": -5 } }""")]           // negative margin
    [InlineData("""{ "widthMm": 210, "heightMm": 297, "margins": { "leftMm": 100, "rightMm": 100 } }""")]   // no room left
    public void Replaces_an_unusable_page_setup_with_A4_and_a_warning(string page)
    {
        var bytes = Archive(2, Version2($$"""{ "id": "{{RegionIdText}}", "kind": "math", "x": 40, "y": 40, "content": "1=" }""", page));

        var loaded = Load(bytes);

        Assert.Equal(PageSetup.A4, loaded.Document.PageSetup);
        Assert.Contains("page setup", Assert.Single(loaded.Warnings));
    }

    [Fact]
    public void A_partial_page_setup_takes_defaults_for_the_rest()
    {
        var bytes = Archive(2, Version2($$"""{ "id": "{{RegionIdText}}", "kind": "math", "x": 40, "y": 40, "content": "1=" }""",
            """{ "margins": { "leftMm": 30 } }"""));

        Assert.Equal(PageSetup.A4 with { MarginLeftMm = 30 }, Load(bytes).Document.PageSetup);
    }

    [Fact]
    public void Page_setup_reports_its_content_area_and_problems()
    {
        Assert.Equal(170, PageSetup.A4.ContentWidthMm);
        Assert.Equal(257, PageSetup.A4.ContentHeightMm);
        Assert.Null(PageSetup.A4.Validate());
        Assert.Null(PageSetup.Letter.Validate());
        Assert.NotNull((PageSetup.A4 with { WidthMm = double.NaN }).Validate());
        Assert.NotNull((PageSetup.A4 with { MarginTopMm = 140, MarginBottomMm = 140 }).Validate());
    }

    [Fact]
    public void Carries_over_what_the_editor_does_not_know()
    {
        var id = RegionId.New();
        var previous = new WorksheetDocument([new Region(id, RegionKind.Text, 0, 0, "old") { Width = 300, Format = new RegionFormat(Bold: true) }])
        {
            PageSetup = PageSetup.Letter,
            TitleBlock = new TitleBlock(Project: "P"),
            Settings = new DocumentSettings("SI", 6),
        };
        var newRegion = new Region(RegionId.New(), RegionKind.Math, 40, 80, "x=");
        var fromEditor = new WorksheetDocument([new Region(id, RegionKind.Text, 20, 0, "edited"), newRegion]);

        fromEditor.CarryOverFrom(previous);

        var kept = fromEditor.Regions.Single(r => r.Id == id);
        Assert.Equal(("edited", 20.0, 300.0, true), (kept.Content, kept.X, kept.Width!.Value, kept.Format.Bold));   // editor's content and position, earlier size and format
        Assert.Equal(newRegion, fromEditor.Regions.Single(r => r.Id == newRegion.Id));
        Assert.Equal((PageSetup.Letter, "P", 6), (fromEditor.PageSetup, fromEditor.TitleBlock.Project, fromEditor.Settings.SignificantDigits));
    }
}
