using System.IO.Compression;
using System.Text;
using OCP.Core.Documents;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

public class WorksheetFileTests
{
    private const string ValidManifest = """{ "format": "engcal-worksheet", "version": 1 }""";

    private static WorksheetDocument SampleDocument() => new(
    [
        new Region(RegionId.New(), RegionKind.Text, 40, 20, "Beam check — σ ≤ f_yd"),
        new Region(RegionId.New(), RegionKind.Math, 40, 60, @"b\coloneq300mm"),
        new Region(RegionId.New(), RegionKind.Math, 260, 60, @"\sigma\coloneq\frac{M}{W_{el}}"),
    ], new DocumentSettings("SI", 6));

    private static byte[] SaveToBytes(WorksheetDocument document)
    {
        using var stream = new MemoryStream();
        WorksheetFile.Save(document, stream);
        return stream.ToArray();
    }

    private static WorksheetLoadResult LoadBytes(byte[] bytes) => WorksheetFile.Load(new MemoryStream(bytes));

    [Fact]
    public void A_highlight_and_a_text_direction_are_saved_and_read_back()
    {
        var formats = new[]
        {
            new RegionFormat(Background: "#FFF200"),
            new RegionFormat(Direction: TextDirection.RightToLeft),
            new RegionFormat(Background: "#DCEBFB", Direction: TextDirection.LeftToRight),
        };
        var document = new WorksheetDocument(formats.Select((f, i) => new Region(RegionId.New(), RegionKind.Text, 0, i * 40, "طول") { Format = f }).ToList());

        var back = LoadBytes(SaveToBytes(document)).Document.Regions.Select(r => r.Format);

        Assert.Equal(formats, back);
        Assert.NotNull(new RegionFormat(Background: "yellow").Validate());
    }

    private static byte[] Archive(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }

    private static string Worksheet(string regions, string settings = """{ "unitPreset": "SI", "significantDigits": 4 }""") =>
        $$"""{ "settings": {{settings}}, "regions": [{{regions}}] }""";

    private static string RegionJson(string id = "0f8fad5bd9cb469fa165708167e9c2f1", string kind = "math", double x = 40, double y = 60, string content = "a") =>
        $$"""{ "id": "{{id}}", "kind": "{{kind}}", "x": {{x}}, "y": {{y}}, "content": "{{content}}" }""";

    [Fact]
    public void Round_trips_regions_and_settings()
    {
        var original = SampleDocument();

        var loaded = LoadBytes(SaveToBytes(original));

        Assert.Empty(loaded.Warnings);
        Assert.Equal(original.Settings, loaded.Document.Settings);
        Assert.Equal(
            original.InEvaluationOrder(),
            loaded.Document.InEvaluationOrder());
    }

    [Fact]
    public void Saving_the_same_worksheet_twice_gives_identical_bytes()
    {
        var document = SampleDocument();

        Assert.Equal(SaveToBytes(document), SaveToBytes(document));
    }

    [Fact]
    public void Writes_a_readable_manifest_and_worksheet()
    {
        using var archive = new ZipArchive(new MemoryStream(SaveToBytes(SampleDocument())));

        Assert.Equal([WorksheetFile.ManifestEntry, WorksheetFile.WorksheetEntry], archive.Entries.Select(e => e.FullName));
        var worksheet = new StreamReader(archive.GetEntry(WorksheetFile.WorksheetEntry)!.Open()).ReadToEnd();
        Assert.Contains("\"unitPreset\": \"SI\"", worksheet);
        Assert.Contains("σ ≤ f_yd", worksheet);                     // readable, not \u-escaped
        Assert.DoesNotContain("result", worksheet, StringComparison.OrdinalIgnoreCase);   // results are never stored
    }

    [Fact]
    public void Ignores_unknown_fields_and_parts()
    {
        var bytes = Archive(
            (WorksheetFile.ManifestEntry, """{ "format": "engcal-worksheet", "version": 1, "extra": true }"""),
            (WorksheetFile.WorksheetEntry, Worksheet(RegionJson(), """{ "unitPreset": "SI", "future": 1 }""")),
            ("images/readme.txt", "kept for later versions"));

        var loaded = LoadBytes(bytes);

        Assert.Single(loaded.Document.Regions);
        Assert.Equal(4, loaded.Document.Settings.SignificantDigits);   // default for the missing value
    }

    [Fact]
    public void Repairs_unknown_settings_with_a_warning()
    {
        var bytes = Archive(
            (WorksheetFile.ManifestEntry, ValidManifest),
            (WorksheetFile.WorksheetEntry, Worksheet(RegionJson(), """{ "unitPreset": "Imperial", "significantDigits": 40 }""")));

        var loaded = LoadBytes(bytes);

        Assert.Equal(DocumentSettings.Default, loaded.Document.Settings);
        Assert.Equal(2, loaded.Warnings.Count);
    }

    public static TheoryData<string, byte[]> InvalidFiles => new()
    {
        { "not an archive", Encoding.UTF8.GetBytes("hello") },
        { "missing manifest", Archive((WorksheetFile.WorksheetEntry, Worksheet(RegionJson()))) },
        { "missing worksheet", Archive((WorksheetFile.ManifestEntry, ValidManifest)) },
        { "other format", Archive((WorksheetFile.ManifestEntry, """{ "format": "something-else", "version": 1 }"""), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson()))) },
        { "newer version", Archive((WorksheetFile.ManifestEntry, """{ "format": "engcal-worksheet", "version": 99 }"""), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson()))) },
        { "version zero", Archive((WorksheetFile.ManifestEntry, """{ "format": "engcal-worksheet", "version": 0 }"""), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson()))) },
        { "damaged json", Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, "{ not json")) },
        { "no regions", Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, """{ "settings": {} }""")) },
        { "bad id", Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson(id: "../../x")))) },
        { "bad kind", Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson(kind: "hologram")))) },
        { "negative position", Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson(x: -5)))) },
        { "huge position", Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson(y: 1e9)))) },
        { "content too long", Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson(content: new string('a', WorksheetFile.MaxContentLength + 1))))) },
        { "duplicate region", Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson() + "," + RegionJson(y: 100)))) },
        { "duplicate entry", Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, Worksheet(RegionJson()))) },
    };

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Rejects_invalid_files_with_a_readable_message(string description, byte[] bytes)
    {
        var error = Assert.Throws<WorksheetFileException>(() => LoadBytes(bytes));

        Assert.False(string.IsNullOrWhiteSpace(error.Message), description);
    }

    [Fact]
    public void Rejects_a_newer_version_with_advice_to_update()
    {
        var bytes = Archive(
            (WorksheetFile.ManifestEntry, $$"""{ "format": "engcal-worksheet", "version": {{WorksheetFile.CurrentVersion + 1}} }"""),
            (WorksheetFile.WorksheetEntry, Worksheet(RegionJson())));

        var error = Assert.Throws<WorksheetFileException>(() => LoadBytes(bytes));

        Assert.Contains("newer version of OCP", error.Message);
    }

    [Fact]
    public void Stops_reading_an_oversized_part_instead_of_exhausting_memory()
    {
        // Highly compressible, so the archive is small but the content is over the limit.
        var huge = new string(' ', WorksheetFile.MaxEntryBytes + 1);
        var bytes = Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, huge));
        Assert.True(bytes.Length < 1_000_000);

        var error = Assert.Throws<WorksheetFileException>(() => LoadBytes(bytes));

        Assert.Contains("larger than", error.Message);
    }

    [Fact]
    public void Rejects_more_regions_than_supported()
    {
        var regions = string.Join(",", Enumerable.Range(0, WorksheetFile.MaxRegions + 1)
            .Select(i => RegionJson(id: Guid.NewGuid().ToString("N"), y: i)));
        var bytes = Archive((WorksheetFile.ManifestEntry, ValidManifest), (WorksheetFile.WorksheetEntry, Worksheet(regions)));

        Assert.Throws<WorksheetFileException>(() => LoadBytes(bytes));
    }

    [Fact]
    public void Saves_to_a_file_by_replacing_it_and_leaves_no_temporary_files()
    {
        var directory = Directory.CreateTempSubdirectory("engcal-tests-");
        try
        {
            var path = Path.Combine(directory.FullName, "beam" + WorksheetFile.Extension);
            WorksheetFile.SaveToFile(new WorksheetDocument(), path);
            var document = SampleDocument();

            WorksheetFile.SaveToFile(document, path);

            Assert.Equal(3, WorksheetFile.LoadFromFile(path).Document.Regions.Count);
            Assert.Equal(["beam.ocp"], directory.GetFiles().Select(f => f.Name));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Reports_a_missing_file_as_a_worksheet_error()
    {
        var path = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.engcal");

        Assert.Throws<WorksheetFileException>(() => WorksheetFile.LoadFromFile(path));
    }

    [Fact]
    public void The_content_snapshot_changes_with_content_and_settings_only()
    {
        var document = SampleDocument();
        var snapshot = WorksheetFile.SerializeContent(document);
        var reordered = new WorksheetDocument(document.Regions.Reverse(), document.Settings);

        Assert.Equal(snapshot, WorksheetFile.SerializeContent(reordered));   // order of the list does not matter
        reordered.Settings = reordered.Settings with { SignificantDigits = 3 };
        Assert.NotEqual(snapshot, WorksheetFile.SerializeContent(reordered));
    }
}
