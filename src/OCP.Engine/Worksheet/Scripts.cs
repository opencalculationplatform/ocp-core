using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OCP.Core.Units;

namespace OCP.Engine.Worksheet;

/// <summary>A name a script reads or writes, with the unit its number is in (null: SI base units, or none).</summary>
public sealed record ScriptName(string Name, string? Unit);

/// <summary>
/// A Python script region's interface, from its comment lines:
/// <code>
/// # in: L [m], w [kN/m]
/// # out: M [kN*m], R [kN]
/// </code>
/// Inputs are the worksheet's values, as numbers in the unit given (or SI base units), lists for
/// vectors and matrices, str for texts; outputs come back as the names given, in their units.
/// </summary>
public static partial class ScriptInterface
{
    [GeneratedRegex(@"^\s*#\s*(in|out)\s*:(.*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Header();

    [GeneratedRegex(@"^\s*([A-Za-zͰ-Ͽ][\wͰ-Ͽ]*)\s*(?:\[\s*([^\]]+?)\s*\])?\s*$")]
    private static partial Regex Entry();

    public static (IReadOnlyList<ScriptName> Inputs, IReadOnlyList<ScriptName> Outputs, string? Problem) Read(string code)
    {
        var inputs = new List<ScriptName>();
        var outputs = new List<ScriptName>();
        foreach (Match header in Header().Matches(code))
        {
            var list = header.Groups[1].Value.Equals("in", StringComparison.OrdinalIgnoreCase) ? inputs : outputs;
            foreach (var part in SplitOutsideBrackets(header.Groups[2].Value))
            {
                if (part.Trim().Length == 0)
                    continue;
                var entry = Entry().Match(part);
                if (!entry.Success)
                    return (inputs, outputs, $"'{part.Trim()}' is not a name with an optional unit, as L [m].");
                var unit = entry.Groups[2].Success ? entry.Groups[2].Value : null;
                if (unit is not null && ExpressionEngine.ParseUnit(unit.Replace('·', '*')) is null)
                    return (inputs, outputs, $"'{unit}' is not a unit.");
                list.Add(new ScriptName(entry.Groups[1].Value, unit));
            }
        }
        if (outputs.Count == 0)
            return (inputs, outputs, "Say what the script gives with a line such as  # out: M [kN*m], R [kN]");
        if (outputs.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count() != outputs.Count)
            return (inputs, outputs, "Each output is named once.");
        return (inputs, outputs, null);
    }

    private static IEnumerable<string> SplitOutsideBrackets(string text)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            depth += text[i] == '[' ? 1 : text[i] == ']' ? -1 : 0;
            if (text[i] == ',' && depth == 0)
            {
                yield return text[start..i];
                start = i + 1;
            }
        }
        yield return text[start..];
    }

    /// <summary>The unit a script name's number is in: its own, or the SI base units of the value.</summary>
    internal static Unit? UnitOf(ScriptName name) => name.Unit is null ? null : ExpressionEngine.ParseUnit(name.Unit.Replace('·', '*'));
}

/// <summary>What a script is run with: its code and its inputs (numbers, lists of them, texts).</summary>
public sealed record ScriptRequest(string Code, IReadOnlyDictionary<string, object> Inputs, IReadOnlyList<string> Outputs);

/// <summary>A script's outputs (double, double[], double[][] or string), or why there are none.</summary>
public sealed record ScriptOutcome(IReadOnlyDictionary<string, JsonElement>? Outputs, string? Problem);

/// <summary>Runs scripts. The host gives one only when the user lets this worksheet run its scripts.</summary>
public interface IScriptHost
{
    /// <summary>Runs a script; never throws: a failure is the outcome's problem.</summary>
    ScriptOutcome Run(ScriptRequest request);
}

/// <summary>
/// Runs a script in the Python installed on this computer, as a process of its own, with a time
/// limit: its inputs go in and its outputs come back as JSON. It is not a sandbox: the script can
/// do what Python can, which is why a worksheet's scripts run only when the user turns them on.
/// </summary>
public sealed class PythonScriptHost(string python = "python", TimeSpan? timeLimit = null) : IScriptHost
{
    private readonly TimeSpan _limit = timeLimit ?? TimeSpan.FromSeconds(10);

    private string NotFound => $"Python was not found ('{python}'). Install Python 3 from python.org, with 'Add to PATH'.";

    // Reads {code, inputs, outputs} on stdin, runs the code with the inputs as variables, writes
    // the outputs as JSON on stdout (numpy arrays and numbers turned into lists and floats).
    private const string Runner = """
        import json, math, sys
        request = json.load(sys.stdin)
        names = {"__name__": "__ocp__", "math": math}
        names.update(request["inputs"])
        exec(compile(request["code"], "<script>", "exec"), names)
        def plain(value):
            if hasattr(value, "tolist"):
                value = value.tolist()
            if isinstance(value, (list, tuple)):
                return [plain(v) for v in value]
            if isinstance(value, str):
                return value
            return float(value)
        result = {}
        for name in request["outputs"]:
            if name not in names:
                raise NameError(f"the script did not set {name}")
            result[name] = plain(names[name])
        sys.stdout.write("\u0001OCP" + json.dumps(result))
        """;

    public ScriptOutcome Run(ScriptRequest request)
    {
        try
        {
            var start = new ProcessStartInfo(python)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            start.ArgumentList.Add("-I");   // isolated: no user site, no environment variables, no current folder
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(Runner);
            start.Environment["PYTHONIOENCODING"] = "utf-8";
            using var process = Process.Start(start);
            if (process is null)
                return new ScriptOutcome(null, "Python could not be started.");
            try
            {
                process.StandardInput.Write(JsonSerializer.Serialize(new { code = request.Code, inputs = request.Inputs, outputs = request.Outputs }));
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It ended without reading its input: what it wrote, below, says why.
            }
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(_limit))
            {
                process.Kill(entireProcessTree: true);
                return new ScriptOutcome(null, $"The script ran longer than {_limit.TotalSeconds:0} s and was stopped.");
            }
            var text = output.Result;
            var marker = text.LastIndexOf("\u0001OCP", StringComparison.Ordinal);
            // Without Python, Windows has a "python" of its own that only points to the Microsoft Store.
            if (marker < 0 && error.Result.Contains("Python was not found", StringComparison.Ordinal))
                return new ScriptOutcome(null, NotFound);
            if (process.ExitCode != 0 || marker < 0)
                return new ScriptOutcome(null, LastLine(error.Result) ?? "The script failed.");
            var outputs = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(text[(marker + 4)..]);
            return new ScriptOutcome(outputs, null);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new ScriptOutcome(null, NotFound);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or JsonException)
        {
            return new ScriptOutcome(null, $"The script could not be run: {e.Message}");
        }
    }

    // Python's error, without its traceback: "ZeroDivisionError: division by zero".
    private static string? LastLine(string error) =>
        error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
}
