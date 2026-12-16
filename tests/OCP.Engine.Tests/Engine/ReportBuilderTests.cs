using OCP.Core.Documents;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Reports;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

public class ReportBuilderTests
{
    private static readonly DateOnly ExportDate = new(2026, 10, 29);

    private static Region Math(double x, double y, string latex) => new(RegionId.New(), RegionKind.Math, x, y, latex);

    private static Report BuildReport(WorksheetDocument document)
    {
        var calculator = new DocumentCalculator(UnitSettings.Preferences(document.Settings));
        return ReportBuilder.Build(document, calculator.Update(document), ExportDate);
    }

    [Fact]
    public void Groups_regions_into_rows_in_reading_order()
    {
        var document = new WorksheetDocument(
        [
            Math(260, 40, @"h\coloneq500mm"),
            new Region(RegionId.New(), RegionKind.Text, 40, 0, "Beam"),
            Math(40, 40, @"b\coloneq300mm"),
            Math(40, 100, @"b\cdot h="),
        ]);

        var report = BuildReport(document);

        Assert.Equal([0.0, 40.0, 100.0], report.Rows.Select(r => r.Y));
        Assert.Equal([@"b\coloneq300mm", @"h\coloneq500mm"], report.Rows[1].Items.Select(i => i.Content));   // left to right
        Assert.Equal(RegionKind.Text, report.Rows[0].Items[0].Kind);
    }

    [Fact]
    public void Includes_results_for_evaluations_only()
    {
        var document = new WorksheetDocument([Math(40, 40, @"b\coloneq300mm"), Math(40, 80, "b=")],
            new DocumentSettings("Structural", 4));

        var report = BuildReport(document);

        Assert.Null(report.Rows[0].Items[0].ResultLatex);
        Assert.Equal(@"300\,\mathrm{mm}", report.Rows[1].Items[0].ResultLatex);
        Assert.Equal(0, report.ErrorCount);
    }

    [Fact]
    public void Prints_a_requested_display_unit_once_with_the_result()
    {
        var document = new WorksheetDocument(
        [
            Math(40, 40, @"q\coloneq\frac{30kN}{2m}"),
            Math(40, 80, @"q=\frac{kN}{m}"),
            Math(40, 120, @"q="),
        ]);

        var report = BuildReport(document);

        Assert.Equal("q=", report.Rows[1].Items[0].Content);
        Assert.Equal(@"15\,\mathrm{kN}/\mathrm{m}", report.Rows[1].Items[0].ResultLatex);
        Assert.Equal("q=", report.Rows[2].Items[0].Content);   // no display unit: unchanged
    }

    [Fact]
    public void Keeps_the_display_unit_in_the_formula_when_there_is_no_result()
    {
        var document = new WorksheetDocument([Math(40, 40, @"x=\frac{kN}{m}")]);   // x is undefined

        var report = BuildReport(document);

        Assert.Equal(@"x=\frac{kN}{m}", report.Rows[0].Items[0].Content);
    }

    [Fact]
    public void Counts_errors_and_warnings_and_keeps_their_messages()
    {
        var document = new WorksheetDocument(
        [
            Math(40, 40, @"a\coloneq1"),
            Math(40, 80, @"a\coloneq2"),             // redefinition warning
            Math(40, 120, @"x+1="),                  // undefined
            Math(40, 160, @"1m+1kg="),               // incompatible units
        ]);

        var report = BuildReport(document);

        Assert.Equal(2, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Contains("not defined", Assert.Single(report.Rows[2].Items[0].Errors));
        Assert.Null(report.Rows[2].Items[0].ResultLatex);
        Assert.Single(report.Rows[1].Items[0].Warnings);
    }

    [Fact]
    public void Leaves_out_empty_regions()
    {
        var report = BuildReport(new WorksheetDocument([Math(40, 40, ""), Math(40, 80, "  "), Math(40, 120, "1=")]));

        Assert.Single(report.Rows);
    }

    [Fact]
    public void Uses_the_title_block_date_or_the_export_date()
    {
        var document = new WorksheetDocument([Math(40, 40, "1=")]);
        Assert.Equal("2026-10-29", BuildReport(document).Date);

        document.TitleBlock = new TitleBlock(Project: "Bridge", Date: "29 Oct 2026");
        var report = BuildReport(document);
        Assert.Equal("29 Oct 2026", report.Date);
        Assert.Equal("Bridge", report.TitleBlock.Project);
    }

    [Fact]
    public void The_title_block_is_saved_with_the_worksheet()
    {
        var document = new WorksheetDocument([Math(40, 40, "1=")])
        {
            TitleBlock = new TitleBlock("Bridge A12", "Deck beam", "C-104", "A. Engineer", "B. Checker", "B", "2026-10-29"),
        };
        using var stream = new MemoryStream();
        WorksheetFile.Save(document, stream);
        stream.Position = 0;

        Assert.Equal(document.TitleBlock, WorksheetFile.Load(stream).Document.TitleBlock);
    }

    [Fact]
    public void A_worksheet_without_a_title_block_does_not_store_one()
    {
        Assert.DoesNotContain("titleBlock", WorksheetFile.SerializeContent(new WorksheetDocument([Math(40, 40, "1=")])));
    }
}
