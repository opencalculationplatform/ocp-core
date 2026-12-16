using System.IO.Compression;
using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Core;

/// <summary>Format version 3: pictures, and fonts, underline, colour, alignment and styles.</summary>
public class WorksheetFormatVersion3Tests
{
    private const string RegionIdText = "0f8fad5bd9cb469fa165708167e9c2f1";

    // The smallest valid PNG: a 1 × 1 transparent pixel.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static WorksheetLoadResult RoundTrip(WorksheetDocument document)
    {
        using var stream = new MemoryStream();
        WorksheetFile.Save(document, stream);
        stream.Position = 0;
        return WorksheetFile.Load(stream);
    }

    private static byte[] Archive(string worksheetJson, params (string Name, byte[] Bytes)[] extra)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Write(string name, byte[] bytes)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(bytes);
            }
            Write(WorksheetFile.ManifestEntry, """{ "format": "engcal-worksheet", "version": 3 }"""u8.ToArray());
            Write(WorksheetFile.WorksheetEntry, System.Text.Encoding.UTF8.GetBytes(worksheetJson));
            foreach (var (name, bytes) in extra)
                Write(name, bytes);
        }
        return stream.ToArray();
    }

    private static string ImageRegion(string image) => $$"""
        { "regions": [ { "id": "{{RegionIdText}}", "kind": "image", "x": 0, "y": 0, "width": 40, "height": 30,
                         "image": "{{image}}", "content": "photo.png" } ] }
        """;

    [Fact]
    public void Round_trips_every_format_setting()
    {
        var format = new RegionFormat(14, Bold: true, Italic: true, Underline: true, FontFamily: "Cambria", Color: "#1F4E79",
            Alignment: TextAlignment.Center, Style: TextStyle.Heading1);
        var region = new Region(RegionId.New(), RegionKind.Text, 40, 40, "Load case 1") { Format = format };

        var loaded = RoundTrip(new WorksheetDocument([region])).Document.Regions.Single();

        Assert.Equal(format, loaded.Format);
    }

    [Fact]
    public void Keeps_pictures_inside_the_file()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());
        var id = editor.InsertImage(40, 60, new ImageData("image/png", Png), 120, 90, "photo.png");

        using var stream = new MemoryStream();
        WorksheetFile.Save(editor.Document, stream);
        using (var archive = new ZipArchive(new MemoryStream(stream.ToArray())))
            Assert.NotNull(archive.GetEntry($"images/{id}.png"));
        stream.Position = 0;
        var loaded = WorksheetFile.Load(stream).Document.Regions.Single();

        Assert.Equal(RegionKind.Image, loaded.Kind);
        Assert.Equal(Png, loaded.Image!.Bytes);
        Assert.Equal("image/png", loaded.Image.MediaType);
        Assert.Equal((120.0, 90.0), (loaded.Width!.Value, loaded.Height!.Value));
        Assert.Equal("photo.png", loaded.Content);
    }

    [Fact]
    public void Version_2_files_open_with_default_formatting()
    {
        var bytes = Archive("""{ "regions": [ { "id": "0f8fad5bd9cb469fa165708167e9c2f1", "kind": "text", "x": 0, "y": 0, "format": { "bold": true }, "content": "a" } ] }""");
        bytes = ReplaceManifest(bytes, 2);

        var region = WorksheetFile.Load(new MemoryStream(bytes)).Document.Regions.Single();

        Assert.Equal(new RegionFormat(Bold: true), region.Format);
    }

    [Theory]
    [InlineData("""{ "fontFamily": "Comic <script>" }""")]
    [InlineData("""{ "color": "red" }""")]
    [InlineData("""{ "color": "#12345" }""")]
    [InlineData("""{ "align": "justify" }""")]
    [InlineData("""{ "style": "title" }""")]
    [InlineData("""{ "fontSize": 500 }""")]
    public void Rejects_invalid_formatting(string format)
    {
        var bytes = Archive($$"""{ "regions": [ { "id": "{{RegionIdText}}", "kind": "text", "x": 0, "y": 0, "format": {{format}}, "content": "a" } ] }""");

        Assert.Throws<WorksheetFileException>(() => WorksheetFile.Load(new MemoryStream(bytes)));
    }

    [Fact]
    public void Rejects_a_missing_picture() =>
        Assert.Contains("missing", Assert.Throws<WorksheetFileException>(() =>
            WorksheetFile.Load(new MemoryStream(Archive(ImageRegion($"images/{RegionIdText}.png"))))).Message);

    [Fact]
    public void Rejects_a_picture_that_is_not_an_image()
    {
        var bytes = Archive(ImageRegion($"images/{RegionIdText}.png"), ($"images/{RegionIdText}.png", "<svg onload=alert(1)>"u8.ToArray()));

        Assert.Contains("not a PNG", Assert.Throws<WorksheetFileException>(() => WorksheetFile.Load(new MemoryStream(bytes))).Message);
    }

    [Theory]
    [InlineData("worksheet.json")]
    [InlineData("../outside.png")]
    [InlineData("images/0f8fad5bd9cb469fa165708167e9c2f2.png")]
    public void Rejects_a_picture_that_belongs_elsewhere(string name)
    {
        var bytes = Archive(ImageRegion(name), (name, Png));

        Assert.Throws<WorksheetFileException>(() => WorksheetFile.Load(new MemoryStream(bytes)));
    }

    [Fact]
    public void Rejects_an_image_field_on_a_text_region()
    {
        var bytes = Archive($$"""{ "regions": [ { "id": "{{RegionIdText}}", "kind": "text", "x": 0, "y": 0, "image": "images/{{RegionIdText}}.png", "content": "a" } ] }""",
            ($"images/{RegionIdText}.png", Png));

        Assert.Throws<WorksheetFileException>(() => WorksheetFile.Load(new MemoryStream(bytes)));
    }

    [Fact]
    public void Editor_refuses_files_that_are_not_pictures()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());

        Assert.Throws<ArgumentException>(() => editor.InsertImage(0, 0, new ImageData("image/png", "GIF89a"u8.ToArray()), 10, 10, "x.png"));
        Assert.Throws<ArgumentException>(() => editor.Insert(RegionId.New(), RegionKind.Image, 0, 0, "x"));
    }

    [Fact]
    public void Format_changes_keep_each_region_s_other_settings_and_undo_as_one_step()
    {
        var a = new Region(RegionId.New(), RegionKind.Text, 0, 0, "a") { Format = new RegionFormat(FontSize: 18) };
        var b = new Region(RegionId.New(), RegionKind.Text, 0, 40, "b") { Format = new RegionFormat(Color: "#C00000") };
        var editor = new WorksheetEditor(new WorksheetDocument([a, b]));

        Assert.True(editor.UpdateFormat(f => f with { Bold = true }, [a.Id, b.Id]));

        Assert.Equal(new RegionFormat(FontSize: 18, Bold: true), editor.Document.Regions[0].Format);
        Assert.Equal(new RegionFormat(Bold: true, Color: "#C00000"), editor.Document.Regions[1].Format);
        editor.Undo();
        Assert.Equal(a.Format, editor.Document.Regions[0].Format);
        Assert.Equal(b.Format, editor.Document.Regions[1].Format);
        Assert.Throws<ArgumentException>(() => editor.UpdateFormat(f => f with { Color = "blue" }, [a.Id]));
    }

    [Fact]
    public void Reports_print_pictures_and_keep_formatting()
    {
        var heading = new Region(RegionId.New(), RegionKind.Text, 0, 0, "Loads") { Format = new RegionFormat(Style: TextStyle.Heading1) };
        var editor = new WorksheetEditor(new WorksheetDocument([heading]));
        editor.InsertImage(0, 40, new ImageData("image/png", Png), 50, 50, "photo.png");

        var report = ReportBuilder.Build(editor.Document, new DocumentCalculator().Update(editor.Document), new DateOnly(2026, 10, 29));

        Assert.Equal(0, report.ErrorCount);
        var items = report.Rows.SelectMany(r => r.Items).ToList();
        Assert.Equal(TextStyle.Heading1, items[0].Format.Style);
        Assert.Equal(RegionKind.Image, items[1].Kind);
        Assert.Equal(Png, items[1].Image!.Bytes);
    }

    private static byte[] ReplaceManifest(byte[] bytes, int version)
    {
        using var stream = new MemoryStream();
        stream.Write(bytes);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.GetEntry(WorksheetFile.ManifestEntry)!.Delete();
            using var writer = new StreamWriter(archive.CreateEntry(WorksheetFile.ManifestEntry).Open());
            writer.Write($$"""{ "format": "engcal-worksheet", "version": {{version}} }""");
        }
        return stream.ToArray();
    }
}
