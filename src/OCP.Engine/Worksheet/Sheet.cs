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

/// <summary>
/// A worksheet of one statement per line, evaluated top to bottom: a name is visible only
/// on lines below its definition, a later definition replaces an earlier one from that
/// point on, and a definition that fails leaves its name undefined below it.
/// </summary>
/// <remarks>
/// <see cref="Update"/> re-evaluates only what an edit can affect. Walking down the
/// sheet, it keeps a set of "dirty" names whose meaning differs from the previous update.
/// A line is re-evaluated when its text changed or it refers to a dirty name; a line
/// that defines a name either marks it dirty (new value) or clean (same value as before,
/// so lines below see no difference). The result is always identical to evaluating the
/// whole sheet from scratch, which the tests check with random edits.
/// </remarks>
public sealed partial class Sheet(UnitPreferences? preferences = null, FunctionLibrary? library = null)
{
    /// <summary>
    /// Starts a line that is an equation solver rather than a statement; the settings follow
    /// as JSON. The control character cannot come from a formula, so no formula is read as one.
    /// </summary>
    public const string SolverPrefix = "\u0001solve ";

    /// <summary>
    /// Starts a line that defines a name with a value nobody knows, such as a read-only Mathcad
    /// program: below it the name is undefined, so an earlier value is not used by mistake.
    /// </summary>
    public const string UnknownPrefix = "\u0001unknown ";

    /// <summary>Starts a line that reads a name from a workbook; an <see cref="ExcelLine"/> follows as JSON.</summary>
    public const string ExcelPrefix = "\u0001excel ";

    /// <summary>Starts a line that is an input of an Excel component; its expression follows.</summary>
    public const string ExcelInputPrefix = "\u0001excelinput ";

    /// <summary>The name a component's formulas know their workbook by, as in Mathcad.</summary>
    public const string WorkbookName = "excel";

    /// <summary>Starts a line that calculates a plugin's component; a <see cref="ComponentLine"/> follows as JSON.</summary>
    public const string ComponentPrefix = "\u0001component ";

    /// <summary>Calculates component lines; null leaves every component uncalculated.</summary>
    public IComponentHost? ComponentHost { get; set; }

    /// <summary>
    /// Starts a line that defines a name with a value given from outside, from <see cref="Given"/>:
    /// a worksheet component's input. The name follows, then the value (so a new value is a new line).
    /// </summary>
    public const string GivenPrefix = "\u0001given ";

    /// <summary>The values of <see cref="GivenPrefix"/> lines, by name; null gives none.</summary>
    public IReadOnlyDictionary<string, Quantity>? Given { get; set; }

    /// <summary>The line that defines <paramref name="name"/> as given.</summary>
    public static string GivenLine(string name, Quantity value) =>
        $"{GivenPrefix}{name} {value.Magnitude.ToString("R", System.Globalization.CultureInfo.InvariantCulture)} {value.Dimension}";

    /// <summary>Starts a line that runs a Mathcad program; a <see cref="ProgramLine"/> follows as JSON.</summary>
    public const string ProgramPrefix = "\u0001program ";

    private readonly FunctionLibrary _library = library ?? FunctionLibrary.Empty;

    /// <summary>The workbooks of the worksheet's Excel components, by the name their lines use.</summary>
    internal Dictionary<string, ExcelWorkbook> Workbooks { get; } = new(StringComparer.Ordinal);

    // The last calculation of each workbook: the outputs of a component share one.
    private readonly Dictionary<string, (string Inputs, ExcelCalculation Calculation)> _calculations = new(StringComparer.Ordinal);

    /// <summary>The line for an equation solver: it defines the solver's result name for the lines below.</summary>
    public static string SolverLine(SolverData data) => SolverPrefix + JsonSerializer.Serialize(data);
    private List<LineState> _lines = [];
    private int _arrayOrigin;
    private IDataFiles? _dataFiles;
    private IScope _base = library ?? FunctionLibrary.Empty;

    /// <summary>
    /// Where READEXCEL, READPRN and READCSV read from; null reads nothing. Changing it
    /// re-evaluates every line on the next update, as does <see cref="Reread"/>.
    /// </summary>
    public IDataFiles? DataFiles
    {
        get => _dataFiles;
        set
        {
            if (ReferenceEquals(value, _dataFiles))
                return;
            _dataFiles = value;
            Rebase();
        }
    }

    /// <summary>Evaluates every line again on the next update: after a data file changed on disk.</summary>
    public void Reread() => _lines = [];

    /// <summary>Where include("file") lines find other worksheets; null includes nothing.</summary>
    public IWorksheetIncludes? Includes
    {
        get => _includes;
        set
        {
            if (ReferenceEquals(value, _includes))
                return;
            _includes = value;
            _lines = [];
        }
    }

    private IWorksheetIncludes? _includes;

    // include("beam.ocp"): a line of its own that defines every name the other worksheet does.
    [GeneratedRegex(@"^\s*include\s*\(\s*""(?<path>[^""]*)""\s*\)\s*$")]
    private static partial Regex IncludeLine();

    private LineState Include(string text, string path)
    {
        if (_includes is null)
            return Failure(text, "This worksheet cannot include others here.");
        try
        {
            var (names, errors) = _includes.Load(path);
            var definitions = names.OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => (n.Key, (Binding?)n.Value)).ToList();
            IReadOnlyList<Diagnostic> notes = errors == 0 ? [] :
                [new Diagnostic(DiagnosticCode.InvalidArgument, $"{Path.GetFileName(path)} has {errors} formula(s) with errors; what they define is missing here.", default, DiagnosticSeverity.Warning)];
            return new LineState(text, null, LineKind.Definition, null, null, null, notes, new HashSet<string>()) { Several = definitions };
        }
        catch (DataFileException e)
        {
            return Failure(text, e.Message);
        }

        static LineState Failure(string text, string message) =>
            new(text, null, LineKind.Definition, null, null, null, [new Diagnostic(DiagnosticCode.InvalidArgument, message, default)], new HashSet<string>()) { Several = [] };
    }

    private void Rebase()
    {
        var bindings = new Dictionary<string, Binding>(StringComparer.Ordinal);
        if (_arrayOrigin != 0)
            bindings[Evaluator.OriginName] = new VariableBinding(Quantity.Dimensionless(_arrayOrigin));
        if (_dataFiles is not null)
            bindings[DataFilesBinding.ScopeName] = new DataFilesBinding(_dataFiles);
        _base = bindings.Count == 0 ? _library : new LayeredScope(_library, bindings);
        _lines = [];
    }

    /// <summary>
    /// The index of the first element (Mathcad's ORIGIN): 0 or 1. Changing it re-evaluates
    /// every line on the next update. A worksheet can still define ORIGIN itself.
    /// </summary>
    public int ArrayOrigin
    {
        get => _arrayOrigin;
        set
        {
            if (value == _arrayOrigin)
                return;
            _arrayOrigin = value;
            Rebase();
        }
    }

    /// <summary>Default display units. Changing them re-formats results without re-evaluating.</summary>
    public UnitPreferences Preferences { get; set; } = preferences ?? UnitPreferences.Si;

    /// <summary>1-based numbers of the lines the last <see cref="Update"/> evaluated.</summary>
    public IReadOnlyList<int> LastEvaluatedLines { get; private set; } = [];

    public IReadOnlyList<LineResult> Results
    {
        get
        {
            if (_order is null)
                return _lines.Select((state, index) => state.ToResult(index + 1, Preferences)).ToList();
            // Evaluated globals first; given back in the worksheet's own order.
            var results = new LineResult[_lines.Count];
            for (var k = 0; k < _lines.Count; k++)
                results[_order[k]] = _lines[k].ToResult(_order[k] + 1, Preferences);
            return results;
        }
    }

    // The order the lines were evaluated in, as their positions in the worksheet: global
    // definitions (≡) first, then the others; null when there are no global definitions.
    private int[]? _order;

    // Which lines are global definitions, by their text (parsing only lines with a ≡).
    private readonly Dictionary<string, bool> _globals = new(StringComparer.Ordinal);

    private bool IsGlobal(string text)
    {
        if (!text.Contains('≡') || text.StartsWith('\u0001'))
            return false;
        if (!_globals.TryGetValue(text, out var global))
        {
            if (_globals.Count > 10_000)
                _globals.Clear();
            _globals[text] = global = Parser.ParseStatement(text).Node is { Global: true };
        }
        return global;
    }

    /// <summary>
    /// The names defined by the first <paramref name="lineCount"/> lines, as a formula placed
    /// after them sees them (with the library beneath), e.g. for a plot between two lines.
    /// </summary>
    public IScope ScopeAfter(int lineCount)
    {
        var environment = new Dictionary<string, Binding>(StringComparer.Ordinal);
        for (var k = 0; k < _lines.Count; k++)
        {
            // The globals hold everywhere; the other lines only above.
            if (_order is null ? k < lineCount : _order[k] < lineCount || IsGlobal(_lines[k].Text))
                Define(environment, _lines[k]);
        }
        return new LayeredScope(_base, environment);
    }

    /// <summary>Every name the worksheet defines, as a line after its last one sees it.</summary>
    public IReadOnlyDictionary<string, Binding> Defined()
    {
        var environment = new Dictionary<string, Binding>(StringComparer.Ordinal);
        foreach (var state in _lines)
            Define(environment, state);
        return environment;
    }

    public IReadOnlyList<LineResult> Update(IReadOnlyList<string> lines)
    {
        // Global definitions (≡) are evaluated first, in the worksheet's order, then the rest.
        var globals = Enumerable.Range(0, lines.Count).Where(i => IsGlobal(lines[i])).ToHashSet();
        _order = globals.Count == 0 ? null : [.. globals.Order(), .. Enumerable.Range(0, lines.Count).Where(i => !globals.Contains(i))];
        var ordered = _order is null ? lines : _order.Select(i => lines[i]).ToList();
        UpdateInOrder(ordered);
        if (_order is not null)
            LastEvaluatedLines = LastEvaluatedLines.Select(k => _order[k - 1] + 1).Order().ToList();
        return Results;
    }

    private void UpdateInOrder(IReadOnlyList<string> lines)
    {
        var previous = _lines;

        // Lines matching at the start and end are candidates for reuse; the middle changed.
        var prefix = 0;
        while (prefix < previous.Count && prefix < lines.Count && previous[prefix].Text == lines[prefix])
            prefix++;
        var suffix = 0;
        while (suffix < previous.Count - prefix && suffix < lines.Count - prefix
               && previous[^(suffix + 1)].Text == lines[^(suffix + 1)])
            suffix++;

        var changedOld = previous.Count - prefix - suffix;
        var changedNew = lines.Count - prefix - suffix;

        // When the edit replaced lines one for one (typing within lines), each changed line
        // is compared with the line it replaced, so "a := 1" → "a := 1.0" stops there.
        // Otherwise every name the removed lines defined is treated as changed.
        var pairChangedLines = changedOld == changedNew;
        var removedNames = pairChangedLines
            ? []
            : previous.Skip(prefix).Take(changedOld).SelectMany(state => state.Definitions.Select(d => d.Name)).ToList();

        var environment = new Dictionary<string, Binding>(StringComparer.Ordinal);
        var dirty = new HashSet<string>(StringComparer.Ordinal);
        var states = new List<LineState>(lines.Count);
        var evaluated = new List<int>();

        // Invariant: after each line, `dirty` holds every name whose meaning below that line
        // may differ from the previous update.
        for (var index = 0; index < lines.Count; index++)
        {
            if (index == prefix)
                dirty.UnionWith(removedNames);

            var inChangedRegion = index >= prefix && index < lines.Count - suffix;
            LineState? same = index < prefix ? previous[index]
                : !inChangedRegion ? previous[index - lines.Count + previous.Count]
                : null;
            var replaced = inChangedRegion && pairChangedLines ? previous[index] : null;

            LineState state;
            if (same is not null && !same.Watched.Overlaps(dirty))
            {
                state = same;
                foreach (var (name, _) in state.Definitions)
                    dirty.Remove(name);
            }
            else
            {
                state = Evaluate(lines[index], same, environment);
                evaluated.Add(index + 1);

                var before = (same ?? replaced)?.Definitions.ToDictionary(d => d.Name, d => d.Binding, StringComparer.Ordinal) ?? [];
                var now = state.Definitions.ToList();
                foreach (var oldName in before.Keys.Where(n => now.All(d => d.Name != n)))
                    dirty.Add(oldName);
                foreach (var (name, binding) in now)
                {
                    if (before.TryGetValue(name, out var old) && Equals(old, binding))
                        dirty.Remove(name);
                    else
                        dirty.Add(name);
                }
            }

            Define(environment, state);

            states.Add(state);
        }

        _lines = states;
        LastEvaluatedLines = evaluated;
    }

    // What a line defines, as the lines below it see it: a failed definition leaves its names undefined.
    private static void Define(Dictionary<string, Binding> environment, LineState state)
    {
        foreach (var (name, binding) in state.Definitions)
        {
            if (binding is not null)
                environment[name] = binding;
            else
                environment.Remove(name);
        }
    }

    private LineState Evaluate(string text, LineState? old, Dictionary<string, Binding> environment)
    {
        if (string.IsNullOrWhiteSpace(text))
            return LineState.Blank(text);
        if (text.StartsWith(SolverPrefix, StringComparison.Ordinal))
            return Solve(text, old, environment);
        if (text.StartsWith(UnknownPrefix, StringComparison.Ordinal))
            return new LineState(text, null, LineKind.Definition, text[UnknownPrefix.Length..], null, null, [], new HashSet<string>());
        if (text.StartsWith(GivenPrefix, StringComparison.Ordinal))
        {
            var name = text[GivenPrefix.Length..].Split(' ', 2)[0];
            var given = Given?.TryGetValue(name, out var value) == true ? new VariableBinding(new ScalarValue(value)) : null;
            return new LineState(text, null, LineKind.Definition, name, given, null, [], new HashSet<string>()) { ShowsValue = true };
        }
        if (text.StartsWith(ExcelPrefix, StringComparison.Ordinal))
            return Excel(text, environment);
        if (text.StartsWith(ExcelInputPrefix, StringComparison.Ordinal))
            return ExcelInputLine(text, environment);
        if (text.StartsWith(ProgramPrefix, StringComparison.Ordinal))
            return Program(text, environment);
        if (text.Contains("include", StringComparison.Ordinal) && IncludeLine().Match(text) is { Success: true } include)
            return Include(text, include.Groups["path"].Value);
        if (text.StartsWith(ComponentPrefix, StringComparison.Ordinal))
            return Component(text, environment);
        if (text.StartsWith(ScriptPrefix, StringComparison.Ordinal))
            return Script(text, environment);

        // Same text means same syntax tree; only the meaning of its names may differ.
        var parsed = old?.Statement is { } statement ? new ParseResult<Statement>(statement, null) : Parser.ParseStatement(text);
        if (!parsed.IsSuccess)
        {
            var kind = text.Contains(":=", StringComparison.Ordinal) ? LineKind.Definition : LineKind.Evaluation;
            return new LineState(text, null, kind, null, null, null, [parsed.Error!], new HashSet<string>());
        }

        var node = parsed.Node!;
        var watched = References.Of(node);
        // The worksheet's definitions first, then library functions beneath them.
        var scope = new LayeredScope(_base, environment);

        switch (node)
        {
            case Definition definition:
            {
                var result = EvaluateLine(definition.Expression, scope, text);
                var diagnostics = WithRedefinitionWarning(result.Diagnostics, definition.Name, definition.NameSpan, environment);
                var binding = result.Result is { } value ? new VariableBinding(value) : null;
                if (definition.Symbolic)
                {
                    // name := expression →: defined as usual; the expression shown simplified.
                    var (latex, problem) = SymbolicOf(() => Symbolic.SymbolicEngine.Evaluate(definition.Expression, scope), definition.Span);
                    return new LineState(text, node, LineKind.Definition, definition.Name, binding, null, problem is null ? diagnostics : [.. diagnostics, problem], watched) { SymbolicLatex = latex };
                }
                // "a := 12 mm*3 = kN": the name is defined either way; a unit that does not fit
                // is a warning about the display only, and the result shows in EngCal's unit.
                var (definitionUnit, ownProblem) = Resolve(definition.DisplayUnit, scope);
                if (ownProblem is not null)
                    diagnostics = [.. diagnostics, ownProblem];
                if (definitionUnit is { } shownIn && DisplayMismatch(binding, shownIn) is { } mismatch)
                    return new LineState(text, node, LineKind.Definition, definition.Name, binding, null, [.. diagnostics, mismatch], watched) { ShowsValue = true };
                return new LineState(text, node, LineKind.Definition, definition.Name, binding, definitionUnit?.Unit, diagnostics, watched)
                {
                    Inputs = definition.ShowsValue ? InputsOf(definition.Expression, scope) : null,
                    ShowsValue = definition.ShowsValue,
                    Check = definition.ShowsValue ? Checks.Of(definition.Expression, result.Result, scope) : null,
                };
            }

            case SeveralDefinition several:
                return DefineSeveral(text, several, scope, environment, watched);

            case FunctionDefinition function:
            {
                // The body is checked when called; here we only capture the scope it will see.
                var captured = new LayeredScope(_base, new Dictionary<string, Binding>(environment, StringComparer.Ordinal));
                var parameters = function.Parameters.Select(p => p.Name).ToList();
                var binding = new FunctionBinding(new UserFunction(function.Name, parameters, function.Body, captured));
                var diagnostics = WithRedefinitionWarning([], function.Name, function.NameSpan, environment);
                if (function.Symbolic)
                {
                    // f(x) := body →: the function as usual; its body shown simplified, in its parameters.
                    var (latex, problem) = SymbolicOf(() => Symbolic.SymbolicEngine.Evaluate(function.Body, scope, parameters), function.Span);
                    return new LineState(text, node, LineKind.FunctionDefinition, function.Name, binding, null, problem is null ? diagnostics : [.. diagnostics, problem], watched) { SymbolicLatex = latex };
                }
                return new LineState(text, node, LineKind.FunctionDefinition, function.Name, binding, null, diagnostics, watched);
            }

            case ElementDefinition element:
                return DefineElements(text, element, scope, environment, watched);

            case EvaluationStatement { Symbolic: true } symbolic:
            {
                try
                {
                    var latex = Symbolic.SymbolicEngine.Evaluate(symbolic.Expression, scope);
                    return new LineState(text, node, LineKind.Evaluation, null, null, null, [], watched) { SymbolicLatex = latex };
                }
                catch (Symbolic.SymbolicError e)
                {
                    return new LineState(text, node, LineKind.Evaluation, null, null, null, [new Diagnostic(DiagnosticCode.InvalidArgument, e.Message, symbolic.Span)], watched);
                }
            }

            case EvaluationStatement evaluation:
            {
                var result = EvaluateLine(evaluation.Expression, scope, text);
                var binding = result.Result is { } value ? new VariableBinding(value) : null;
                var (evaluationUnit, unitProblem) = Resolve(evaluation.DisplayUnit, scope);
                if (unitProblem is not null)
                    return new LineState(text, node, LineKind.Evaluation, null, binding, null, [.. result.Diagnostics, unitProblem], watched);
                if (evaluationUnit is { } displayUnit && DisplayMismatch(binding, displayUnit) is { } mismatch)
                    return new LineState(text, node, LineKind.Evaluation, null, binding, null, [.. result.Diagnostics, mismatch], watched);
                return new LineState(text, node, LineKind.Evaluation, null, binding, evaluationUnit?.Unit, result.Diagnostics, watched)
                {
                    Inputs = InputsOf(evaluation.Expression, scope),
                    Check = Checks.Of(evaluation.Expression, result.Result, scope),
                };
            }

            default:
                throw new InvalidOperationException($"Unhandled statement {node.GetType().Name}.");
        }
    }

    // The symbolic result of a definition's →, or why there is none (a warning: the name is
    // still defined).
    private static (string? Latex, Diagnostic? Problem) SymbolicOf(Func<string> evaluate, TextSpan span)
    {
        try
        {
            return (evaluate(), null);
        }
        catch (Symbolic.SymbolicError e)
        {
            return (null, new Diagnostic(DiagnosticCode.InvalidArgument, e.Message, span, DiagnosticSeverity.Warning));
        }
    }

    // A line's value: calculated once, or, when it uses a range variable (i := 0..10), once for
    // each of its values, giving a column of them, as Mathcad does.
    internal static EvaluationResult EvaluateLine(ExpressionNode expression, IScope scope, string? text = null)
    {
        if (expression is RangeLiteral)
            return Evaluator.Evaluate(expression, scope, text);
        var ranges = RangeNames(expression, scope);
        if (ranges.Count == 0)
            return Evaluator.Evaluate(expression, scope, text);
        if (ranges.Count > 1)
            return EvaluationResult.Failure(new Diagnostic(DiagnosticCode.InvalidArgument,
                $"This uses the range variables {string.Join(" and ", ranges)}; a formula goes through one. For a table of two, define its elements: M[{string.Join(", ", ranges)}] := …", expression.Span));
        var name = ranges[0];
        var values = RangeOf(scope, name)!;
        var cells = new List<Value>(values.Elements.Count);
        var at = 0;
        foreach (var value in values.Elements)
        {
            var result = Evaluator.Evaluate(expression, new LayeredScope(scope, new Dictionary<string, Binding>(StringComparer.Ordinal) { [name] = new VariableBinding(value) }),
                text is null ? null : $"{text}#{at++}");
            if (!result.IsSuccess)
                return result;
            if (result.Result is not (ScalarValue or TextValue or ComplexValue))
                return EvaluationResult.Failure(new Diagnostic(DiagnosticCode.InvalidArgument,
                    $"For each value of {name} this gives a matrix; a range makes a column of single values.", expression.Span));
            cells.Add(result.Result);
        }
        return EvaluationResult.Success(MatrixValue.FromCells(cells.Count, 1, cells));
    }

    private static MatrixValue? RangeOf(IScope scope, string name) =>
        scope.Lookup(name) is VariableBinding { Value: RangeValue range } ? range.Values : null;

    // The range variables an expression reads, in a stable order.
    private static List<string> RangeNames(ExpressionNode expression, IScope scope) =>
        References.In(expression).Where(n => RangeOf(scope, n) is not null).Order(StringComparer.Ordinal).ToList();

    // x[i] := expression, M[i, j] := …: the elements set (for each value of the range variables
    // in the indices), in the matrix as it was above, grown to fit with zeros.
    private LineState DefineElements(string text, ElementDefinition element, IScope scope, Dictionary<string, Binding> environment, IReadOnlySet<string> watched)
    {
        LineState Failure(string message, TextSpan span) =>
            new(text, element, LineKind.Definition, element.Name, null, null, [new Diagnostic(DiagnosticCode.InvalidArgument, message, span)], watched);

        var ranges = element.Indices.SelectMany(index => RangeNames(index, scope)).Distinct().ToList();
        if (ranges.Count > 2)
            return Failure($"The indices use {ranges.Count} range variables; an element takes at most two (M[i, j]).", element.Span);
        if (RangeNames(element.Expression, scope).FirstOrDefault(n => !ranges.Contains(n)) is { } loose)
            return Failure($"{loose} is a range variable, but not in the indices: put it there, e.g. {element.Name}[{loose}] := …", element.Expression.Span);

        var old = environment.GetValueOrDefault(element.Name) is VariableBinding { Value: MatrixValue matrix } ? matrix : null;
        var origin = Evaluator.Origin(scope);
        var set = new Dictionary<(int Row, int Column), Value>();
        // One index runs along a row vector, or down anything else.
        var alongRow = element.Indices.Count == 1 && old is { Rows: 1, Columns: > 1 };

        IEnumerable<Dictionary<string, Binding>> Combinations(int k)
        {
            if (k == ranges.Count)
            {
                yield return new Dictionary<string, Binding>(StringComparer.Ordinal);
                yield break;
            }
            foreach (var value in RangeOf(scope, ranges[k])!.Elements)
            {
                foreach (var rest in Combinations(k + 1))
                {
                    rest[ranges[k]] = new VariableBinding(value);
                    yield return rest;
                }
            }
        }

        foreach (var bindings in Combinations(0))
        {
            var at = new LayeredScope(scope, bindings);
            var positions = new int[element.Indices.Count];
            for (var k = 0; k < positions.Length; k++)
            {
                var index = Evaluator.Evaluate(element.Indices[k], at);
                if (!index.IsSuccess)
                    return new LineState(text, element, LineKind.Definition, element.Name, null, null, index.Diagnostics, watched);
                if (index.Value is not { Dimension.IsDimensionless: true } q || q.Magnitude != Math.Floor(q.Magnitude) || q.Magnitude < origin || q.Magnitude - origin >= MatrixValue.MaxElements)
                    return Failure($"An index of {element.Name} must be a whole number from {origin}.", element.Indices[k].Span);
                positions[k] = (int)q.Magnitude - origin;
            }
            var result = Evaluator.Evaluate(element.Expression, at);
            if (!result.IsSuccess)
                return new LineState(text, element, LineKind.Definition, element.Name, null, null, result.Diagnostics, watched);
            if (result.Result is not (ScalarValue or TextValue or ComplexValue))
                return Failure("An element takes a single value or a text.", element.Expression.Span);
            var (row, column) = positions.Length == 2 ? (positions[0], positions[1]) : alongRow ? (0, positions[0]) : (positions[0], 0);
            set[(row, column)] = result.Result;
        }

        var rows = Math.Max(old?.Rows ?? 0, set.Keys.Max(p => p.Row) + 1);
        var columns = Math.Max(old?.Columns ?? 0, set.Keys.Max(p => p.Column) + 1);
        if ((long)rows * columns > MatrixValue.MaxElements)
            return Failure($"{element.Name} would have more than {MatrixValue.MaxElements:N0} elements.", element.Span);
        // New elements are 0, in the unit of the first value set (as an empty slot reads in Mathcad).
        Value zero = set.Values.OfType<ScalarValue>().FirstOrDefault() is { Quantity: var unit } ? unit with { Magnitude = 0 } : Quantity.Dimensionless(0);
        var cells = new Value[rows * columns];
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < columns; c++)
                cells[r * columns + c] = set.TryGetValue((r, c), out var value) ? value : old is not null && r < old.Rows && c < old.Columns ? old.Cell(r, c) : zero;
        }
        return new LineState(text, element, LineKind.Definition, element.Name, new VariableBinding(MatrixValue.FromCells(rows, columns, cells)), null, [], watched);
    }

    // [a, b] := v: one name per element of v, which needs as many elements, laid out the same
    // way (a row or column of names takes any vector of that length). If v does not fit, no
    // name is defined.
    private LineState DefineSeveral(string text, SeveralDefinition several, IScope scope, Dictionary<string, Binding> environment, IReadOnlySet<string> watched)
    {
        var names = several.All.ToList();
        var result = Evaluator.Evaluate(several.Expression, scope);
        IReadOnlyList<Diagnostic> diagnostics = result.Diagnostics;
        foreach (var name in names)
            diagnostics = WithRedefinitionWarning(diagnostics, name.Name, name.Span, environment);
        var whole = result.Result is { } value ? new VariableBinding(value) : null;

        List<(string, Binding?)> definitions = names.Select(n => (n.Name, (Binding?)null)).ToList();
        if (result.Result is not null)
        {
            var rows = several.Names.Count;
            var columns = several.Names[0].Count;
            var fits = result.Result is MatrixValue m
                && (m.Rows == rows && m.Columns == columns || (rows == 1 || columns == 1) && m.IsVector && m.Elements.Count == names.Count);
            if (fits)
            {
                // Each name takes its element, a single value or a text.
                var matrix = (MatrixValue)result.Result;
                definitions = names.Select((n, i) => (n.Name, (Binding?)new VariableBinding(matrix.Cell(i)))).ToList();
            }
            else
            {
                var size = result.Result is MatrixValue other ? $"a {other.Rows} × {other.Columns} matrix" : "a single value";
                diagnostics = [.. diagnostics, new Diagnostic(DiagnosticCode.InvalidArgument,
                    $"{names.Count} names need a matrix of {(rows == 1 || columns == 1 ? $"{names.Count} elements" : $"{rows} × {columns}")}; the value is {size}.", several.Expression.Span)];
                whole = null;
            }
        }

        var shownIn = several.DisplayUnit;
        if (shownIn is not null && whole is not null && DisplayMismatch(whole, shownIn) is { } mismatch)
            return new LineState(text, several, LineKind.Definition, null, whole, null, [.. diagnostics, mismatch], watched) { Several = definitions, ShowsValue = several.ShowsValue };
        return new LineState(text, several, LineKind.Definition, null, whole, shownIn?.Unit, diagnostics, watched)
        {
            Several = definitions,
            ShowsValue = several.ShowsValue,
        };
    }

    // The values of the names a formula reads, when all are single quantities (a matrix, a text
    // or a range variable has no one value to show in it); null otherwise.
    private static IReadOnlyDictionary<string, Quantity>? InputsOf(ExpressionNode expression, IScope scope)
    {
        var inputs = new Dictionary<string, Quantity>(StringComparer.Ordinal);
        foreach (var name in References.In(expression))
        {
            switch (scope.Lookup(name))
            {
                case VariableBinding { Value: ScalarValue { Quantity: var q } }:
                    inputs[name] = q;
                    break;
                case VariableBinding:
                    return null;
            }
        }
        return inputs;
    }

    // A unit the worksheet defines (kip := 1000 lbf) after '=': its value above makes the unit.
    private static (UnitAnnotation? Unit, Diagnostic? Problem) Resolve(UnitAnnotation? shownIn, IScope scope)
    {
        if (shownIn is not { IsOwn: true })
            return (shownIn, null);
        var name = shownIn.Unit.Symbol;
        if (scope.Lookup(name) is VariableBinding { Value: ScalarValue { Quantity: var q } } && q.Magnitude > 0 && double.IsFinite(q.Magnitude))
            return (new UnitAnnotation(new Unit(name, q.Magnitude, q.Dimension), shownIn.Span), null);
        return (null, new Diagnostic(DiagnosticCode.UnknownUnit,
            $"'{name}' is not a unit, nor a positive quantity defined above (such as {name} := 1000 lbf); the result shows in the worksheet's unit.",
            shownIn.Span, DiagnosticSeverity.Warning));
    }

    // A display unit after '=' applies to the result, or to every element of a matrix. One that
    // does not fit is a warning: the result shows in EngCal's own unit, as Mathcad still shows one.
    private static Diagnostic? DisplayMismatch(VariableBinding? binding, UnitAnnotation displayUnit)
    {
        if (binding?.Value is TextValue)
            return new Diagnostic(DiagnosticCode.DisplayUnitMismatch, $"The result is a text and cannot be shown in {displayUnit.Unit.Symbol}.", displayUnit.Span, DiagnosticSeverity.Warning);
        var dimensions = binding?.Value switch
        {
            ScalarValue scalar => [scalar.Quantity.Dimension],
            MatrixValue matrix => matrix.Elements.Select(e => e.Dimension).ToList(),
            _ => new List<Dimension>(),
        };
        return dimensions.Where(d => d != displayUnit.Unit.Dimension).Take(1).ToList() is [var other]
            ? new Diagnostic(DiagnosticCode.DisplayUnitMismatch,
                $"{displayUnit.Unit.Symbol} does not fit this result (it is in {UnitFormatter.PreferredUnit(other).Symbol}), so it shows in the worksheet's unit.",
                displayUnit.Span, DiagnosticSeverity.Warning)
            : null;
    }

    private LineState Program(string text, Dictionary<string, Binding> environment)
    {
        if (JsonSerializer.Deserialize<ProgramLine>(text[ProgramPrefix.Length..]) is not { } program)
            return LineState.Blank(text);
        var watched = ProgramRunner.Referenced(program);
        var unit = program.Unit is { Length: > 0 } shown ? ExpressionEngine.ParseUnit(shown) : null;
        try
        {
            var value = new ProgramRunner(new LayeredScope(_base, environment)).Run(program);
            var binding = value is null ? null : new VariableBinding(value);
            if (unit is not null && binding is not null && DisplayMismatch(binding, new UnitAnnotation(unit, default)) is not null)
                unit = null;
            return new LineState(text, null, LineKind.Definition, program.Name, binding, unit, [], watched) { ShowsValue = program.Shows };
        }
        catch (ProgramFailure failure)
        {
            return new LineState(text, null, LineKind.Definition, program.Name, null, null, [failure.Diagnostic], watched);
        }
    }

    // A plugin's component: its expressions evaluated here, then calculated by the host.
    private LineState Component(string text, Dictionary<string, Binding> environment)
    {
        if (JsonSerializer.Deserialize<ComponentLine>(text[ComponentPrefix.Length..]) is not { } line)
            return LineState.Blank(text);
        var kind = line.Name is null ? LineKind.Evaluation : LineKind.Definition;
        var scope = new LayeredScope(_base, environment);
        var watched = new HashSet<string>(StringComparer.Ordinal);
        var values = new Dictionary<string, Quantity>(StringComparer.Ordinal);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var input in line.Inputs)
        {
            var parsed = Parser.ParseExpression(input.Expression);
            if (parsed.Node is not { } node)
            {
                errors[input.Key] = input.Expression.Trim().Length == 0 ? "is empty" : $"\"{input.Expression}\" cannot be read: {parsed.Error!.Message}";
                continue;
            }
            watched.UnionWith(References.Of(new EvaluationStatement(node, null, default)));
            var result = Evaluator.Evaluate(node, scope);
            if (result.Result is ScalarValue scalar)
                values[input.Key] = scalar.Quantity;
            else
                errors[input.Key] = result.Diagnostics.FirstOrDefault(d => d.IsError)?.Message ?? "is not a number or a quantity";
        }

        ComponentOutcome outcome;
        if (ComponentHost is not { } host)
        {
            outcome = new ComponentOutcome(null, [new Diagnostic(DiagnosticCode.InvalidArgument, "Components cannot be calculated here.", default)]);
        }
        else
        {
            try
            {
                outcome = host.Calculate(new ComponentRequest(line.Region, line.Plugin, line.Type, line.TypeVersion, values, line.Choices, errors)
                {
                    Expressions = line.Inputs.GroupBy(i => i.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Expression, StringComparer.Ordinal),
                });
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A host must not throw; if it does, the worksheet still calculates.
                outcome = new ComponentOutcome(null, [new Diagnostic(DiagnosticCode.InvalidArgument, $"The component failed: {e.Message}", default)]);
            }
        }

        var binding = line.Name is null ? null : outcome.Value is { } value ? new VariableBinding(new ScalarValue(value)) : null;
        return new LineState(text, null, kind, line.Name, binding, null, outcome.Diagnostics, watched) { Component = outcome };
    }

    // An input of an Excel component: evaluated for its errors, and read by the outputs' lines.
    private LineState ExcelInputLine(string text, Dictionary<string, Binding> environment)
    {
        var expression = text[ExcelInputPrefix.Length..];
        var parsed = Parser.ParseExpression(expression);
        if (parsed.Node is not { } node)
            return new LineState(text, null, LineKind.Evaluation, null, null, null, [parsed.Error!], new HashSet<string>());
        var result = Evaluator.Evaluate(node, new LayeredScope(_base, environment));
        return new LineState(text, null, LineKind.Evaluation, null, null, null, result.Diagnostics, References.Of(new EvaluationStatement(node, null, default)));
    }

    private LineState Excel(string text, Dictionary<string, Binding> environment)
    {
        if (JsonSerializer.Deserialize<ExcelLine>(text[ExcelPrefix.Length..]) is not { } line)
            return LineState.Blank(text);
        var parsed = Parser.ParseStatement(line.Statement);
        if (parsed.Node is not Definition definition)
        {
            var error = parsed.Error ?? new Diagnostic(DiagnosticCode.InvalidArgument, "An output of an Excel component defines a name: Width := excel[\"B9\"].", default);
            return new LineState(text, null, LineKind.Evaluation, null, null, null, [error], new HashSet<string>());
        }

        var scope = new LayeredScope(_base, environment);
        var watched = new HashSet<string>(References.Of(definition), StringComparer.Ordinal);
        watched.Remove(WorkbookName);

        // Every input is looked at, so the line is evaluated again when any of them changes.
        string? why = null;
        var inputs = new List<ExcelInput>();
        foreach (var input in line.Inputs)
        {
            var node = Parser.ParseExpression(input.Expression).Node;
            if (node is null)
            {
                why ??= $"\"{input.Expression}\" cannot be read";
                continue;
            }
            watched.UnionWith(References.Of(new EvaluationStatement(node, null, default)));
            var result = Evaluator.Evaluate(node, scope);
            why ??= result.Diagnostics.FirstOrDefault(d => d.IsError)?.Message;
            if (result.Result is { } value && Cells(value) is { } cells)
                inputs.Add(new ExcelInput(input.Address, cells));
        }

        if (!Workbooks.TryGetValue(line.Book, out var book))
            why ??= "the workbook is not available";
        if (why is null)
        {
            var workbook = new VariableBinding(new WorkbookValue(address => Read(book!, $"{line.Book}#{book!.Stamp}", address, inputs)));
            var result = Evaluator.Evaluate(definition.Expression, new LayeredScope(scope, new Dictionary<string, Binding> { [WorkbookName] = workbook }));
            if (result.Result is { } value and not WorkbookValue)
            {
                var binding = new VariableBinding(value);
                if (definition.DisplayUnit is { } shownIn && DisplayMismatch(binding, shownIn) is { } mismatch)
                    return new LineState(text, null, LineKind.Definition, definition.Name, binding, null, [mismatch], watched) { ShowsValue = true };
                return new LineState(text, null, LineKind.Definition, definition.Name, binding, definition.DisplayUnit?.Unit, result.Diagnostics, watched) { ShowsValue = true };
            }
            why = result.Diagnostics.FirstOrDefault(d => d.IsError)?.Message ?? "the workbook itself is no value";
        }

        // Not calculated: as read from the file, Excel's saved value, said to be one.
        var saved = line.Saved is { } savedText && Parser.ParseExpression(savedText).Node is { } savedNode ? Evaluator.Evaluate(savedNode, _base).Result : null;
        if (saved is null)
            return new LineState(text, null, LineKind.Definition, definition.Name, null, null, [new Diagnostic(DiagnosticCode.InvalidArgument, why, default)], watched);
        var warning = new Diagnostic(DiagnosticCode.Redefinition, $"{definition.Name} keeps the value Excel saved, not recalculated: {why}.", default, DiagnosticSeverity.Warning);
        return new LineState(text, null, LineKind.Definition, definition.Name, new VariableBinding(saved), null, [warning], watched) { ShowsValue = true };
    }

    // What goes into cells: a number in SI units as Mathcad sends it, a text, or a vector downwards.
    internal static object?[,]? Cells(Value value)
    {
        switch (value)
        {
            case ScalarValue scalar:
                return new object?[,] { { scalar.Quantity.Magnitude } };
            case TextValue text:
                return new object?[,] { { text.Text } };
            case MatrixValue matrix:
            {
                var cells = new object?[matrix.Rows, matrix.Columns];
                for (var row = 0; row < matrix.Rows; row++)
                {
                    for (var column = 0; column < matrix.Columns; column++)
                        cells[row, column] = matrix[row, column].Magnitude;
                }
                return cells;
            }
            default:
                return null;
        }
    }

    private Value Read(ExcelWorkbook book, string name, string address, List<ExcelInput> inputs)
    {
        try
        {
            if (book.Problem is { } problem)
                throw new WorkbookReadException(problem);
            var signature = JsonSerializer.Serialize(inputs.Select(i => new { i.Address, Values = i.Values.Cast<object?>().ToList() }));
            if (!_calculations.TryGetValue(name, out var last) || last.Inputs != signature)
                _calculations[name] = last = (signature, book.Calculate(inputs));

            var range = book.Range(address) ?? throw new WorkbookReadException($"\"{address}\" is not a cell of the workbook");
            object? Cell(int row, int column)
            {
                var value = last.Calculation.Value(range.Sheet, range.FirstColumn + column, range.FirstRow + row);
                return value is ExcelError error ? throw new WorkbookReadException($"{address} holds the Excel error {error.Code}") : value;
            }

            if (range is { Rows: 1, Columns: 1 })
            {
                return Cell(0, 0) switch
                {
                    double number => new ScalarValue(Quantity.Dimensionless(number)),
                    string text => new TextValue(text),
                    null => new ScalarValue(Quantity.Dimensionless(0)),
                    _ => throw new WorkbookReadException($"{address} holds neither a number nor a text"),
                };
            }
            var elements = new List<Quantity>();
            for (var row = 0; row < range.Rows; row++)
            {
                for (var column = 0; column < range.Columns; column++)
                    elements.Add(Cell(row, column) is double number ? Quantity.Dimensionless(number) : throw new WorkbookReadException($"{address} does not hold numbers only"));
            }
            return new MatrixValue(range.Rows, range.Columns, elements);
        }
        catch (ExcelUnsupportedException e)
        {
            throw new WorkbookReadException(e.Message);
        }
    }

    private LineState Solve(string text, LineState? old, Dictionary<string, Binding> environment)
    {
        var data = old?.SolverData ?? JsonSerializer.Deserialize<SolverData>(text[SolverPrefix.Length..])
            ?? throw new InvalidOperationException("A solver line without settings.");
        var scope = new LayeredScope(_base, environment);
        var report = EquationSolver.Solve(data, scope);
        var valid = data.Validate() is null;
        var name = valid && !data.IsMultiple ? data.StoredName : null;
        IReadOnlyList<Diagnostic> diagnostics = report.Solved ? [] : [new Diagnostic(report.Code, report.Message, default)];
        if (valid && report.Solved)
        {
            foreach (var stored in data.StoredNames)
                diagnostics = WithRedefinitionWarning(diagnostics, stored, default, environment);
        }
        var binding = report.Binding is { } value ? new VariableBinding(value) : null;
        return new LineState(text, null, LineKind.Definition, name, binding, null, diagnostics, EquationSolver.References(data))
        {
            SolverData = data,
            Solver = report,
            // A system, an optimization or a fit defines each unknown (and an optimization its objective, when named);
            // if it failed, each is undefined below it.
            Several = valid && data.IsMultiple
                ? [.. data.Unknowns.Select((n, i) => (n, report.Solved ? new VariableBinding(report.Roots[i]) : (Binding?)null)),
                    .. data.Mode == SolverMode.Optimize && data.ResultName is { } objective
                        ? [(objective, report.Solved && report.Objective is { } o ? new VariableBinding(new ScalarValue(o)) : (Binding?)null)]
                        : Array.Empty<(string, Binding?)>()]
                : null,
        };
    }

    private IReadOnlyList<Diagnostic> WithRedefinitionWarning(
        IReadOnlyList<Diagnostic> diagnostics, string name, TextSpan nameSpan, Dictionary<string, Binding> environment)
    {
        Diagnostic? warning = null;
        if (environment.ContainsKey(name))
        {
            warning = new Diagnostic(DiagnosticCode.Redefinition,
                $"'{name}' is already defined above; this definition replaces it from here on.",
                nameSpan, DiagnosticSeverity.Warning);
        }
        else if (BuiltIns.IsBuiltIn(name) || _library.Contains(name))
        {
            warning = new Diagnostic(DiagnosticCode.HidesBuiltIn,
                $"'{name}' hides the built-in '{name}' from here on.",
                nameSpan, DiagnosticSeverity.Warning);
        }
        return warning is null ? diagnostics : [warning, .. diagnostics];
    }

    /// <param name="Statement">The parsed line, or null when blank or unparsable.</param>
    /// <param name="Binding">What the line defines or computes; null when it has errors.</param>
    /// <param name="Watched">Names whose meaning above this line affects its result.</param>
    private sealed record LineState(
        string Text,
        Statement? Statement,
        LineKind Kind,
        string? DefinedName,
        Binding? Binding,
        Unit? ExplicitDisplayUnit,
        IReadOnlyList<Diagnostic> Diagnostics,
        IReadOnlySet<string> Watched)
    {
        /// <summary>The settings of a solver line, parsed once per text.</summary>
        public SolverData? SolverData { get; init; }

        public SolverReport? Solver { get; init; }

        /// <summary>What a component line calculated; null for other lines.</summary>
        public ComponentOutcome? Component { get; init; }

        /// <summary>A definition that ends in '=': its value is shown.</summary>
        public bool ShowsValue { get; init; }

        /// <summary>
        /// The names a several-name definition defines, each with its element, or null for
        /// it when the line failed. <see cref="Binding"/> then holds the whole value, to show.
        /// </summary>
        public IReadOnlyList<(string Name, Binding? Binding)>? Several { get; init; }

        /// <summary>A symbolic evaluation's result, as LaTeX.</summary>
        public string? SymbolicLatex { get; init; }

        /// <summary>A script line's outputs, in order, with the units they are shown in; null for other lines.</summary>
        public IReadOnlyList<ScriptName>? ScriptOutputs { get; init; }

        /// <summary>The values of the names the line's formula read, for showing them in it.</summary>
        public IReadOnlyDictionary<string, Quantity>? Inputs { get; init; }

        /// <summary>A check's outcome (σ ≤ f_y =); null for other lines.</summary>
        public CheckResult? Check { get; init; }

        /// <summary>Every name the line defines, with what it is bound to below the line (null: undefined).</summary>
        public IEnumerable<(string Name, Binding? Binding)> Definitions =>
            Several ?? (DefinedName is { } name ? [(name, Binding)] : []);

        // The formula with each name's value in the worksheet's unit; null when there is none to show.
        private ExpressionNode? Substitution(UnitPreferences preferences)
        {
            var expression = Statement switch
            {
                Definition { ShowsValue: true, Symbolic: false } d => d.Expression,
                EvaluationStatement { Symbolic: false } e => e.Expression,
                _ => null,
            };
            if (expression is null or VariableReference || Inputs is not { Count: > 0 } inputs)
                return null;
            return Put(expression);

            ExpressionNode Put(ExpressionNode node) => node switch
            {
                VariableReference v when inputs.TryGetValue(v.Name, out var q) => q.Dimension.IsDimensionless
                    ? new NumberLiteral(q.Magnitude, v.Span)
                    : new QuantityLiteral(q.In(preferences.PreferredUnit(q.Dimension)), preferences.PreferredUnit(q.Dimension), v.Span),
                UnaryExpression u => u with { Operand = Put(u.Operand) },
                BinaryExpression b => b with { Left = Put(b.Left), Right = Put(b.Right) },
                FunctionCall c => c with { Arguments = c.Arguments.Select(Put).ToList() },
                _ => node,
            };
        }

        public static LineState Blank(string text) =>
            new(text, null, LineKind.Blank, null, null, null, [], new HashSet<string>());

        public LineResult ToResult(int lineNumber, UnitPreferences preferences)
        {
            var bound = (Binding as VariableBinding)?.Value;
            var value = (bound as ScalarValue)?.Quantity;
            var matrix = bound as MatrixValue ?? (bound as RangeValue)?.Values;   // a range shows its values
            var complex = bound as ComplexValue;
            var displayUnit = value is { } quantity ? ExplicitDisplayUnit ?? preferences.PreferredUnit(quantity.Dimension)
                : complex is not null ? (ExplicitDisplayUnit is { } shown && shown.Dimension == complex.Dimension ? shown : preferences.PreferredUnit(complex.Dimension))
                : null;
            var matrixUnits = matrix?.Elements.Select(e => ExplicitDisplayUnit ?? preferences.PreferredUnit(e.Dimension)).ToList();
            var parameters = (Binding as FunctionBinding)?.Function.Parameters
                ?? (Statement as FunctionDefinition)?.Parameters.Select(p => p.Name).ToList();
            return new LineResult(lineNumber, Kind, DefinedName, value, displayUnit, Diagnostics, parameters)
            {
                Matrix = matrix,
                MatrixUnits = matrixUnits,
                Text = (bound as TextValue)?.Text,
                Complex = complex,
                SymbolicLatex = SymbolicLatex,
                Substituted = Substitution(preferences),
                ScriptValues = ScriptOutputs is { } outputs && Several is { } several
                    ? outputs.Zip(several, (o, d) => (o.Name, Value: (d.Binding as VariableBinding)?.Value,
                        Unit: ScriptInterface.UnitOf(o) ?? ((d.Binding as VariableBinding)?.Value is ScalarValue { Quantity: var q } ? preferences.PreferredUnit(q.Dimension) : null))).ToList()
                    : null,
                Names = Several?.Select(d => d.Name).ToList(),
                Solver = Solver,
                Component = Component,
                ShowsValue = ShowsValue,
                Check = Check,
            };
        }
    }
}
