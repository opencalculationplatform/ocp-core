using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Interop.Mathcad;
using OCP.Engine.Worksheet;

namespace OCP.Engine.Reports;

/// <summary>One region as printed.</summary>
/// <param name="X">Left edge on the worksheet, used to keep regions side by side.</param>
/// <param name="Content">LaTeX for a formula, plain text for a text region, the file name of a picture.</param>
/// <param name="ResultLatex">The evaluated result, or null for definitions and errors.</param>
public sealed record ReportItem(
    RegionKind Kind,
    double X,
    string Content,
    string? ResultLatex,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    /// <summary>The region's format, so headings and emphasis print as they show.</summary>
    public RegionFormat Format { get; init; } = RegionFormat.Default;

    /// <summary>A heading's id in the report, which its contents entry links to; null for other items.</summary>
    public string? Anchor { get; init; }

    /// <summary>The picture of an image region, with the size it is shown at.</summary>
    public ImageData? Image { get; init; }

    /// <summary>The cells of a table region.</summary>
    public TableData? Table { get; init; }

    /// <summary>The columns of an input table, as LaTeX.</summary>
    public IReadOnlyList<InputTable.Column>? InputColumns { get; init; }

    /// <summary>The definition of a plot region (title and axis labels) and its points.</summary>
    public PlotData? PlotDefinition { get; init; }

    public PlotResult? Plot { get; init; }

    /// <summary>What a sketch region draws, and its size.</summary>
    public SketchResult? Sketch { get; init; }

    public double? SketchWidth { get; init; }

    public double? SketchHeight { get; init; }

    /// <summary>The settings of an equation solver region and what it found.</summary>
    public SolverData? SolverDefinition { get; init; }

    public SolverView? Solver { get; init; }

    /// <summary>A plugin component's calculation, written out; null for other regions.</summary>
    public ComponentReport? Component { get; init; }

    public double? Width { get; init; }

    public double? Height { get; init; }
}

/// <summary>A check in the report's summary: what is checked, whether it holds, and how much of its limit it uses.</summary>
/// <param name="Latex">The check's formula (σ ≤ f_y), or null for a component's.</param>
/// <param name="Title">A component's title, or null for a formula's.</param>
public sealed record CheckSummary(string? Latex, string? Title, bool Passed, double? Utilization);

/// <summary>Regions that share a line on the worksheet, printed together.</summary>
public sealed record ReportRow(double Y, IReadOnlyList<ReportItem> Items);

/// <param name="Date">The date to print: the title block's, or the export date.</param>
public sealed record Report(
    TitleBlock TitleBlock,
    string Date,
    string UnitPreset,
    int SignificantDigits,
    int ErrorCount,
    int WarningCount,
    IReadOnlyList<ReportRow> Rows)
{
    /// <summary>The worksheet's paper: the report prints on the same size and orientation.</summary>
    public PageSetup Page { get; init; } = PageSetup.Default;

    /// <summary>The size formulas show in, in points, as on the worksheet.</summary>
    public double FormulaSize { get; init; } = 11;

    /// <summary>The font formulas show in; null for the math font.</summary>
    public string? FormulaFont { get; init; }

    /// <summary>Whether the report opens with its title, title block and summary; errors are stated either way.</summary>
    public bool ShowHeader { get; init; } = true;

    /// <summary>The table of contents to print after the header, from the headings; null for none (see ReportOutline).</summary>
    public IReadOnlyList<ContentsEntry>? Contents { get; init; }

    /// <summary>Warnings were left out, so the report cannot say there are none.</summary>
    public bool WarningsHidden { get; init; }

    /// <summary>The worksheet's checks in reading order (σ ≤ f_y =, and components'), for the summary at the top.</summary>
    public IReadOnlyList<CheckSummary> Checks { get; init; } = [];

    /// <summary>The report as the page shows it with warnings hidden: errors still print.</summary>
    public Report WithoutWarnings() => this with
    {
        WarningCount = 0,
        WarningsHidden = true,
        Rows = Rows.Select(row => row with { Items = row.Items.Select(item => item with { Warnings = [] }).ToList() }).ToList(),
    };
}

/// <summary>
/// Turns a calculated worksheet into what a report prints: rows in reading order, each
/// formula with its result and its problems. Errors are counted so the report can say,
/// at the top, that the calculation is not complete.
/// </summary>
public static class ReportBuilder
{
    public static Report Build(WorksheetDocument document, IReadOnlyDictionary<RegionId, RegionResult> results, DateOnly exportDate)
    {
        var format = NumberFormat.Of(document.Settings);
        var units = UnitSettings.Preferences(document.Settings);
        int errors = 0, warnings = 0;
        var rows = new List<ReportRow>();
        var checks = new List<CheckSummary>();

        // A report prints what the page shows; what is hidden still counts in the status line.
        var hidden = Sections.HiddenIn(document);
        foreach (var row in document.InEvaluationOrder().GroupBy(r => r.Y))
        {
            var items = new List<ReportItem>();
            foreach (var region in row.OrderBy(r => r.X))
            {
                if (region.Kind == RegionKind.Section)
                {
                    // A titled section (one a plugin wrote) prints its title as a heading.
                    if (region.Content.Trim().Length > 0)
                        items.Add(new ReportItem(RegionKind.Text, region.X, region.Content, null, [], []) { Format = new RegionFormat(FontSize: region.Generator is null ? 11 : 13, Bold: true, Style: TextStyle.Heading2) });   // modest, as its bar on the worksheet
                    continue;
                }

                if (region.Kind == RegionKind.PageBreak)
                {
                    items.Add(new ReportItem(RegionKind.PageBreak, region.X, string.Empty, null, [], []));
                    continue;
                }

                if (region.Kind == RegionKind.Plot)
                {
                    if (region.Format.EvaluationOff)
                        continue;   // nothing was drawn
                    results.TryGetValue(region.Id, out var plotResult);
                    var plotErrors = plotResult?.Diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList() ?? [];
                    errors += plotErrors.Count;
                    items.Add(new ReportItem(RegionKind.Plot, region.X, string.Empty, null, plotErrors, [])
                    {
                        PlotDefinition = region.Plot,
                        Plot = plotResult?.Plot,
                        Width = region.Width,
                        Height = region.Height,
                    });
                    continue;
                }

                if (region.Kind == RegionKind.Sketch)
                {
                    results.TryGetValue(region.Id, out var sketchResult);
                    var sketchErrors = sketchResult?.Diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList() ?? [];
                    errors += sketchErrors.Count;
                    items.Add(new ReportItem(RegionKind.Sketch, region.X, string.Empty, null, sketchErrors, [])
                    {
                        Sketch = sketchResult?.Sketch,
                        SketchWidth = region.Width,
                        SketchHeight = region.Height,
                    });
                    continue;
                }

                if (region is { Kind: RegionKind.Foreign, Foreign: { } foreign })
                {
                    results.TryGetValue(region.Id, out var foreignResult);
                    var value = ResultFormatting.SavedValue(foreignResult?.Line, format);
                    var foreignWarnings = foreign.Live is null
                        ? [DocumentCalculator.ForeignWarning(foreign).Message]
                        : foreignResult?.Diagnostics.Where(d => !d.IsError).Select(d => d.Message).ToList() ?? [];
                    items.Add(new ReportItem(RegionKind.Foreign, region.X, foreign.Preview, value, [], foreignWarnings));
                    continue;
                }

                if (region.Kind == RegionKind.Script)
                {
                    results.TryGetValue(region.Id, out var scriptResult);
                    var scriptErrors = scriptResult?.Diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList() ?? ["This script was not run."];
                    errors += scriptErrors.Count;
                    items.Add(new ReportItem(RegionKind.Foreign, region.X, region.Content, ResultFormatting.ToLatex(scriptResult?.Line, format), scriptErrors, []));
                    continue;
                }

                if (region.Kind == RegionKind.Program)
                {
                    results.TryGetValue(region.Id, out var programResult);
                    var programErrors = programResult?.Diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList() ?? ["This program was not evaluated."];
                    errors += programErrors.Count;
                    items.Add(new ReportItem(RegionKind.Foreign, region.X, region.Content, ResultFormatting.SavedValue(programResult?.Line, format), programErrors, []));
                    continue;
                }

                if (region is { Kind: RegionKind.Solver, Solver: { } solver })
                {
                    results.TryGetValue(region.Id, out var solverResult);
                    var solverErrors = solverResult?.Diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList() ?? ["This equation solver was not evaluated."];
                    var solverWarnings = solverResult?.Diagnostics.Where(d => !d.IsError).Select(d => d.Message).ToList() ?? [];
                    errors += solverErrors.Count;
                    warnings += solverWarnings.Count;
                    items.Add(new ReportItem(RegionKind.Solver, region.X, solver.Equation, null, solverErrors, solverWarnings)
                    {
                        SolverDefinition = solver,
                        Solver = solverResult?.Solver is { } report ? SolverFormatting.Format(solver, report, units, format) : null,
                    });
                    continue;
                }

                if (region is { Kind: RegionKind.Component, Component: { } component })
                {
                    results.TryGetValue(region.Id, out var componentResult);
                    var componentErrors = componentResult?.Diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList() ?? ["This component was not calculated."];
                    var componentWarnings = componentResult?.Diagnostics.Where(d => !d.IsError).Select(d => d.Message).ToList() ?? [];
                    if (region.Format.EvaluationOff)
                        (componentErrors, componentWarnings) = ([], []);
                    errors += componentErrors.Count;
                    warnings += componentWarnings.Count;
                    var title = componentResult?.Component?.Report?.Title ?? $"{component.Type} ({component.Plugin})";
                    if (!region.Format.EvaluationOff && componentErrors.Count == 0 && componentResult?.Component?.Report is { Status: "passed" or "failed" } checkedReport && !hidden(row.Key))
                        checks.Add(new CheckSummary(null, title, checkedReport.Status == "passed", checkedReport.Utilization));
                    items.Add(new ReportItem(RegionKind.Component, region.X, title, null, componentErrors, componentWarnings)
                    {
                        Component = region.Format.EvaluationOff ? null : componentResult?.Component?.Report,
                    });
                    continue;
                }

                if (region.Kind == RegionKind.Table)
                {
                    results.TryGetValue(region.Id, out var tableResult);
                    var tableErrors = tableResult?.Diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList() ?? [];
                    errors += tableErrors.Count;
                    items.Add(new ReportItem(RegionKind.Table, region.X, string.Empty, null, tableErrors, []) { Table = region.Table, Format = region.Format });
                    continue;
                }

                if (region.Kind == RegionKind.Excel)
                {
                    results.TryGetValue(region.Id, out var excelResult);
                    if (excelResult?.Excel?.ActiveSheet is { } sheet)
                    {
                        var cells = sheet.TextWithin(region.Width ?? double.MaxValue, region.Height ?? double.MaxValue);
                        var warned = excelResult.Excel.Note is { } note ? new[] { note } : [];
                        items.Add(new ReportItem(RegionKind.Table, region.X, string.Empty, null, [], warned) { Table = new TableData(null, false, cells) });
                    }
                    continue;
                }

                if (region.Kind == RegionKind.Image)
                {
                    items.Add(new ReportItem(RegionKind.Image, region.X, region.Content, null, [], [])
                    {
                        Image = region.Image,
                        Width = region.Width,
                        Height = region.Height,
                    });
                    continue;
                }

                if (region.Input is { } column)
                {
                    // Printed once, with its first column, for the whole table.
                    var columns = document.Regions.Where(r => r.Input?.Table == column.Table).OrderBy(r => r.Input!.Index).ToList();
                    if (columns[0].Id != region.Id)
                        continue;
                    var problems = columns.Select(c => results.GetValueOrDefault(c.Id)).ToList();
                    var columnErrors = problems.SelectMany(p => p?.Diagnostics.Where(d => d.IsError).Select(d => d.Message) ?? ["This formula was not evaluated."]).ToList();
                    var columnWarnings = problems.SelectMany(p => p?.Diagnostics.Where(d => !d.IsError).Select(d => d.Message) ?? []).ToList();
                    errors += columnErrors.Count;
                    warnings += columnWarnings.Count;
                    items.Add(new ReportItem(RegionKind.Table, region.X, string.Empty, null, columnErrors, columnWarnings)
                    {
                        InputColumns = columns.Select(c => InputTable.Parse(c.Content)).ToList(),
                    });
                    continue;
                }

                if (string.IsNullOrWhiteSpace(region.Content))
                    continue;

                if (region.Kind == RegionKind.Text)
                {
                    items.Add(new ReportItem(RegionKind.Text, region.X, region.Content, null, [], []) { Format = region.Format, Width = region.Width });
                    continue;
                }

                results.TryGetValue(region.Id, out var result);
                var regionErrors = result?.Diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList() ?? [];
                var regionWarnings = result?.Diagnostics.Where(d => !d.IsError).Select(d => d.Message).ToList() ?? [];
                if (result is null)
                    regionErrors.Add("This formula was not evaluated.");
                errors += regionErrors.Count;
                warnings += regionWarnings.Count;

                var resultLatex = ResultFormatting.ToLatex(result?.Line, format);
                // "r=kN/m": the result carries the unit, so the report does not show it twice.
                var content = resultLatex is not null || region.Format.EvaluationOff ? ResultUnits.Formula(region, result?.Text) : region.Content;
                if (result?.Line?.Check is { } check && regionErrors.Count == 0 && !region.Format.EvaluationOff && !hidden(row.Key))
                    checks.Add(new CheckSummary(content, null, check.Passed, check.Utilization));
                items.Add(new ReportItem(RegionKind.Math, region.X, content, resultLatex, regionErrors, regionWarnings) { Format = region.Format, Width = region.Width });
            }

            if (items.Count > 0 && !hidden(row.Key))
                rows.Add(new ReportRow(row.Key, items));
        }

        var titleBlock = document.TitleBlock;
        var date = string.IsNullOrWhiteSpace(titleBlock.Date) ? exportDate.ToString("yyyy-MM-dd") : titleBlock.Date;
        return new Report(titleBlock, date, UnitSettings.Describe(document.Settings), document.Settings.SignificantDigits, errors, warnings, rows)
        {
            Page = document.PageSetup,
            Checks = checks,
        };
    }
}

/// <summary>How an evaluated line's result is written, on screen and in reports.</summary>
public static class ResultFormatting
{
    /// <summary>
    /// LaTeX for an evaluation's value in its display unit, or a definition's when it ends in
    /// '='; null for other definitions and lines with errors.
    /// </summary>
    public static string? ToLatex(LineResult? line, NumberFormat format) =>
        line is { ScriptValues: { } outputs, HasErrors: false } ? ScriptLatex(outputs, format) :
        Value(line, format) is { } value && format.ShowValues && line?.Substituted is { } substituted && Written(substituted, format) is { } values
            ? $"{values}={value}"
            : Value(line, format);

    /// <summary>
    /// A number's or text's result as plain text, for the clipboard: 14.29 kN, 3.333×10⁻¹, a
    /// text as it is; null for matrices, complex numbers, symbolic results and lines with errors.
    /// </summary>
    public static string? ToText(LineResult? line, NumberFormat format) => line switch
    {
        null or { HasErrors: true } or { SymbolicLatex: not null } or { Complex: not null } => null,
        { DisplayMagnitude: { } magnitude, DisplayUnit: { } unit } => unit.Symbol.Length == 0
            ? NumberFormatter.Format(magnitude, format)
            : $"{NumberFormatter.Format(magnitude, format)} {unit.Symbol}",
        { Text: { } text } => text,
        _ => null,
    };

    // A script's outputs, one after another: M = 12.5 kN·m,  v = [3 values],  "OK".
    private static string ScriptLatex(IReadOnlyList<(string Name, Value? Value, Unit? Unit)> outputs, NumberFormat format) =>
        string.Join(@",\quad ", outputs.Select(o => $"{Names.Latex(o.Name)}=" + o.Value switch
        {
            ScalarValue { Quantity: var q } when o.Unit is { } unit => LatexFormatter.Quantity(q.In(unit), unit.Symbol, format),
            ScalarValue { Quantity: var q } => LatexFormatter.Number(q.Magnitude, format),
            TextValue t => LatexFormatter.Text(t.Text),
            MatrixValue m => $@"\text{{{(m.IsVector ? $"{m.Elements.Count} values" : $"{m.Rows} × {m.Columns} matrix")}}}",
            _ => "?",
        }));

    // The formula with its values, or null when it cannot be written (an integral, a condition…).
    private static string? Written(Syntax.ExpressionNode node, NumberFormat format)
    {
        try
        {
            return Symbolic.ExpressionLatex.Write(node, format);
        }
        catch (Symbolic.SymbolicError)
        {
            return null;
        }
    }

    private static string? Value(LineResult? line, NumberFormat format)
    {
        // →: the symbolic result, for evaluations and definitions alike.
        if (line is { SymbolicLatex: { } symbolicResult, HasErrors: false })
            return symbolicResult;
        if (line is not ({ Kind: LineKind.Evaluation } or { Kind: LineKind.Definition, ShowsValue: true }) || line.HasErrors)
            return null;
        if (line.Check is { } check)
            return Checks.Latex(check, format);   // OK or NOT OK, rather than 1 or 0
        if (line is { DisplayMagnitude: { } magnitude, DisplayUnit: { } unit })
            return LatexFormatter.Quantity(magnitude, unit.Symbol, format);
        if (line is { Text: { } text })
            return LatexFormatter.Text(text);
        if (line is { SymbolicLatex: { } symbolic })
            return symbolic;
        if (line is { Complex: { } complex, DisplayUnit: { } complexUnit })
            return Complex(complex, complexUnit, format);
        if (line is { Matrix: { } matrix, MatrixUnits: { } units })
        {
            // Each element in its own unit, laid out as the matrix is.
            var rows = Enumerable.Range(0, matrix.Rows).Select(r => string.Join(" & ", Enumerable.Range(0, matrix.Columns).Select(c =>
            {
                var i = r * matrix.Columns + c;
                return matrix.TextAt(i) is { } text ? LatexFormatter.Text(text)
                    : matrix.Imaginary(i) != 0 ? Complex(new ComplexValue(matrix.Elements[i].Magnitude, matrix.Imaginary(i), matrix.Elements[i].Dimension), units[i], format)
                    : LatexFormatter.Quantity(matrix.Elements[i].In(units[i]), units[i].Symbol, format);
            })));
            return $@"\begin{{bmatrix}}{string.Join(@"\\", rows)}\end{{bmatrix}}";
        }
        return null;
    }

    /// <summary>
    /// A complex number as Mathcad shows it: 3+4i, (3+4i) mm with a unit. A part smaller than
    /// 1e−15 of the other (rounding, as in e^(iπ)) is left out, as Mathcad's zero threshold does.
    /// </summary>
    public static string Complex(ComplexValue value, Unit unit, NumberFormat format)
    {
        var scale = unit.Scale;
        var (re, im) = (value.Re / scale, value.Im / scale);
        var size = Math.Max(Math.Abs(re), Math.Abs(im));
        if (Math.Abs(re) < 1e-15 * size) re = 0;
        if (Math.Abs(im) < 1e-15 * size) im = 0;
        string number;
        if (im == 0)
            return LatexFormatter.Quantity(re, unit.Symbol, format);
        var imaginary = (Math.Abs(im) == 1 ? "" : LatexFormatter.Number(Math.Abs(im), format)) + "i";
        number = re == 0
            ? (im < 0 ? "-" : "") + imaginary
            : $"{LatexFormatter.Number(re, format)}{(im < 0 ? "-" : "+")}{imaginary}";
        return unit.Symbol.Length == 0 ? number : $@"\left({number}\right)\,{LatexFormatter.Unit(unit.Symbol)}";
    }

    /// <summary>The value a read-only Mathcad region last had (a number with its unit, or a text); null when there is none.</summary>
    public static string? SavedValue(LineResult? line, NumberFormat format) => line switch
    {
        null or { HasErrors: true } => null,
        { DisplayMagnitude: { } magnitude, DisplayUnit: { } unit } => LatexFormatter.Quantity(magnitude, unit.Symbol, format),
        { Text: { } text } => LatexFormatter.Text(text),
        { Matrix: not null } => Value(line with { ShowsValue = true }, format),
        _ => null,
    };
}
