using System.IO.Compression;
using System.Text;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Tests.Engine;

/// <summary>READEXCEL, READPRN and READCSV: tables from files on disk, read safely.</summary>
public sealed class DataFileTests : IDisposable
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private readonly string _folder = Directory.CreateTempSubdirectory("ocp-data-").FullName;
    private readonly DiskDataFiles _files;

    public DataFileTests() => _files = new DiskDataFiles { Folder = _folder };

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private EvaluationResult Evaluate(string text)
    {
        var parsed = Parser.ParseExpression(text);
        Assert.True(parsed.IsSuccess, parsed.Error?.Message);
        var scope = new DictionaryScope(new Dictionary<string, Binding> { [DataFilesBinding.ScopeName] = new DataFilesBinding(_files) });
        return Evaluator.Evaluate(parsed.Node!, scope);
    }

    private MatrixValue Table(string text)
    {
        var result = Evaluate(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Matrix!;
    }

    private string Error(string text)
    {
        var result = Evaluate(text);
        Assert.False(result.IsSuccess, text);
        return result.Diagnostics[0].Message;
    }

    private static void Entry(ZipArchive zip, string name, string text)
    {
        using var s = zip.CreateEntry(name).Open();
        s.Write(Encoding.UTF8.GetBytes(text));
    }

    // A workbook with Sections (name, h in mm, A in cm²) and a second sheet.
    private string Workbook(string name = "sections.xlsx")
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            Entry(zip, "xl/workbook.xml", $"""<workbook xmlns="{Main}" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Sections" r:id="rId1" /><sheet name="Notes" r:id="rId2" /></sheets></workbook>""");
            Entry(zip, "xl/_rels/workbook.xml.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Target="worksheets/sheet1.xml" /><Relationship Id="rId2" Target="worksheets/sheet2.xml" /></Relationships>""");
            static string Text(string cell, string text) => $"""<c r="{cell}" t="inlineStr"><is><t>{text}</t></is></c>""";
            static string Number(string cell, double value) => $"""<c r="{cell}"><v>{value.ToString(System.Globalization.CultureInfo.InvariantCulture)}</v></c>""";
            Entry(zip, "xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{Main}"><sheetData>""" +
                $"""<row r="1">{Text("A1", "Name")}{Text("B1", "h")}{Text("C1", "A")}</row>""" +
                $"""<row r="2">{Text("A2", "HEB 200")}{Number("B2", 200)}{Number("C2", 78.1)}</row>""" +
                $"""<row r="3">{Text("A3", "HEB 300")}{Number("B3", 300)}{Number("C3", 149)}</row>""" +
                $"""<row r="4">{Text("A4", "IPE 300")}{Number("B4", 300)}</row>""" +
                "</sheetData></worksheet>");
            Entry(zip, "xl/worksheets/sheet2.xml", $"""<worksheet xmlns="{Main}"><sheetData><row r="1">{Number("A1", 42)}</row></sheetData></worksheet>""");
        }
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, memory.ToArray());
        return path;
    }

    [Fact]
    public void READEXCEL_reads_a_range_a_sheet_or_a_cell()
    {
        Workbook();
        var table = Table("READEXCEL(\"sections.xlsx\", \"Sections!A2:C4\")");
        Assert.Equal((3, 3), (table.Rows, table.Columns));
        Assert.Equal("HEB 300", table.TextAt(3));
        Assert.Equal(300, table[1, 1].Magnitude);
        Assert.Equal(0, table[2, 2].Magnitude);                                  // an empty cell is 0…
        Assert.Equal("—", Table("READEXCEL(\"sections.xlsx\", \"Sections!A2:C4\", \"—\")").TextAt(8));   // …or what is given

        var whole = Table("READEXCEL(\"sections.xlsx\")");                       // the first sheet, from A1
        Assert.Equal((4, 3), (whole.Rows, whole.Columns));
        Assert.Equal("Name", whole.TextAt(0));
        Assert.Equal(42, Evaluate("READEXCEL(\"sections.xlsx\", \"Notes\")").Value!.Value.Magnitude);
        Assert.Equal(149, Evaluate("READEXCEL(\"sections.xlsx\", \"Sections!C3\")").Value!.Value.Magnitude);

        // With the lookups: a section's area by its name.
        Assert.Equal(149, Table("vlookup(\"HEB 300\", READEXCEL(\"sections.xlsx\", \"Sections!A2:C4\"), 2)").Elements[0].Magnitude);
        Assert.Contains("not a cell or range", Error("READEXCEL(\"sections.xlsx\", \"Nowhere!A1\")"));
    }

    [Fact]
    public void READCSV_reads_commas_semicolons_and_quotes()
    {
        Write("loads.csv", "case,G,Q\nULS,1.35,1.5\n\"SLS, rare\",1,1\n");
        var table = Table("READCSV(\"loads.csv\")");
        Assert.Equal((3, 3), (table.Rows, table.Columns));
        Assert.Equal("SLS, rare", table.TextAt(6));
        Assert.Equal(1.35, table[1, 1].Magnitude);

        // As French or German Excel writes it: semicolons, decimal commas, and its code page.
        Write("fr.csv", "b;h\n0,2;0,45\n", Encoding.Latin1);
        Assert.Equal(0.45, Table("READCSV(\"fr.csv\")")[1, 1].Magnitude, 12);
        Write("ragged.csv", "1,2,3\n4\n");
        Assert.Equal(0, Table("READCSV(\"ragged.csv\")")[1, 2].Magnitude);      // a short row filled
    }

    [Fact]
    public void READPRN_reads_columns_separated_by_spaces()
    {
        Write("data.prn", "  0   1.5\n  1\t2.5\n\n  2   3.5\n\n");
        var table = Table("READPRN(\"data.prn\")");
        Assert.Equal((4, 2), (table.Rows, table.Columns));                      // a blank line inside is a row of zeros; the end is trimmed
        Assert.Equal(3.5, table[3, 1].Magnitude);
    }

    [Fact]
    public void Paths_are_the_worksheet_s_folder_or_full_and_never_a_network()
    {
        var full = Write("abs.csv", "7");
        Assert.Equal(7, Evaluate("READCSV(\"abs.csv\")").Value!.Value.Magnitude);
        Assert.Equal(7, Evaluate($"READCSV(\"{full.Replace('\\', '/')}\")").Value!.Value.Magnitude);
        Assert.Contains("network", Assert.Throws<DataFileException>(() => _files.Resolve(@"\\server\share\a.csv", [".csv"])).Message);
        Assert.Contains("network", Error("READCSV(\"//server/share/a.csv\")"));
        Assert.Contains("internet", Error("READCSV(\"https://example.com/a.csv\")"));
        Assert.Contains("is not a", Error("READCSV(\"secrets.key\")"));
        Assert.Contains("is not a", Error("READEXCEL(\"loads.csv\")"));
        Assert.Contains("no file", Error("READCSV(\"missing.csv\")"));

        _files.Folder = null;
        Assert.Contains("Save the worksheet first", Error("READCSV(\"abs.csv\")"));
    }

    [Fact]
    public void Without_files_a_formula_says_it_cannot_read()
    {
        var parsed = Parser.ParseExpression("READCSV(\"a.csv\")");
        var result = Evaluator.Evaluate(parsed.Node!, DictionaryScope.Empty);
        Assert.Contains("cannot read files here", result.Diagnostics[0].Message);
    }

    [Fact]
    public void A_file_changed_on_disk_is_noticed()
    {
        var path = Write("loads.csv", "1,2");
        Table("READCSV(\"loads.csv\")");
        Assert.False(_files.Changed());
        File.WriteAllText(path, "1,2,3");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.True(_files.Changed());
        _files.Forget();
        Assert.False(_files.Changed());
    }

    [Fact]
    public void A_worksheet_reads_the_file_from_its_folder()
    {
        Write("loads.csv", "ULS,1.35\nSLS,1");
        var calculator = new OCP.Engine.Worksheet.Sheet { DataFiles = _files };
        var results = calculator.Update(["L := READCSV(\"loads.csv\")", "γ := vlookup(\"ULS\", L, 1)[0]", "γ ="]);
        Assert.False(results[^1].HasErrors, string.Join("; ", results[^1].Diagnostics.Select(d => d.Message)));
        Assert.Equal(1.35, results[^1].Value!.Value.Magnitude, 12);
    }
}
