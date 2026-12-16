using OCP.Core.Documents;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>include("file"): another worksheet's definitions, as Mathcad's Include Worksheet.</summary>
public sealed class IncludeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ocp-include-").FullName;
    private readonly DiskDataFiles _files;

    public IncludeTests() => _files = new DiskDataFiles { Folder = _folder };

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // A worksheet of formulas (LaTeX), saved in the folder.
    private string Save(string name, params string[] formulas)
    {
        var path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var document = new WorksheetDocument(formulas.Select((latex, i) => new Region(RegionId.New(), RegionKind.Math, 0, i * 40, latex)).ToList());
        using var stream = File.Create(path);
        WorksheetFile.Save(document, stream);
        return path;
    }

    private IReadOnlyList<LineResult> Evaluate(params string[] lines)
    {
        var sheet = new Sheet(UnitPreferences.Si) { DataFiles = _files, Includes = new WorksheetIncludes(_files, UnitPreferences.Si) };
        return sheet.Update(lines);
    }

    private static void Ok(LineResult line) =>
        Assert.False(line.HasErrors, string.Join("; ", line.Diagnostics.Select(d => d.Message)));

    [Fact]
    public void The_included_worksheet_s_names_are_defined_below()
    {
        Save("materials.ocp", @"f_{y}\coloneq 355\,\mathrm{MPa}", @"\gamma_{M0}\coloneq 1", @"f_{yd}\coloneq\frac{f_{y}}{\gamma_{M0}}", @"k(x)\coloneq 2\cdot x");

        var lines = Evaluate("include(\"materials.ocp\")", "σ := f_yd / 2", "σ =", "k(3) =");

        Assert.All(lines, Ok);
        Assert.Equal(177.5e6, lines[2].Value!.Value.Magnitude, 3);
        Assert.Equal(6, lines[3].Value!.Value.Magnitude, 12);                    // functions come too
        Assert.True(Evaluate("a := f_yd", "include(\"materials.ocp\")")[0].HasErrors);   // not above the line
    }

    [Fact]
    public void Includes_nest_from_their_own_folder_and_loops_are_caught()
    {
        Save(Path.Combine("lib", "base.ocp"), @"E\coloneq 210\,\mathrm{GPa}");
        Save(Path.Combine("lib", "steel.ocp"), @"\operatorname{include}\left(\text{""base.ocp""}\right)", @"G\coloneq\frac{E}{2.6}");
        var lines = Evaluate("include(\"lib/steel.ocp\")", "G =", "E =");
        Assert.All(lines, Ok);
        Assert.Equal(210e9 / 2.6, lines[1].Value!.Value.Magnitude, 0);

        Save("self.ocp", @"\operatorname{include}\left(\text{""self.ocp""}\right)", @"x\coloneq 1");
        var loop = Evaluate("include(\"self.ocp\")", "x =");
        Ok(loop[1]);                                                              // its own names still come…
        Assert.Contains("1 formula(s) with errors", loop[0].Diagnostics.Single().Message);   // …with a note that its include of itself failed
    }

    [Fact]
    public void A_missing_or_wrong_file_is_an_error_on_the_line()
    {
        Assert.Contains("no file", Evaluate("include(\"nowhere.ocp\")")[0].Diagnostics[0].Message);
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "x");
        Assert.Contains("is not a", Evaluate("include(\"notes.txt\")")[0].Diagnostics[0].Message);
        Assert.Contains("line of its own", SheetEvaluator.Evaluate(["a := include(\"x.ocp\")"])[0].Diagnostics[0].Message);
    }

    [Fact]
    public void A_change_to_an_included_worksheet_is_noticed()
    {
        var path = Save("loads.ocp", @"q\coloneq 5\,\frac{\mathrm{kN}}{\mathrm{m}}");
        Evaluate("include(\"loads.ocp\")");
        Assert.False(_files.Changed());
        Save("loads.ocp", @"q\coloneq 6\,\frac{\mathrm{kN}}{\mathrm{m}}");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.True(_files.Changed());
    }

    [Fact]
    public void The_ribbon_writes_a_path_from_the_worksheet_s_folder()
    {
        var latex = WorksheetIncludes.Latex(@"C:\calcs\lib\steel_S355.ocp", @"C:\calcs");
        Assert.Equal(@"\operatorname{include}\left(\text{""lib/steel\_S355.ocp""}\right)", latex);
        var translated = OCP.Engine.Syntax.LatexTranslator.Translate(latex).Text!;
        Assert.Equal("include(\"lib/steel_S355.ocp\")", translated.Replace(" ", ""));
    }
}
