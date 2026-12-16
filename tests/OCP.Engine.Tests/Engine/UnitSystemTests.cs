using System.IO.Compression;
using System.Text;
using OCP.Core.Documents;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Unit systems (SI, USCS, CGS) and the units chosen per quantity over them.</summary>
public class UnitSystemTests
{
    private static Region Math(double y, string latex) => new(RegionId.New(), RegionKind.Math, 0, y, latex);

    private static string Shown(DocumentSettings settings, string latex)
    {
        var region = Math(0, latex);
        var document = new WorksheetDocument([region], settings);
        var line = new DocumentCalculator(UnitSettings.Preferences(settings)).Update(document)[region.Id].Line!;
        return line.DisplayUnit?.Symbol ?? UnitSettings.Preferences(settings).PreferredUnit(line.Value!.Value.Dimension).Symbol;
    }

    [Fact]
    public void Each_system_shows_results_in_its_own_units()
    {
        var si = new DocumentSettings("SI") { UnitChoices = UnitChoices.None };

        Assert.Equal("N*m", Shown(si, @"3\,\mathrm{kN}\cdot 2\,\mathrm{m}="));
        Assert.Equal("lbf*ft", Shown(si with { UnitPreset = "USCS" }, @"3\,\mathrm{kN}\cdot 2\,\mathrm{m}="));
        Assert.Equal("psi", Shown(si with { UnitPreset = "USCS" }, @"5\,\mathrm{MPa}="));
        Assert.Equal("erg", Shown(si with { UnitPreset = "CGS" }, @"3\,\mathrm{kN}\cdot 2\,\mathrm{m}="));
        Assert.Equal("cm", Shown(si with { UnitPreset = "CGS" }, @"3\,\mathrm{m}="));
    }

    [Fact]
    public void A_unit_chosen_for_a_quantity_takes_the_place_of_the_systems()
    {
        var settings = new DocumentSettings("USCS") { UnitChoices = new UnitChoices(new Dictionary<string, string> { ["moment"] = "kip*ft", ["stress"] = "ksi" }) };

        Assert.Equal("kip*ft", Shown(settings, @"3\,\mathrm{kN}\cdot 2\,\mathrm{m}="));
        Assert.Equal("ksi", Shown(settings, @"5\,\mathrm{MPa}="));
        Assert.Equal("ft", Shown(settings, @"3\,\mathrm{m}="));   // not chosen: the system's
    }

    [Fact]
    public void A_unit_that_cannot_be_read_or_measures_something_else_is_left_out()
    {
        var settings = new DocumentSettings("SI") { UnitChoices = new UnitChoices(new Dictionary<string, string> { ["length"] = "kN", ["stress"] = "banana" }) };

        Assert.Equal("m", Shown(settings, @"3\,\mathrm{m}="));
        Assert.Equal("Pa", Shown(settings, @"5\,\mathrm{MPa}="));
        Assert.Null(UnitSettings.Read(UnitSettings.Quantities.Single(q => q.Id == "length"), "kN"));
    }

    [Fact]
    public void A_new_worksheet_shows_mm_kN_and_MPa_over_SI_as_before()
    {
        Assert.Equal(("SI", UnitChoices.Structural), (DocumentSettings.Default.UnitPreset, DocumentSettings.Default.UnitChoices));
        Assert.Equal("kN*m", Shown(DocumentSettings.Default, @"3\,\mathrm{kN}\cdot 2\,\mathrm{m}="));
        Assert.Equal("MPa", Shown(DocumentSettings.Default, @"5\,\mathrm{N}/\mathrm{mm}^2="));
    }

    [Fact]
    public void Every_offered_unit_measures_its_quantity()
    {
        foreach (var quantity in UnitSettings.Quantities)
            Assert.All(quantity.Choices, c => Assert.True(UnitSettings.Read(quantity, c) is not null, $"{c} for {quantity.Name}"));
        Assert.All(UnitChoices.Structural.Units, c => Assert.NotNull(UnitSettings.Read(UnitSettings.Quantities.Single(q => q.Id == c.Key), c.Value)));
    }

    [Fact]
    public void Reports_say_which_units_are_used()
    {
        Assert.Equal("USCS", UnitSettings.Describe(new DocumentSettings("USCS") { UnitChoices = UnitChoices.None }));
        Assert.Equal("SI, with mm, kN·m", UnitSettings.Describe(new DocumentSettings("SI") { UnitChoices = new UnitChoices(new Dictionary<string, string> { ["moment"] = "kN*m", ["length"] = "mm" }) }));
    }

    [Fact]
    public void The_system_and_the_choices_are_saved_and_read_back()
    {
        var settings = new DocumentSettings("CGS", 5) { UnitChoices = new UnitChoices(new Dictionary<string, string> { ["force"] = "kN" }) };
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([Math(0, "a")], settings), memory);
        memory.Position = 0;

        Assert.Equal(settings, WorksheetFile.Load(memory).Document.Settings);
    }

    private static WorksheetLoadResult Version14(string settingsJson)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Entry(string name, string text)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
            Entry(WorksheetFile.ManifestEntry, """{ "format": "engcal-worksheet", "version": 14 }""");
            Entry(WorksheetFile.WorksheetEntry, $$"""{ "settings": {{settingsJson}}, "regions": [] }""");
        }
        memory.Position = 0;
        return WorksheetFile.Load(memory);
    }

    [Fact]
    public void A_worksheet_saved_with_the_Structural_units_opens_as_SI_with_mm_kN_and_MPa()
    {
        var structural = Version14("""{ "unitPreset": "Structural", "significantDigits": 4 }""");
        var si = Version14("""{ "unitPreset": "SI", "significantDigits": 4 }""");

        Assert.Empty(structural.Warnings);
        Assert.Equal(("SI", UnitChoices.Structural), (structural.Document.Settings.UnitPreset, structural.Document.Settings.UnitChoices));
        Assert.Equal(("SI", UnitChoices.None), (si.Document.Settings.UnitPreset, si.Document.Settings.UnitChoices));
    }
}
