using System.Text.Json;
using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Evaluation;

namespace OCP.Engine.Worksheet;

// A Python script region: its inputs read from above, the script run by the host (only when the
// user lets the worksheet run scripts), and its outputs defined as names for the formulas below.
public sealed partial class Sheet
{
    /// <summary>Starts a line that runs a script region's code; the code follows as a JSON string.</summary>
    public const string ScriptPrefix = "\u0001script ";

    private IScriptHost? _scriptHost;

    /// <summary>Runs scripts; null while the worksheet's scripts are off (the default). Changing it calculates everything again.</summary>
    public IScriptHost? ScriptHost
    {
        get => _scriptHost;
        set
        {
            if (ReferenceEquals(value, _scriptHost))
                return;
            _scriptHost = value;
            _lines = [];
        }
    }

    public static string ScriptLine(string code) => ScriptPrefix + JsonSerializer.Serialize(code);

    private LineState Script(string text, Dictionary<string, Binding> environment)
    {
        var code = JsonSerializer.Deserialize<string>(text[ScriptPrefix.Length..]) ?? string.Empty;
        var (inputs, outputs, problem) = ScriptInterface.Read(code);
        var watched = new HashSet<string>(inputs.Select(i => i.Name), StringComparer.Ordinal);
        LineState Failed(string message, DiagnosticSeverity severity = DiagnosticSeverity.Error) =>
            new(text, null, LineKind.Definition, null, null, null, [new Diagnostic(DiagnosticCode.InvalidArgument, message, default, severity)], watched)
            {
                Several = outputs.Select(o => (o.Name, (Binding?)null)).ToList(),
            };

        if (problem is not null)
            return Failed(problem);
        if (ScriptHost is not { } host)
            return Failed("Scripts are off for this worksheet. Turn on Calculus › Calculation › Run scripts to run them, for worksheets you trust: a script can do what Python can.");

        var scope = new LayeredScope(_base, environment);
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            var unit = ScriptInterface.UnitOf(input);
            var binding = scope.Lookup(input.Name);
            object? value = binding switch
            {
                VariableBinding { Value: ScalarValue { Quantity: var q } } => Number(q, unit),
                VariableBinding { Value: TextValue t } => t.Text,
                VariableBinding { Value: RangeValue r } => r.Values.Elements.Select(e => Number(e, unit)).ToList(),
                VariableBinding { Value: MatrixValue { HasTexts: false, HasComplex: false } m } => m.IsVector
                    ? m.Elements.Select(e => Number(e, unit)).ToList()
                    : Enumerable.Range(0, m.Rows).Select(r => Enumerable.Range(0, m.Columns).Select(c => Number(m.Elements[r * m.Columns + c], unit)).ToList()).ToList(),
                _ => null,
            };
            if (binding is null)
                return Failed($"'{input.Name}' is not defined above the script.");
            if (value is null || value is double.NaN || value is List<object?> list && list.Contains(double.NaN))
                return Failed(unit is null
                    ? $"'{input.Name}' cannot go into the script: a number, a vector, a matrix or a text can."
                    : $"'{input.Name}' is not in units of {unit.Symbol}.");
            values[input.Name] = value;
        }

        ScriptOutcome outcome;
        try
        {
            outcome = host.Run(new ScriptRequest(code, values, outputs.Select(o => o.Name).ToList()));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            outcome = new ScriptOutcome(null, e.Message);
        }
        if (outcome.Outputs is not { } results)
            return Failed($"Python: {outcome.Problem}");

        var definitions = new List<(string Name, Binding? Binding)>();
        foreach (var output in outputs)
        {
            if (!results.TryGetValue(output.Name, out var json) || ToValue(json, ScriptInterface.UnitOf(output)) is not { } value)
                return Failed($"The script's {output.Name} is not a number, a list of numbers or a text.");
            definitions.Add((output.Name, new VariableBinding(value)));
        }
        return new LineState(text, null, LineKind.Definition, null, null, null, [], watched) { Several = definitions, ScriptOutputs = outputs };
    }

    // A value as the script gets it: in the unit asked for, or in SI base units; NaN when the unit does not fit.
    private static object Number(Quantity quantity, Unit? unit) =>
        unit is null ? quantity.Magnitude : unit.Dimension == quantity.Dimension ? quantity.In(unit) : double.NaN;

    internal static Value? ToValue(JsonElement json, Unit? unit)
    {
        Quantity Of(double v) => unit is null ? Quantity.Dimensionless(v) : Quantity.Of(v, unit);
        switch (json.ValueKind)
        {
            case JsonValueKind.Number when double.IsFinite(json.GetDouble()):
                return new ScalarValue(Of(json.GetDouble()));
            case JsonValueKind.String:
                return new TextValue(json.GetString()!);
            case JsonValueKind.Array when json.GetArrayLength() is > 0 and <= MatrixValue.MaxElements:
            {
                var rows = json.EnumerateArray().ToList();
                if (rows.All(r => r.ValueKind == JsonValueKind.Number))
                    return new MatrixValue(rows.Count, 1, rows.Select(r => Of(r.GetDouble())));
                if (rows.All(r => r.ValueKind == JsonValueKind.Array) && rows.Select(r => r.GetArrayLength()).Distinct().Count() == 1
                    && rows[0].GetArrayLength() > 0 && rows.Count * rows[0].GetArrayLength() <= MatrixValue.MaxElements
                    && rows.All(r => r.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Number)))
                    return new MatrixValue(rows.Count, rows[0].GetArrayLength(), rows.SelectMany(r => r.EnumerateArray().Select(e => Of(e.GetDouble()))));
                return null;
            }
            default:
                return null;
        }
    }
}
