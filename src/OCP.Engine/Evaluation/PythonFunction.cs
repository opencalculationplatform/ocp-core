using System.Text.Json;
using System.Text.RegularExpressions;
using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Engine.Evaluation;

/// <summary>A Python function's parameter: its name, its unit (null: SI base units, or none) and whether it may be left out.</summary>
public sealed record PythonParameter(string Name, string? Unit, bool Optional);

/// <summary>
/// A function written in Python, in a file of the user's, that worksheets call like any other:
/// <code>
/// def moment(w: "kN/m", L: "m") -> "kN*m":
///     """Mid-span moment of a simply supported beam."""
///     return w * L**2 / 8
/// </code>
/// <c>moment(10 kN/m, 6 m)</c> gives 45 kN·m. Each argument goes in as a number in its parameter's
/// unit (SI base units without one), a list for a vector or matrix, a str for a text; the result
/// comes back in the unit after <c>-&gt;</c> (none: a plain number). Top-level functions whose name
/// does not start with _ are offered; the file's other code is theirs to use.
/// </summary>
public sealed partial class PythonFunction
{
    private const int CacheSize = 2000;
    private readonly Dictionary<string, Value> _cache = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    private PythonFunction(string module, string name, IReadOnlyList<PythonParameter> parameters, string? resultUnit, string? description, string code)
    {
        Module = module;
        Name = name;
        Parameters = parameters;
        ResultUnit = resultUnit;
        Description = description;
        Code = code;
    }

    /// <summary>The file it is in, without .py.</summary>
    public string Module { get; }

    public string Name { get; }

    public IReadOnlyList<PythonParameter> Parameters { get; }

    /// <summary>The result's unit; null: a plain number (or a text).</summary>
    public string? ResultUnit { get; }

    /// <summary>Its docstring's first paragraph, if it has one.</summary>
    public string? Description { get; }

    /// <summary>The whole file's code, run for each call (its other functions and imports with it).</summary>
    public string Code { get; }

    /// <summary>Runs it; null where Python cannot run (the phone), so a call says so.</summary>
    public IScriptHost? Host { get; init; }

    /// <summary>How to call it: <c>moment(w [kN/m], L [m]) → kN·m</c>.</summary>
    public string Usage =>
        $"{Name}({string.Join(", ", Parameters.Select(p => p.Name + (p.Unit is null ? "" : $" [{p.Unit}]") + (p.Optional ? "?" : "")))})"
        + (ResultUnit is null ? "" : $" → {ResultUnit}");

    public int MinArguments => Parameters.Count(p => !p.Optional);

    [GeneratedRegex(@"^def[ \t]+([A-Za-z][A-Za-z0-9_]*)[ \t]*\(([^)]*)\)[ \t]*(?:->[ \t]*(?:(['""])([^'""\n]*)\3|[^:\n]*))?[ \t]*:", RegexOptions.Multiline)]
    private static partial Regex Definition();

    [GeneratedRegex(@"^\s*([A-Za-z][A-Za-z0-9_]*)\s*(?::\s*(?:(['""])([^'""]*)\2|[^=]*))?\s*(=.*)?$", RegexOptions.Singleline)]
    private static partial Regex Parameter();

    [GeneratedRegex(@"\A\s*[rRuU]?(?:""""""|''')(.*?)(?:""""""|''')", RegexOptions.Singleline)]
    private static partial Regex Docstring();

    /// <summary>
    /// The functions a Python file offers, and what is wrong with those it cannot (a unit OCP does not
    /// know, a parameter such as *args): <c>moment: 'kN/mm²' is not a unit</c>.
    /// </summary>
    public static (IReadOnlyList<PythonFunction> Functions, IReadOnlyList<string> Problems) Read(string module, string code, IScriptHost? host)
    {
        code = code.Replace("\r\n", "\n", StringComparison.Ordinal);
        var functions = new List<PythonFunction>();
        var problems = new List<string>();
        foreach (Match definition in Definition().Matches(code))
        {
            var name = definition.Groups[1].Value;
            if (name.StartsWith('_') || functions.Any(f => f.Name == name))
                continue;
            if (BuiltIns.IsBuiltIn(name))
            {
                problems.Add($"{name}: a built-in function has this name; give it another.");
                continue;
            }
            var parameters = new List<PythonParameter>();
            string? problem = null;
            foreach (var part in Split(definition.Groups[2].Value))
            {
                var match = Parameter().Match(part);
                if (!match.Success)
                {
                    problem = $"{name}: '{part.Trim()}' cannot be given from a worksheet; use plain parameters, as  L: \"m\"";
                    break;
                }
                var unit = match.Groups[3].Success ? match.Groups[3].Value.Trim() : null;
                if (unit is { Length: 0 })
                    unit = null;
                if (unit is not null && UnitOf(unit) is null)
                {
                    problem = $"{name}: '{unit}' is not a unit OCP knows; write it as in a formula, e.g. kN/m or mm^2.";
                    break;
                }
                parameters.Add(new PythonParameter(match.Groups[1].Value, unit, match.Groups[4].Success));
            }
            var result = definition.Groups[4].Success ? definition.Groups[4].Value.Trim() : null;
            if (result is { Length: 0 })
                result = null;
            if (problem is null && result is not null && UnitOf(result) is null)
                problem = $"{name}: '{result}' is not a unit OCP knows; write it as in a formula, e.g. kN*m.";
            if (problem is not null)
            {
                problems.Add(problem);
                continue;
            }
            var body = code[(definition.Index + definition.Length)..];
            var doc = Docstring().Match(body) is { Success: true } d ? FirstParagraph(d.Groups[1].Value) : null;
            functions.Add(new PythonFunction(module, name, parameters, result, doc, code) { Host = host });
        }
        return (functions, problems);
    }

    /// <summary>The value for these arguments, or what is wrong, with the argument it is about (null: the call).</summary>
    public (Value? Value, string? Problem, int? Argument) Call(IReadOnlyList<Value> arguments)
    {
        if (arguments.Count < MinArguments || arguments.Count > Parameters.Count)
            return (null, $"'{Name}' takes {Count()}: {Usage}.", null);
        if (Host is null)
            return (null, $"'{Name}' is a Python function; Python functions run in OCP for Windows, with Python installed.", null);

        var inputs = new List<object>();
        for (var i = 0; i < arguments.Count; i++)
        {
            var unit = Parameters[i].Unit is { } u ? UnitOf(u) : null;
            if (Input(arguments[i], unit) is not { } input)
                return (null, unit is null
                    ? $"'{Parameters[i].Name}' cannot go into Python: a number, a vector, a matrix or a text can."
                    : $"'{Parameters[i].Name}' is in units of {unit.Symbol}.", i);
            inputs.Add(input);
        }

        var key = JsonSerializer.Serialize(inputs);
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var known))
                return (known, null, null);
        }

        ScriptOutcome outcome;
        try
        {
            var code = Code + $"\n\n__ocp_result__ = {Name}(*__ocp_args__)\n";
            outcome = Host.Run(new ScriptRequest(code, new Dictionary<string, object> { ["__ocp_args__"] = inputs }, ["__ocp_result__"]));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            outcome = new ScriptOutcome(null, e.Message);
        }
        if (outcome.Outputs is not { } outputs)
            return (null, $"Python ({Module}.py): {outcome.Problem}", null);
        if (!outputs.TryGetValue("__ocp_result__", out var json) || Sheet.ToValue(json, ResultUnit is { } r ? UnitOf(r) : null) is not { } value)
            return (null, $"'{Name}' gave something that is not a number, a list of numbers or a text.", null);

        lock (_lock)
        {
            if (_cache.Count >= CacheSize)
                _cache.Clear();
            _cache[key] = value;
        }
        return (value, null, null);
    }

    private string Count()
    {
        var most = Parameters.Count;
        var least = MinArguments;
        var many = least == most ? $"{most}" : $"{least} to {most}";
        return most == 1 && least == 1 ? "1 argument" : $"{many} arguments";
    }

    // An argument as Python gets it: in the unit asked for, or in SI base units; null when it does not fit.
    private static object? Input(Value value, Unit? unit)
    {
        object? Number(Quantity q) => unit is null ? q.Magnitude : unit.Dimension == q.Dimension ? q.In(unit) : null;
        switch (value)
        {
            case ScalarValue { Quantity: var q }:
                return Number(q);
            case TextValue t:
                return unit is null ? t.Text : null;
            case RangeValue r:
                return All(r.Values.Elements.Select(Number).ToList());
            case MatrixValue { HasTexts: false, HasComplex: false } m:
                if (m.IsVector)
                    return All(m.Elements.Select(Number).ToList());
                var rows = new List<object>();
                for (var row = 0; row < m.Rows; row++)
                {
                    if (All(Enumerable.Range(0, m.Columns).Select(c => Number(m.Elements[row * m.Columns + c])).ToList()) is not { } list)
                        return null;
                    rows.Add(list);
                }
                return rows;
            default:
                return null;
        }

        static List<object>? All(List<object?> items) => items.Contains(null) ? null : items.Cast<object>().ToList();
    }

    private static Unit? UnitOf(string unit) => ExpressionEngine.ParseUnit(unit
        .Replace("²", "^2", StringComparison.Ordinal).Replace("³", "^3", StringComparison.Ordinal).Replace("⁴", "^4", StringComparison.Ordinal)
        .Replace('·', '*').Replace('⋅', '*'));

    private static string? FirstParagraph(string text)
    {
        var paragraph = text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim().Split("\n\n")[0];
        var line = Regex.Replace(paragraph, @"\s+", " ").Trim();
        return line.Length == 0 ? null : line;
    }

    // Parameters split at commas outside brackets and quotes.
    private static IEnumerable<string> Split(string text)
    {
        if (text.Trim().Length == 0)
            yield break;
        var depth = 0;
        char? quote = null;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is not null)
            {
                if (c == quote)
                    quote = null;
                continue;
            }
            if (c is '"' or '\'')
                quote = c;
            else if (c is '(' or '[' or '{')
                depth++;
            else if (c is ')' or ']' or '}')
                depth--;
            else if (c == ',' && depth == 0)
            {
                yield return text[start..i];
                start = i + 1;
            }
        }
        if (text[start..].Trim().Length > 0)
            yield return text[start..];
    }
}

public sealed record PythonBinding(PythonFunction Function) : Binding;
