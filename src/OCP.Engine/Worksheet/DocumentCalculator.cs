using System.Text.Json;
using System.Text.RegularExpressions;
using OCP.Core.Diagnostics;
using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Interop.Mathcad;
using OCP.Engine.Solving;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <param name="Text">The EngCal text the region's LaTeX was read as, or null if it could not be read.</param>
/// <param name="Line">The evaluated line, or null for an empty region or one whose LaTeX could not be read.</param>
/// <param name="Diagnostics">Errors and warnings, including LaTeX translation errors.</param>
public sealed record RegionResult(RegionId Id, string? Text, LineResult? Line, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.IsError);

    /// <summary>What a plot region draws, in display units; null for other regions and failed plots.</summary>
    public PlotResult? Plot { get; init; }

    /// <summary>What a sketch region draws; null for other regions and a sketch that cannot be drawn.</summary>
    public SketchResult? Sketch { get; init; }

    /// <summary>An Excel sheet as it stands with its inputs; null for other regions.</summary>
    public ExcelRegionView? Excel { get; init; }

    /// <summary>What an equation solver region found, including its failures; null for other regions.</summary>
    public SolverReport? Solver => Line?.Solver;

    /// <summary>What a component region calculated, or that its plugin is missing; null for other regions.</summary>
    public ComponentOutcome? Component { get; init; }
}

/// <summary>
/// Evaluates a worksheet document: math regions in reading order become the lines of a
/// <see cref="Sheet"/>, so edits re-evaluate only what they affect. Text regions are
/// ignored by the calculation. Equation solvers are lines too, so their solution is defined
/// for the formulas below them and is re-solved when an input above changes.
/// </summary>
public sealed partial class DocumentCalculator(UnitPreferences? preferences = null, FunctionLibrary? library = null, IComponentHost? components = null)
{
    private readonly Sheet _sheet = new(preferences, library) { ComponentHost = components };
    private readonly IComponentHost? _components = components;

    /// <summary>Runs the worksheet's Python scripts; null (the default) leaves them off, each saying so.</summary>
    public IScriptHost? ScriptHost
    {
        get => _sheet.ScriptHost;
        set => _sheet.ScriptHost = value;
    }
    private Dictionary<RegionId, ComponentOutcome> _missing = [];
    // Regions a plugin wrote: their names are meant to be written again by the next section of the same kind.
    private HashSet<RegionId> _generated = [];
    private List<(RegionId Id, LatexTranslation Translation)> _order = [];
    // Translations by LaTeX, kept for the regions of the last update: typing changes one
    // region at a time, so the others are not translated again.
    private Dictionary<string, LatexTranslation> _translations = new(StringComparer.Ordinal);
    private List<(RegionId Id, (RawPlot? Plot, IReadOnlyList<Diagnostic> Diagnostics) Result)> _plots = [];
    private List<(RegionId Id, (RawSketch? Sketch, IReadOnlyList<Diagnostic> Diagnostics) Result)> _sketches = [];
    private Core.Formatting.NumberFormat _format = Core.Formatting.NumberFormat.Default;
    private Dictionary<RegionId, ForeignData> _foreign = [];
    private HashSet<RegionId> _internal = [];
    private Dictionary<RegionId, (string Signature, ExcelRegionView View)> _excelViews = [];

    public UnitPreferences Preferences
    {
        get => _sheet.Preferences;
        set => _sheet.Preferences = value;
    }

    /// <summary>Where READEXCEL, READPRN and READCSV read from; null reads nothing.</summary>
    public IDataFiles? DataFiles
    {
        get => _sheet.DataFiles;
        set => _sheet.DataFiles = value;
    }

    /// <summary>Evaluates every line again on the next update: after a data file changed on disk.</summary>
    public void Reread() => _sheet.Reread();

    /// <summary>Where include("file") lines find other worksheets; null includes nothing.</summary>
    public IWorksheetIncludes? Includes
    {
        get => _sheet.Includes;
        set => _sheet.Includes = value;
    }

    /// <summary>
    /// Values given to the worksheet from outside, by name: the first formula defining such a name
    /// takes the value given instead of its own (a worksheet component's inputs). Null gives none.
    /// </summary>
    public IReadOnlyDictionary<string, Quantity>? Given
    {
        get => _sheet.Given;
        set => _sheet.Given = value;
    }

    /// <summary>The name a formula's EngCal text defines with ":=", or null (a function, an evaluation…).</summary>
    public static string? DefinedName(string? text) =>
        text is not null && DefinitionStart().Match(text) is { Success: true } match ? match.Groups["name"].Value : null;

    [GeneratedRegex(@"^\s*(?<name>[^\s:=(\[\]),]+)\s*:=")]
    private static partial Regex DefinitionStart();

    /// <summary>Every name the worksheet defines after its last line: what including it gives.</summary>
    public IReadOnlyDictionary<string, Binding> Defined() => _sheet.Defined();

    /// <summary>1-based positions, among math regions in reading order, of those the last update evaluated.</summary>
    public IReadOnlyList<int> LastEvaluatedLines => _sheet.LastEvaluatedLines;

    /// <summary>
    /// The definition a named table makes: <c>Name := [row; row]</c>. Each value cell is parsed
    /// on its own and must be a number with an optional unit, so a cell can never change the
    /// structure of the definition built around it.
    /// </summary>
    public static LatexTranslation TableDefinition(TableData table)
    {
        var rows = new List<string>();
        var number = 0;
        foreach (var row in table.ValueRows)
        {
            var cells = new List<string>();
            foreach (var cell in row)
            {
                number++;
                var text = cell.Trim();
                if (text.Length == 0)
                    return TableError($"Cell {number} of table {table.Name} is empty; every value cell needs a number, e.g. 10 kN.");
                var parsed = Parser.ParseExpression(text);
                var literal = parsed.Node is UnaryExpression { Operator: UnaryOperator.Negate, Operand: var operand } ? operand : parsed.Node;
                if (literal is not (NumberLiteral or QuantityLiteral))
                    return TableError($"Cell {number} of table {table.Name} (\"{text}\") is not a number with an optional unit, e.g. 10 kN.");
                cells.Add(text);
            }
            rows.Add(string.Join(", ", cells));
        }
        return new LatexTranslation($"{table.Name} := [{string.Join("; ", rows)}]", null);
    }

    /// <summary>
    /// The definition a foreign region makes with the value its program last calculated:
    /// <c>Name := value</c>. The value must be a number with an optional unit, so the file
    /// cannot put anything else into the calculation.
    /// </summary>
    public static LatexTranslation ForeignDefinition(ForeignData foreign)
    {
        if (foreign.Name is null)
            return new LatexTranslation(string.Empty, null);   // defines nothing
        // It does define the name, to a value not known here: an earlier value must not carry on.
        var unknown = new LatexTranslation(Sheet.UnknownPrefix + foreign.Name, null);
        if (foreign.Value is null)
            return unknown;
        var parsed = Parser.ParseExpression(foreign.Value);
        var literal = parsed.Node is UnaryExpression { Operator: UnaryOperator.Negate, Operand: var operand } ? operand : parsed.Node;
        var vector = literal is MatrixLiteral matrix && matrix.Rows.All(row => row.All(e => e is NumberLiteral or QuantityLiteral or UnaryExpression { Operand: NumberLiteral or QuantityLiteral }));
        return literal is NumberLiteral or QuantityLiteral || parsed.Node is TextLiteral || vector
            ? new LatexTranslation($"{foreign.Name} := {foreign.Value}", null)
            : unknown;
    }

    /// <summary>The warning a foreign region always carries: its value is not EngCal's.</summary>
    public static Diagnostic ForeignWarning(ForeignData foreign) => new(DiagnosticCode.Redefinition,
        foreign.Value is null
            ? "This Mathcad region is read-only and OCP cannot calculate it, so it defines nothing here."
            : $"This Mathcad region is read-only: {foreign.Name} is the value Mathcad last calculated, not recalculated by OCP.",
        default, DiagnosticSeverity.Warning);

    // excel["Results!D5"] := expression
    [GeneratedRegex(@"^\s*excel\s*\[\s*""(?<address>[^""]*)""\s*\]\s*:=\s*(?<value>.+)$", RegexOptions.Singleline)]
    private static partial Regex ExcelInputLine();

    /// <summary>The cell and expression of an Excel component's input, read from a formula's EngCal text; null for any other.</summary>
    public static (string Address, string Expression)? ExcelInputOf(string text) =>
        ExcelInputLine().Match(text) is { Success: true } match ? (match.Groups["address"].Value, match.Groups["value"].Value) : null;

    // The inputs of each Excel component, as its formulas now stand. A disabled one sends nothing.
    private Dictionary<string, List<ExcelLineInput>> ExcelInputs(WorksheetDocument document)
    {
        var components = new Dictionary<string, List<ExcelLineInput>>(StringComparer.Ordinal);
        _sheet.Workbooks.Clear();
        foreach (var region in document.Regions)
        {
            if (region.Workbook is { } data && ExcelWorkbook.From(data.Workbook) is { } book)
                _sheet.Workbooks[data.Component] = book;
        }
        foreach (var region in document.InEvaluationOrder())
        {
            if (region.Excel is not { } row)
                continue;
            if (!components.TryGetValue(row.Component, out var inputs))
                components[row.Component] = inputs = [];
            if (!region.Format.EvaluationOff && LatexTranslator.Translate(region.Content).Text is { } text && ExcelInputOf(text) is var (address, expression))
                inputs.Add(new ExcelLineInput(address, expression));
        }
        return components;
    }

    private LatexTranslation ExcelRowLine(ExcelRow row, Region region, string text, Dictionary<string, List<ExcelLineInput>> components)
    {
        if (ExcelInputOf(text) is var (_, expression))
            return new LatexTranslation(Sheet.ExcelInputPrefix + expression, null);
        var line = new ExcelLine(row.Component, text, region.Content == row.Imported ? row.Saved : null, components[row.Component])
        {
            Stamp = _sheet.Workbooks.GetValueOrDefault(row.Component)?.Stamp,
        };
        return new LatexTranslation(Sheet.ExcelPrefix + JsonSerializer.Serialize(line), null);
    }

    // A program's line, or what is wrong with it: as text, or written as a formula.
    private static LatexTranslation ProgramDefinition(Func<ProgramLine> read)
    {
        try
        {
            return new LatexTranslation(Sheet.ProgramPrefix + JsonSerializer.Serialize(read()), null);
        }
        catch (ProgramSyntaxException e)
        {
            return new LatexTranslation(null, new Diagnostic(DiagnosticCode.InvalidArgument, e.Message, default));
        }
    }

    /// <summary>
    /// The line of a component region: its parameters, with the defaults of those it does not
    /// set. A component whose plugin is not available defines its name as unknown, so formulas
    /// below say so rather than use an earlier value.
    /// </summary>
    private LatexTranslation ComponentDefinition(Region region, ComponentData data)
    {
        if (_components?.Shape(data.Plugin, data.Type) is not { } shape)
        {
            var message = $"The plugin \"{data.Plugin}\" that made this component is not installed or is disabled. The component is kept unchanged and calculates again when the plugin is enabled.";
            _missing[region.Id] = new ComponentOutcome(null, [new Diagnostic(DiagnosticCode.InvalidArgument, message, default, DiagnosticSeverity.Warning)]) { Missing = true };
            return new LatexTranslation(data.Name is null ? string.Empty : Sheet.UnknownPrefix + data.Name, null);
        }
        string ValueOf(string key) => data.Values.TryGetValue(key, out var value) ? value : shape.Defaults.GetValueOrDefault(key) ?? string.Empty;
        var line = new ComponentLine(
            region.Id.ToString(), data.Plugin, data.Type, data.TypeVersion, data.Name,
            shape.ExpressionKeys.Select(key => new ComponentLineInput(key, ValueOf(key))).ToList(),
            shape.ChoiceKeys.ToDictionary(key => key, ValueOf, StringComparer.Ordinal),
            _components.Stamp(data.Plugin));
        return new LatexTranslation(Sheet.ComponentPrefix + JsonSerializer.Serialize(line), null);
    }

    private static LatexTranslation TableError(string message) =>
        new(null, new Diagnostic(DiagnosticCode.InvalidArgument, message, default));

    public IReadOnlyDictionary<RegionId, RegionResult> Update(WorksheetDocument document)
    {
        var translations = new Dictionary<string, LatexTranslation>(StringComparer.Ordinal);
        _sheet.ArrayOrigin = document.Settings.ArrayOrigin;
        _format = Core.Formatting.NumberFormat.Of(document.Settings);
        _foreign = document.Regions.Where(r => r.Foreign is not null).ToDictionary(r => r.Id, r => r.Foreign!);
        _internal = document.Regions.Where(r => r.Excel is not null || r.Kind is RegionKind.Program or RegionKind.Component || r.Kind == RegionKind.Math && ProgramLatex.IsProgram(r.Content))
            .Select(r => r.Id).ToHashSet();
        var components = ExcelInputs(document);
        _missing = [];
        _generated = document.Regions.Where(r => r.Generated is not null).Select(r => r.Id).ToHashSet();
        var given = new HashSet<string>(StringComparer.Ordinal);   // names already given: only the first definition takes the value
        _order = document.InEvaluationOrder()
            .Where(IsLine)
            .Select(region =>
            {
                if (region.Format.EvaluationOff)
                    return (region.Id, new LatexTranslation(string.Empty, null));   // shown, but it defines nothing
                if (region.Table is { } table)
                    return (region.Id, TableDefinition(table));
                if (region.Solver is { } solver)
                    return (region.Id, new LatexTranslation(Sheet.SolverLine(solver), null));
                if (region.Foreign is { } foreign)
                {
                    // A line EngCal calculates itself, or the saved value.
                    return (region.Id, foreign.Live?.StartsWith(Sheet.ProgramPrefix, StringComparison.Ordinal) == true
                        ? new LatexTranslation(foreign.Live, null)
                        : ForeignDefinition(foreign));
                }
                if (region.Component is { } component)
                    return (region.Id, ComponentDefinition(region, component));
                if (region.Kind == RegionKind.Program)
                    return (region.Id, ProgramDefinition(() => ProgramText.Parse(region.Content)));
                if (region.Kind == RegionKind.Script)
                    return (region.Id, new LatexTranslation(Sheet.ScriptLine(region.Content), null));
                if (region.Kind == RegionKind.Math && ProgramLatex.IsProgram(region.Content))
                    return (region.Id, ProgramDefinition(() => ProgramLatex.Parse(region.Content)));
                if (!translations.TryGetValue(region.Content, out var translation))
                {
                    translation = _translations.TryGetValue(region.Content, out var cached) ? cached : LatexTranslator.Translate(region.Content);
                    // Only a solver region may become a solver line.
                    if (translation.Text?.StartsWith(Sheet.SolverPrefix[0]) == true)
                        translation = new LatexTranslation(null, new Diagnostic(DiagnosticCode.UnexpectedCharacter, "The formula contains a control character.", default));
                    translations[region.Content] = translation;
                }
                if (Given is { Count: > 0 } values && region.Excel is null && DefinedName(translation.Text) is { } name
                    && values.TryGetValue(name, out var value) && given.Add(name))
                    return (region.Id, new LatexTranslation(Sheet.GivenLine(name, value), null));
                return (region.Id, region.Excel is { } row && translation.Text is { } text ? ExcelRowLine(row, region, text, components) : translation);
            })
            .ToList();
        _translations = translations;

        // A region whose LaTeX cannot be read takes part as a blank line: it defines nothing.
        _sheet.Update(_order.Select(entry => entry.Translation.Text ?? string.Empty).ToList());

        // Plots see the definitions above them, like a formula in their place.
        _plots = [];
        _sketches = [];
        var ordered = document.InEvaluationOrder().ToList();
        var linesAbove = 0;
        var excelInputs = new Dictionary<string, List<(string Address, string Expression, int Line)>>(StringComparer.Ordinal);
        foreach (var region in ordered)
        {
            if (IsLine(region))
                linesAbove++;
            else if (region.Plot is { } plot)
                _plots.Add((region.Id, region.Format.EvaluationOff ? (null, []) : PlotEvaluator.Evaluate(plot, _sheet.ScopeAfter(linesAbove))));
            else if (region.Sketch is { } sketch)
                _sketches.Add((region.Id, SketchEvaluator.Evaluate(sketch, _sheet.ScopeAfter(linesAbove))));   // like a plot: what is above it
            if (region.Excel is { } row && !region.Format.EvaluationOff && LatexTranslator.Translate(region.Content).Text is { } text && ExcelInputOf(text) is var (address, expression))
            {
                if (!excelInputs.TryGetValue(row.Component, out var inputs))
                    excelInputs[row.Component] = inputs = [];
                inputs.Add((address, expression, linesAbove));
            }
        }
        UpdateExcelViews(document, excelInputs);
        return Results;
    }

    // Each Excel sheet with what its input formulas send, each seen from where it stands.
    private void UpdateExcelViews(WorksheetDocument document, Dictionary<string, List<(string Address, string Expression, int Line)>> components)
    {
        var views = new Dictionary<RegionId, (string, ExcelRegionView)>();
        foreach (var region in document.Regions)
        {
            if (region.Workbook is not { } data)
                continue;
            if (ExcelWorkbook.From(data.Workbook) is not { } book)
            {
                views[region.Id] = (string.Empty, new ExcelRegionView([], string.Empty, "OCP cannot read this workbook."));
                continue;
            }

            string? why = book.Problem;
            var inputs = new List<ExcelInput>();
            foreach (var (address, expression, line) in components.GetValueOrDefault(data.Component) ?? [])
            {
                if (Parser.ParseExpression(expression).Node is not { } node)
                {
                    why ??= $"\"{expression}\" cannot be read";
                    continue;
                }
                var result = Evaluator.Evaluate(node, _sheet.ScopeAfter(line));
                why ??= result.Diagnostics.FirstOrDefault(d => d.IsError)?.Message;
                if (result.Result is { } value && Sheet.Cells(value) is { } cells)
                    inputs.Add(new ExcelInput(address, cells));
            }

            var signature = $"{book.Stamp}|{why}|{JsonSerializer.Serialize(inputs.Select(i => new { i.Address, Values = i.Values.Cast<object?>().ToList() }))}";
            if (_excelViews.TryGetValue(region.Id, out var last) && last.Signature == signature)
            {
                views[region.Id] = last;
                continue;
            }
            try
            {
                var sheets = book.Views(why is null ? book.Calculate(inputs) : null);
                views[region.Id] = (signature, new ExcelRegionView(sheets, book.ActiveSheet, why is null ? null : $"Showing the values Excel saved: {why}."));
            }
            catch (ExcelUnsupportedException e)
            {
                views[region.Id] = (signature, new ExcelRegionView(book.Views(null), book.ActiveSheet, $"Showing the values Excel saved: {e.Message}."));
            }
        }
        _excelViews = views;
    }

    private static bool IsLine(Region region) => region.Kind is RegionKind.Math or RegionKind.Solver or RegionKind.Foreign or RegionKind.Program or RegionKind.Script or RegionKind.Component || region.Table?.Name is not null;

    /// <summary>Results of the last update, re-formatted for the current preferences.</summary>
    public IReadOnlyDictionary<RegionId, RegionResult> Results
    {
        get
        {
            var lines = _sheet.Results;
            var results = new Dictionary<RegionId, RegionResult>();
            for (var i = 0; i < _order.Count; i++)
            {
                var (id, translation) = _order[i];
                // A solver line is internal: it is not shown as what the region was read as.
                var text = translation.Text?.StartsWith(Sheet.SolverPrefix[0]) == true ? null : translation.Text;
                results[id] = translation.IsSuccess
                    ? new RegionResult(id, text, lines[i].Kind == LineKind.Blank ? null : lines[i], lines[i].Diagnostics)
                    : new RegionResult(id, null, null, [translation.Error!]);
                if (_foreign.ContainsKey(id) || _internal.Contains(id))
                    results[id] = results[id] with { Text = null };   // its own line is internal
                if (_generated.Contains(id) && results[id].Diagnostics.Any(d => d.Code == DiagnosticCode.Redefinition && !d.IsError))
                {
                    var kept = results[id].Diagnostics.Where(d => d.Code != DiagnosticCode.Redefinition || d.IsError).ToList();
                    results[id] = results[id] with { Diagnostics = kept, Line = results[id].Line is { } l ? l with { Diagnostics = kept } : null };
                }
                if (lines[i].Component is { } outcome)
                    results[id] = results[id] with { Component = outcome };
                else if (_missing.TryGetValue(id, out var missing))
                    results[id] = results[id] with { Component = missing, Diagnostics = missing.Diagnostics };
            }
            foreach (var (id, (sketch, diagnostics)) in _sketches)
                results[id] = new RegionResult(id, null, null, diagnostics) { Sketch = sketch?.ToResult(Preferences, _format) };
            foreach (var (id, (plot, diagnostics)) in _plots)
                results[id] = new RegionResult(id, null, null, diagnostics) { Plot = plot?.ToResult(Preferences) };
            foreach (var (id, (_, view)) in _excelViews)
                results[id] = new RegionResult(id, null, null, []) { Excel = view };
            return results;
        }
    }
}
