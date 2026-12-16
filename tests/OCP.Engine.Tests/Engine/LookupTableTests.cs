using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine;
using OCP.Core.Documents;
using OCP.Engine.Evaluation;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>A table brought in as CSV becomes a function every worksheet can call: IPE("IPE 300", "A").</summary>
public class LookupTableTests
{
    // As Excel saves it in French: ; between fields, decimal commas, a unit written cm².
    private const string Sections = "Section;h [mm];b [mm];A (cm²);Grade\r\nIPE 200;200;100;28,5;S235\r\nIPE 300;300;150;53,8;S355\r\nIPE 400;400;180;84,5;\r\n";

    private static FunctionLibrary Library() =>
        FunctionLibrary.Empty.With([TableFunction.From(LookupTableFile.Read("IPE", Sections)).Function!]);

    private static Value? Evaluate(string text) => ExpressionEngine.Evaluate(text, null, Library()).Result;

    [Fact]
    public void A_table_gives_the_value_of_a_row_and_column_with_its_unit()
    {
        var area = (ScalarValue)Evaluate("IPE(\"IPE 300\", \"A\")")!;
        Assert.Equal(53.8e-4, area.Quantity.Magnitude, 10);   // cm² → m²
        Assert.Equal(Dimensions.Area, area.Quantity.Dimension);
        Assert.Equal(0.3, ((ScalarValue)Evaluate("IPE(\"IPE 300\", \"h\")")!).Quantity.Magnitude, 10);
        Assert.Equal("S355", ((TextValue)Evaluate("IPE(\"IPE 300\", \"Grade\")")!).Text);
    }

    [Fact]
    public void A_row_is_found_without_spaces_in_any_case_and_a_column_in_any_case()
    {
        Assert.Equal(28.5e-4, ((ScalarValue)Evaluate("IPE(\"ipe200\", \"a\")")!).Quantity.Magnitude, 10);
    }

    [Theory]
    [InlineData("IPE(\"IPE 500\", \"A\")", "IPE has no row \"IPE 500\" (Section: IPE 200, IPE 300, IPE 400)")]
    [InlineData("IPE(\"IPE 300\", \"Wy\")", "IPE has no column \"Wy\"; its columns are h, b, A, Grade")]
    [InlineData("IPE(\"IPE 400\", \"Grade\")", "IPE has no value for \"IPE 400\" in column \"Grade\"")]
    [InlineData("IPE(\"IPE 300\")", "'IPE' takes a row and a column: IPE(\"IPE 200\", \"h\")")]
    public void A_wrong_row_or_column_says_what_the_table_has(string call, string message)
    {
        var result = ExpressionEngine.Evaluate(call, null, Library());
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void A_table_reads_back_as_written_and_refuses_what_is_not_a_table()
    {
        var table = LookupTableFile.Read("IPE", Sections);
        var again = LookupTableFile.Read("IPE", LookupTableFile.Write(table));

        Assert.Equal(["h", "b", "A", "Grade"], again.Columns.Select(c => c.Name));
        Assert.Equal("cm²", again.Columns[2].Unit);
        Assert.Equal("53.8", again.Rows[1].Cells[2]);
        Assert.Throws<WorksheetFileException>(() => LookupTableFile.Read("IPE", "Section;A\r\nIPE 200;1\r\nipe200;2\r\n"));   // same key twice
        Assert.Throws<WorksheetFileException>(() => LookupTableFile.Read("IPE", "just one line"));
        Assert.NotNull(TableFunction.From(LookupTableFile.Read("T", "Key;x [furlongs]\r\na;1\r\n")).Problem);
    }

    [Fact]
    public void A_drop_down_of_a_tables_rows_picks_the_row_the_formulas_below_ask_for()
    {
        var table = TableFunction.From(LookupTableFile.Read("IPE", Sections)).Function!;
        var choice = table.RowChoice(0, 0);
        var area = new Region(RegionId.New(), RegionKind.Math, 0, 60, @"A_{s}\coloneq IPE\left(Section,\text{""A""}\right)");

        var results = new DocumentCalculator(UnitPreferences.Si, Library()).Update(new WorksheetDocument([choice, area]));

        Assert.Equal("Section", table.RowName);
        Assert.Equal(["IPE 200", "IPE 300", "IPE 400"], choice.Options!.Values.Select(DropDowns.Label));
        Assert.Equal(28.5e-4, results[area.Id].Line!.Value!.Value.Magnitude, 10);   // the first row, picked
    }

    [Theory]
    [InlineData("IPE sections.csv", "IPE_sections")]
    [InlineData("2024 loads.csv", "Table2024_loads")]
    [InlineData("Béton.csv", "Béton")]
    public void A_tables_name_comes_from_its_file(string file, string name) =>
        Assert.Equal(name, LookupTableFile.NameFrom(file));
}
