using OCP.Core.Diagnostics;
using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Reports;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>
/// Worksheets made into components (<see cref="ComponentPackage"/>), calculated as a plugin's
/// components are: each is its worksheet, calculated on its own with the values of its form
/// given to its inputs (<see cref="DocumentCalculator.Given"/>); its first result is the
/// component's value, and its formulas, with their values, are its report.
/// </summary>
public sealed class WorksheetComponents(IEnumerable<WorksheetComponent> components, UnitPreferences? preferences = null, FunctionLibrary? library = null) : IComponentHost
{
    /// <summary>The plugin id worksheet components are saved under in worksheets that use them.</summary>
    public const string PluginId = "ocp.worksheet";

    private readonly Dictionary<string, WorksheetComponent> _byId = components
        .GroupBy(c => c.Spec.Id, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
    private readonly string _stamp = Guid.NewGuid().ToString("N");

    /// <summary>How deep components may sit inside components.</summary>
    public const int MaxDepth = 8;

    // The components being calculated, outermost first: one inside itself is refused. Calculating
    // runs on one thread at a time, inside the outer worksheet's calculation.
    [ThreadStatic]
    private static List<string>? s_within;

    /// <summary>Plugins' components, for a component's worksheet that uses them; null for none.</summary>
    public IComponentHost? Others { get; set; }

    /// <summary>No worksheet components.</summary>
    public static WorksheetComponents None { get; } = new([]);

    /// <summary>The components, by category then title.</summary>
    public IReadOnlyList<WorksheetComponent> All => _byId.Values
        .OrderBy(c => c.Spec.Category, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(c => c.Spec.Title, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    public WorksheetComponent? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>
    /// The value an input has in the component's own worksheet, as written after ":=" (e.g. <c>2 m</c>),
    /// which a new component region starts with; empty when the worksheet does not define it.
    /// </summary>
    public static string DefaultOf(WorksheetDocument worksheet, string name)
    {
        foreach (var region in worksheet.InEvaluationOrder())
        {
            if (region.Kind != RegionKind.Math || region.Format.EvaluationOff)
                continue;
            var text = LatexTranslator.Translate(region.Content).Text;
            if (DocumentCalculator.DefinedName(text) == name)
                return Spaced(text![(text!.IndexOf(":=", StringComparison.Ordinal) + 2)..].Trim());
        }
        return string.Empty;
    }

    /// <summary>
    /// The names a worksheet defines with ":=", in reading order, each once, with whether it looks
    /// like an input (a plain value such as <c>2 m</c>) rather than a calculation.
    /// </summary>
    public static IReadOnlyList<(string Name, bool PlainValue)> DefinedNames(WorksheetDocument worksheet)
    {
        var names = new List<(string, bool)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var region in worksheet.InEvaluationOrder())
        {
            if (region.Format.EvaluationOff)
                continue;
            // A component inside the worksheet defines its name with its result.
            if (region.Kind == RegionKind.Component)
            {
                if (region.Component?.Name is { } named && seen.Add(named))
                    names.Add((named, false));
                continue;
            }
            if (region.Kind != RegionKind.Math)
                continue;
            var text = LatexTranslator.Translate(region.Content).Text;
            if (DocumentCalculator.DefinedName(text) is not { } name || !seen.Add(name))
                continue;
            var expression = text![(text.IndexOf(":=", StringComparison.Ordinal) + 2)..];
            var node = Parser.ParseExpression(expression).Node;
            var literal = node is UnaryExpression { Operator: UnaryOperator.Negate, Operand: var operand } ? operand : node;
            names.Add((name, literal is NumberLiteral or QuantityLiteral));
        }
        return names;
    }

    public ComponentShape? Shape(string plugin, string type)
    {
        if (plugin != PluginId || Find(type) is not { } component)
            return null;
        var keys = component.Spec.Inputs.Select((_, i) => WorksheetComponentSpec.InputKey(i)).ToList();
        var defaults = component.Spec.Inputs.Select((input, i) => (Key: keys[i], Value: DefaultOf(component.Worksheet, input.Name)))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        return new ComponentShape(keys, [], defaults);
    }

    public string Stamp(string plugin) => _stamp;

    public ComponentOutcome Calculate(ComponentRequest request)
    {
        if (Find(request.Type) is not { } component)
            return new ComponentOutcome(null, [Warning($"The component \"{request.Type}\" is not among your components; it is kept unchanged.")]) { Missing = true };
        return Run(component, request, out _);
    }

    // Calculates a component, its results' values given back too; one inside itself is refused.
    private ComponentOutcome Run(WorksheetComponent component, ComponentRequest request, out IReadOnlyDictionary<string, Binding>? defined)
    {
        defined = null;
        var within = s_within ??= [];
        if (within.Contains(component.Spec.Id))
            return Failed(component.Spec, [$"“{component.Spec.Title}” contains itself, through {string.Join(" → ", within.Append(component.Spec.Id).Select(id => Find(id)?.Spec.Title ?? id))}."]);
        if (within.Count >= MaxDepth)
            return Failed(component.Spec, [$"Components sit more than {MaxDepth} deep inside each other."]);
        within.Add(component.Spec.Id);
        try
        {
            return CalculateWith(component, request, out defined);
        }
        finally
        {
            within.RemoveAt(within.Count - 1);
        }
    }

    private ComponentOutcome CalculateWith(WorksheetComponent component, ComponentRequest request, out IReadOnlyDictionary<string, Binding>? definedNames)
    {
        definedNames = null;
        var spec = component.Spec;
        var format = NumberFormat.Of(component.Worksheet.Settings);
        var units = preferences ?? UnitPreferences.Si;

        var given = new Dictionary<string, Quantity>(StringComparer.Ordinal);
        var problems = new List<string>();
        var inputLines = new List<ComponentReportLine>();
        for (var i = 0; i < spec.Inputs.Count; i++)
        {
            var input = spec.Inputs[i];
            var key = WorksheetComponentSpec.InputKey(i);
            if (request.Values.TryGetValue(key, out var value))
            {
                given[input.Name] = value;
                // As typed: 3 m stays 3 m; a name (W) is shown, its value in the unit the component's worksheet uses.
                var typed = request.Expressions?.GetValueOrDefault(key)?.Trim();
                var unit = TypedUnit(typed, value) ?? TypedUnit(DefaultOf(component.Worksheet, input.Name), value);
                var shown = unit is null ? SketchEvaluator.Write(value, units, format) : SketchEvaluator.Write(value, unit, format);
                var expression = typed is { Length: > 0 } && TypedUnit(typed, value) is null && !IsPlainNumber(typed) ? Pretty(typed) : string.Empty;
                inputLines.Add(new ComponentReportLine("value", input.Label?.Trim() ?? string.Empty, input.Name, expression, shown, null));
            }
            else
            {
                problems.Add($"{Label(input.Label, input.Name)} {request.InputErrors.GetValueOrDefault(key) ?? "has no value"}.");
            }
        }
        if (problems.Count > 0)
            return Failed(spec, problems);

        var calculator = new DocumentCalculator(units, library, new CombinedComponentHost(Others, this)) { Given = given };
        IReadOnlyDictionary<RegionId, RegionResult> results;
        try
        {
            results = calculator.Update(component.Worksheet);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Failed(spec, [$"The component's worksheet could not be calculated: {e.Message}"]);
        }

        // Its formulas, as worked out: each calculated definition with its value.
        var inputs = spec.Inputs.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var steps = new List<ComponentReportLine>();
        var shownIn = new Dictionary<string, Unit>(StringComparer.Ordinal);   // as the formula says: ΔU := … = V
        foreach (var region in component.Worksheet.InEvaluationOrder())
        {
            if (!results.TryGetValue(region.Id, out var result))
                continue;
            if (result.HasErrors)
            {
                problems.Add($"{result.Text ?? "A formula"}: {result.Diagnostics.First(d => d.IsError).Message}");
                continue;
            }
            // A component inside it: its result, under its title.
            if (region.Component is { Name: { } innerName } && result.Component?.Value is { } inner)
            {
                steps.Add(new ComponentReportLine("step", string.Empty, innerName, region.Content, SketchEvaluator.Write(inner, units, format), null));
                continue;
            }
            if (DocumentCalculator.DefinedName(result.Text) is not { } name || inputs.Contains(name) || ResultFormatting.ToText(result.Line, format) is not { } shown)
                continue;
            if (result.Line?.DisplayUnit is { } named)
                shownIn[name] = named;
            var formula = result.Text![(result.Text.IndexOf(":=", StringComparison.Ordinal) + 2)..].Trim();
            steps.Add(new ComponentReportLine("step", string.Empty, name, Pretty(formula), shown, null) { Latex = RightSide(region.Content) });
        }
        if (problems.Count > 0)
            return Failed(spec, problems);

        var defined = calculator.Defined();
        definedNames = defined;
        var resultLines = new List<ComponentReportLine>();
        Quantity? value0 = null;
        foreach (var result in spec.Results)
        {
            if (defined.GetValueOrDefault(result.Name) is VariableBinding { Value: ScalarValue scalar })
            {
                value0 ??= scalar.Quantity;
                resultLines.Add(new ComponentReportLine("value", result.Label?.Trim() ?? string.Empty, result.Name, string.Empty,
                    shownIn.TryGetValue(result.Name, out var unit) && unit.Dimension == scalar.Quantity.Dimension && !unit.Dimension.IsDimensionless
                        ? SketchEvaluator.Write(scalar.Quantity, unit, format)
                        : SketchEvaluator.Write(scalar.Quantity, units, format), null));
            }
            else
            {
                problems.Add($"{Label(result.Label, result.Name)} ({result.Name}) is not defined as a number by the component's worksheet.");
            }
        }
        if (problems.Count > 0)
            return Failed(spec, problems);

        var first = resultLines[0];
        var report = new ComponentReport(spec.Title, "calculated", $"{(first.Label.Length > 0 ? first.Label + " " : string.Empty)}{first.Symbol} = {first.Value}",
            [new ComponentReportSection("Inputs", inputLines), new ComponentReportSection("Calculation", steps), new ComponentReportSection("Results", resultLines)]);
        return new ComponentOutcome(value0, []) { Report = report };
    }

    /// <summary>How a worked example came out: whether each result is as expected, and if not, what it is.</summary>
    public sealed record ExampleCheck(string Example, bool Passed, string Message);

    /// <summary>
    /// Calculates the component's worked examples, as the component is saved (its worksheet may
    /// have changed) or added (someone else's): each passes when every result is as expected.
    /// </summary>
    public IReadOnlyList<ExampleCheck> Check(WorksheetComponent component)
    {
        var checks = new List<ExampleCheck>();
        foreach (var example in component.Spec.Examples)
        {
            var (values, problem) = InputsOf(component.Spec, example.Inputs);
            if (problem is not null)
            {
                checks.Add(new ExampleCheck(example.Name, false, problem));
                continue;
            }
            var outcome = Run(component, Request(component.Spec, values, example.Inputs), out var defined);
            if (defined is null || outcome.Diagnostics.Any(d => d.IsError))
            {
                checks.Add(new ExampleCheck(example.Name, false, outcome.Report?.Errors.FirstOrDefault() ?? outcome.Diagnostics.FirstOrDefault()?.Message ?? "It could not be calculated."));
                continue;
            }
            var wrong = new List<string>();
            foreach (var (name, written) in example.Expected)
            {
                var expected = ExpressionEngine.Evaluate(written).Result as ScalarValue;
                var actual = (defined.GetValueOrDefault(name) as VariableBinding)?.Value as ScalarValue;
                if (expected is null)
                    wrong.Add($"{name}: \"{written}\" is not a value");
                else if (actual is null)
                    wrong.Add($"{name} is not calculated");
                else if (!Close(actual.Quantity, expected.Quantity, example.Tolerance))
                    wrong.Add($"{name} = {SketchEvaluator.Write(actual.Quantity, preferences ?? UnitPreferences.Si, NumberFormat.Default)}, not {written}");
            }
            checks.Add(wrong.Count == 0
                ? new ExampleCheck(example.Name, true, "As expected.")
                : new ExampleCheck(example.Name, false, string.Join("; ", wrong) + "."));
        }
        return checks;
    }

    /// <summary>
    /// A worked example from the component's worksheet as it stands: its own input values, and the
    /// results they give now (full precision, in the worksheet's units). Null when it does not calculate.
    /// </summary>
    public WorksheetComponentExample? ExampleOf(WorksheetComponent component, string name)
    {
        var inputs = component.Spec.Inputs.ToDictionary(i => i.Name, i => DefaultOf(component.Worksheet, i.Name), StringComparer.Ordinal);
        var (values, problem) = InputsOf(component.Spec, inputs);
        if (problem is not null)
            return null;
        var outcome = Run(component, Request(component.Spec, values, inputs), out var defined);
        if (defined is null || outcome.Diagnostics.Any(d => d.IsError))
            return null;
        var units = preferences ?? UnitPreferences.Si;
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var result in component.Spec.Results)
        {
            if ((defined.GetValueOrDefault(result.Name) as VariableBinding)?.Value is not ScalarValue { Quantity: var value })
                return null;
            var unit = units.PreferredUnit(value.Dimension);
            expected[result.Name] = value.Dimension.IsDimensionless
                ? value.Magnitude.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                : $"{value.In(unit).ToString("R", System.Globalization.CultureInfo.InvariantCulture)} {unit.Symbol}";
        }
        return new WorksheetComponentExample(name, inputs, expected);
    }

    // The inputs of an example, each evaluated ("2 m" → 2 m), by key; or what is wrong with one.
    private static (Dictionary<string, Quantity> Values, string? Problem) InputsOf(WorksheetComponentSpec spec, IReadOnlyDictionary<string, string> written)
    {
        var values = new Dictionary<string, Quantity>(StringComparer.Ordinal);
        for (var i = 0; i < spec.Inputs.Count; i++)
        {
            var name = spec.Inputs[i].Name;
            if (!written.TryGetValue(name, out var text) || ExpressionEngine.Evaluate(text).Result is not ScalarValue { Quantity: var value })
                return (values, $"{name} has no value in the example.");
            values[WorksheetComponentSpec.InputKey(i)] = value;
        }
        return (values, null);
    }

    private static ComponentRequest Request(WorksheetComponentSpec spec, Dictionary<string, Quantity> values, IReadOnlyDictionary<string, string> written) =>
        new("example", PluginId, spec.Id, 1, values, new Dictionary<string, string>(), new Dictionary<string, string>())
        {
            Expressions = spec.Inputs.Select((input, i) => (Key: WorksheetComponentSpec.InputKey(i), Text: written.GetValueOrDefault(input.Name) ?? string.Empty))
                .ToDictionary(p => p.Key, p => p.Text, StringComparer.Ordinal),
        };

    private static bool Close(Quantity actual, Quantity expected, double tolerance) =>
        actual.Dimension == expected.Dimension
        && Math.Abs(actual.Magnitude - expected.Magnitude) <= tolerance * Math.Max(Math.Abs(expected.Magnitude), Math.Abs(actual.Magnitude)) + 1e-300;

    private static ComponentOutcome Failed(WorksheetComponentSpec spec, IReadOnlyList<string> problems) =>
        new(null, problems.Select(p => new Diagnostic(DiagnosticCode.InvalidArgument, p, default)).ToList())
        {
            Report = new ComponentReport(spec.Title, "error", problems[0], []) { Errors = problems },
        };

    private static Diagnostic Warning(string message) => new(DiagnosticCode.InvalidArgument, message, default, DiagnosticSeverity.Warning);

    private static string Label(string? label, string name) => string.IsNullOrWhiteSpace(label) ? name : label;

    // What a definition's LaTeX defines its name as: s\coloneq\frac{N}{B\cdot L} → \frac{N}{B\cdot L}, without a trailing "=" (shown value).
    private static string? RightSide(string latex)
    {
        var at = latex.IndexOf(@"\coloneq", StringComparison.Ordinal);
        var length = @"\coloneq".Length;
        if (at < 0)
        {
            at = latex.IndexOf(":=", StringComparison.Ordinal);
            length = 2;
        }
        if (at < 0)
            return null;
        var right = latex[(at + length)..];
        var equals = right.IndexOf('=');
        if (equals >= 0)
            right = right[..equals];
        return right.Trim() is { Length: > 0 } written ? written : null;
    }

    // The unit of a value written as a number and a unit (3 m, 1200 kN) when it fits the value; null otherwise.
    private static Unit? TypedUnit(string? written, Quantity value)
    {
        if (written is null || System.Text.RegularExpressions.Regex.Match(written, @"^\s*-?[0-9.]+(?:[eE][-+]?[0-9]+)?\s*(?<unit>\S.*)$") is not { Success: true } match)
            return null;
        return ExpressionEngine.ParseUnit(match.Groups["unit"].Value.Trim()) is { } unit && unit.Dimension == value.Dimension ? unit : null;
    }

    private static bool IsPlainNumber(string written) =>
        System.Text.RegularExpressions.Regex.IsMatch(written, @"^\s*-?[0-9.]+(?:[eE][-+]?[0-9]+)?\s*$");

    // A value as a person writes it: 2m → 2 m, 90°C → 90 °C.
    private static string Spaced(string value) =>
        System.Text.RegularExpressions.Regex.Replace(value, @"^(-?[0-9.]+(?:[eE][-+]?[0-9]+)?)(?=\p{L}|°[CF])", "$1 ");

    // EngCal text as a reader writes it: (N)/((B*L)) → N/(B·L).
    private static string Pretty(string formula)
    {
        var text = formula.Replace("*", "·", StringComparison.Ordinal);
        string before;
        do
        {
            before = text;
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\(\(([^()]*)\)\)", "($1)");   // ((x)) → (x)
            text = System.Text.RegularExpressions.Regex.Replace(text, @"(?<![\p{L}\p{N}_])\(([\p{L}\p{N}_.]+)\)", "$1");   // (N) → N, not f(x)
        }
        while (text != before);
        return text;
    }
}

/// <summary>Plugins' components and worksheet components together: each asked for its own.</summary>
public sealed class CombinedComponentHost(IComponentHost? plugins, WorksheetComponents worksheets) : IComponentHost
{
    private IComponentHost? For(string plugin) => plugin == WorksheetComponents.PluginId ? worksheets : plugins;

    public ComponentShape? Shape(string plugin, string type) => For(plugin)?.Shape(plugin, type);

    public string Stamp(string plugin) => For(plugin)?.Stamp(plugin) ?? string.Empty;

    public ComponentOutcome Calculate(ComponentRequest request) =>
        For(request.Plugin)?.Calculate(request)
        ?? new ComponentOutcome(null, [new OCP.Core.Diagnostics.Diagnostic(OCP.Core.Diagnostics.DiagnosticCode.InvalidArgument, "Components cannot be calculated here.", default)]);
}
