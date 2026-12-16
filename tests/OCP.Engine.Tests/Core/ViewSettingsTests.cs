using OCP.Core.Persistence;

namespace OCP.Tests.Core;

public class ViewSettingsTests
{
    [Fact]
    public void Remembers_the_font_and_size_of_formulas_and_starts_at_mathcads_size()
    {
        var folder = Directory.CreateTempSubdirectory("engcal-view-").FullName;
        try
        {
            var path = Path.Combine(folder, "view.json");
            Assert.Equal(11, new ViewSettingsFile(path).Load().FormulaSize);

            new ViewSettingsFile(path).Save(new ViewSettings(FormulaFont: "Times New Roman", FormulaSize: 13));
            Assert.Equal(("Times New Roman", 13.0), (new ViewSettingsFile(path).Load().FormulaFont, new ViewSettingsFile(path).Load().FormulaSize));

            // As saved before formulas had settings.
            File.WriteAllText(path, """{ "showProblems": false, "showWarnings": false }""");
            var older = new ViewSettingsFile(path).Load();
            Assert.False(older.ShowProblems);
            Assert.Equal((null, 11.0), (older.FormulaFont, older.FormulaSize));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Remembers_reports_without_a_header_and_has_one_in_older_settings()
    {
        var folder = Directory.CreateTempSubdirectory("engcal-view-").FullName;
        try
        {
            var path = Path.Combine(folder, "view.json");
            File.WriteAllText(path, """{ "showWarnings": false }""");
            Assert.True(new ViewSettingsFile(path).Load().ReportHeader);

            new ViewSettingsFile(path).Save(new ViewSettings(ReportHeader: false));
            Assert.False(new ViewSettingsFile(path).Load().ReportHeader);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Remembers_formula_shortcuts_turned_off_and_changed()
    {
        var folder = Directory.CreateTempSubdirectory("engcal-view-").FullName;
        try
        {
            var path = Path.Combine(folder, "view.json");
            Assert.True(new ViewSettingsFile(path).Load().FormulaShortcuts);

            var changes = new Dictionary<string, string?> { ["nn"] = null, ["kNm"] = @"\mathrm{kN}\cdot\mathrm{m}" };
            new ViewSettingsFile(path).Save(new ViewSettings(FormulaShortcuts: false, ShortcutChanges: changes));
            var loaded = new ViewSettingsFile(path).Load();

            Assert.False(loaded.FormulaShortcuts);
            Assert.Equal(changes, loaded.ShortcutChanges);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Only_a_shortcut_that_can_be_typed_reaches_the_page()
    {
        var changes = new Dictionary<string, string?>
        {
            ["nn"] = null,
            ["dx"] = @"\mathrm{d}x",
            ["a b"] = "x",
            [""] = "x",
            [new string('x', ViewSettings.MaxShortcutLength + 1)] = "x",
            ["big"] = new string('x', ViewSettings.MaxShortcutLatexLength + 1),
            ["bell"] = "\u0007",
        };

        var kept = ViewSettings.CheckedShortcuts(changes);

        Assert.Equal(["dx", "nn"], kept.Keys.Order());
        Assert.Null(kept["nn"]);
        Assert.Empty(ViewSettings.CheckedShortcuts(null));
    }

    [Fact]
    public void Shows_everything_until_told_otherwise_and_remembers()
    {
        var folder = Directory.CreateTempSubdirectory("engcal-view-").FullName;
        try
        {
            var path = Path.Combine(folder, "new", "view.json");
            Assert.Equal(new ViewSettings(ShowProblems: true, ShowWarnings: true), new ViewSettingsFile(path).Load());

            new ViewSettingsFile(path).Save(new ViewSettings(ShowProblems: false, ShowWarnings: false));
            Assert.Equal(new ViewSettings(ShowProblems: false, ShowWarnings: false), new ViewSettingsFile(path).Load());

            File.WriteAllText(path, "{ not json");
            Assert.Equal(new ViewSettings(), new ViewSettingsFile(path).Load());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Remembers_a_paper_without_its_grid_and_has_the_grid_in_older_settings()
    {
        var folder = Directory.CreateTempSubdirectory("engcal-view-").FullName;
        try
        {
            var path = Path.Combine(folder, "view.json");
            File.WriteAllText(path, """{ "showWarnings": false }""");
            Assert.True(new ViewSettingsFile(path).Load().ShowGrid);

            new ViewSettingsFile(path).Save(new ViewSettings(ShowGrid: false));
            Assert.False(new ViewSettingsFile(path).Load().ShowGrid);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
