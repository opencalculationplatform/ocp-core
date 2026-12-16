using System.IO.Compression;
using OCP.Core.Documents;
using OCP.Core.Documents.Editing;
using OCP.Core.Persistence;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Core;

/// <summary>Format version 4: tables and page breaks; also tables in calculations and recent files.</summary>
public class WorksheetFormatVersion4Tests
{
    private const string RegionIdText = "0f8fad5bd9cb469fa165708167e9c2f1";

    private static TableData Table(string? name, bool header, params string[][] rows) =>
        new(name, header, rows.Select(r => (IReadOnlyList<string>)r.ToList()).ToList());

    private static WorksheetDocument RoundTrip(WorksheetDocument document)
    {
        using var stream = new MemoryStream();
        WorksheetFile.Save(document, stream);
        stream.Position = 0;
        return WorksheetFile.Load(stream).Document;
    }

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

    [Fact]
    public void Round_trips_tables_and_page_breaks()
    {
        var table = Table("F", true, ["Load", "Arm"], ["10 kN", "2 m"], ["25 kN", "3 m"]);
        var editor = new WorksheetEditor(new WorksheetDocument());
        editor.Insert(RegionId.New(), RegionKind.Table, 40, 40, string.Empty, table: table);
        editor.InsertPageBreak(200);

        var loaded = RoundTrip(editor.Document);

        Assert.Equal(table, loaded.Regions.Single(r => r.Kind == RegionKind.Table).Table);
        Assert.Equal(200, loaded.Regions.Single(r => r.Kind == RegionKind.PageBreak).Y);
    }

    [Fact]
    public void Version_3_files_open_unchanged()
    {
        var bytes = Archive(3, $$"""{ "regions": [ { "id": "{{RegionIdText}}", "kind": "math", "x": 0, "y": 0, "content": "a\\coloneq1" } ] }""");

        var region = WorksheetFile.Load(new MemoryStream(bytes)).Document.Regions.Single();

        Assert.Equal((RegionKind.Math, @"a\coloneq1"), (region.Kind, region.Content));
        Assert.Null(region.Table);
    }

    [Theory]
    [InlineData("""{ "kind": "table", "content": "" }""", "without cells")]
    [InlineData("""{ "kind": "table", "content": "", "table": { "cells": [["a", "b"], ["c"]] } }""", "same number")]
    [InlineData("""{ "kind": "table", "content": "", "table": { "name": "1x", "cells": [["1"]] } }""", "not a valid variable name")]
    [InlineData("""{ "kind": "table", "content": "", "table": { "cells": [] } }""", "1 to")]
    [InlineData("""{ "kind": "text", "content": "a", "table": { "cells": [["1"]] } }""", "not a table")]
    public void Rejects_invalid_tables(string region, string fragment)
    {
        var fields = region.TrimStart('{').TrimEnd().TrimEnd('}');
        var json = $$"""{ "regions": [ { "id": "{{RegionIdText}}", "x": 0, "y": 0, {{fields}} } ] }""";

        var error = Assert.Throws<WorksheetFileException>(() => WorksheetFile.Load(new MemoryStream(Archive(4, json))));

        Assert.Contains(fragment, error.Message);
    }

    [Fact]
    public void Page_breaks_push_what_follows_to_the_next_page_as_one_undo_step()
    {
        var a = new Region(RegionId.New(), RegionKind.Math, 40, 100, "a");
        var b = new Region(RegionId.New(), RegionKind.Math, 40, 300, "b");
        var editor = new WorksheetEditor(new WorksheetDocument([a, b]));
        var contentHeight = PageGeometry.From(PageSetup.A4).ContentHeight;

        editor.InsertPageBreak(200);

        Assert.Equal(100, editor.Document.Regions.Single(r => r.Id == a.Id).Y);
        Assert.Equal(contentHeight + 100, editor.Document.Regions.Single(r => r.Id == b.Id).Y, 6);   // same place on the next page
        editor.Undo();
        Assert.Equal(300, editor.Document.Regions.Single(r => r.Id == b.Id).Y);
        Assert.Equal(2, editor.Document.Regions.Count);
    }

    [Fact]
    public void Tables_are_edited_as_undo_steps()
    {
        var id = RegionId.New();
        var editor = new WorksheetEditor(new WorksheetDocument());
        editor.Insert(id, RegionKind.Table, 0, 0, string.Empty, table: TableData.Empty(2, 2));

        Assert.True(editor.SetTable(id, Table("x", false, ["1", "2"], ["3", "4"])));
        Assert.False(editor.SetTable(id, Table("x", false, ["1", "2"], ["3", "4"])));   // same cells: no step
        editor.Undo();

        Assert.Equal(TableData.Empty(2, 2), editor.Document.Regions.Single().Table);
        Assert.Throws<ArgumentException>(() => editor.SetTable(id, Table("bad name", false, ["1"])));
        Assert.Throws<ArgumentException>(() => editor.Insert(RegionId.New(), RegionKind.Table, 0, 0, string.Empty));
    }

    [Fact]
    public void A_named_table_defines_a_matrix_for_the_formulas_below_it()
    {
        var table = new Region(RegionId.New(), RegionKind.Table, 40, 40, string.Empty)
        {
            Table = Table("F", true, ["Load"], ["10 kN"], ["25 kN"], ["-5 kN"]),
        };
        var sum = new Region(RegionId.New(), RegionKind.Math, 40, 200, @"F\left[1\right]=");
        var results = new DocumentCalculator().Update(new WorksheetDocument([table, sum]));

        Assert.Empty(results[table.Id].Diagnostics);
        Assert.Equal(25_000, results[sum.Id].Line!.Value!.Value.Magnitude);
    }

    [Theory]
    [InlineData("", "is empty")]
    [InlineData("x", "not a number")]
    [InlineData("1]; y := [2", "not a number")]   // a cell cannot change the definition around it
    [InlineData("2 + 3", "not a number")]
    public void Table_cells_must_be_numbers(string cell, string fragment)
    {
        var table = new Region(RegionId.New(), RegionKind.Table, 0, 0, string.Empty) { Table = Table("T", false, ["1", cell]) };

        var result = new DocumentCalculator().Update(new WorksheetDocument([table]))[table.Id];

        Assert.Contains(fragment, result.Diagnostics.Single().Message);
    }

    [Fact]
    public void Tables_without_a_name_only_show_text()
    {
        var table = new Region(RegionId.New(), RegionKind.Table, 0, 0, string.Empty) { Table = Table(null, true, ["Notes"], ["anything"]) };

        Assert.Empty(new DocumentCalculator().Update(new WorksheetDocument([table])));
    }

    [Fact]
    public void Reports_print_tables_and_page_breaks()
    {
        var editor = new WorksheetEditor(new WorksheetDocument());
        editor.Insert(RegionId.New(), RegionKind.Table, 0, 0, string.Empty, table: Table(null, true, ["a"], ["b"]));
        editor.InsertPageBreak(100);

        var report = ReportBuilder.Build(editor.Document, new DocumentCalculator().Update(editor.Document), new DateOnly(2026, 10, 30));
        var kinds = report.Rows.SelectMany(r => r.Items).Select(i => i.Kind).ToList();

        Assert.Equal([RegionKind.Table, RegionKind.PageBreak], kinds);
        Assert.Equal(0, report.ErrorCount);
    }

    [Fact]
    public void Recent_files_keep_the_newest_existing_worksheets()
    {
        var folder = Directory.CreateTempSubdirectory("engcal-recent-").FullName;
        try
        {
            var settings = Path.Combine(folder, "settings.json");
            var recent = new RecentFiles(settings);
            var files = Enumerable.Range(0, 12).Select(i => Path.Combine(folder, $"w{i}.engcal")).ToList();
            foreach (var file in files)
            {
                File.WriteAllText(file, "x");
                recent.Add(file);
            }
            recent.Add(files[3]);   // opened again: back to the top

            var list = recent.List();
            Assert.Equal(RecentFiles.MaxEntries, list.Count);
            Assert.Equal(files[3], list[0]);
            Assert.Equal(files[11], list[1]);

            File.Delete(files[11]);
            Assert.DoesNotContain(files[11], recent.List());
            recent.Remove(files[3]);
            Assert.DoesNotContain(files[3], recent.List());

            File.WriteAllText(settings, "{ not json");
            Assert.Empty(new RecentFiles(settings).List());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
