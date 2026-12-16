using System.Text.Json;
using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>Python script regions: inputs in their units, outputs as names, off until turned on.</summary>
public class ScriptTests
{
    private const string Beam = "# in: L [m], w [kN/m]\n# out: M [kN*m], R [kN]\nM = w * L**2 / 8\nR = w * L / 2";

    // Stands in for Python: runs the beam formulas on the inputs it is given.
    private sealed class BeamHost : IScriptHost
    {
        public ScriptRequest? Last { get; private set; }

        public ScriptOutcome Run(ScriptRequest request)
        {
            Last = request;
            var (l, w) = ((double)request.Inputs["L"], (double)request.Inputs["w"]);
            return new ScriptOutcome(new Dictionary<string, JsonElement>
            {
                ["M"] = JsonSerializer.SerializeToElement(w * l * l / 8),
                ["R"] = JsonSerializer.SerializeToElement(w * l / 2),
            }, null);
        }
    }

    private static Region Math(double y, string latex) => new(RegionId.New(), RegionKind.Math, 0, y, latex);

    private static (DocumentCalculator Calculator, WorksheetDocument Document, Region Script, Region Use) Worksheet(string code = Beam)
    {
        var script = new Region(RegionId.New(), RegionKind.Script, 0, 80, code);
        var use = Math(160, @"M\cdot2=");
        var document = new WorksheetDocument([Math(0, @"L\coloneq6\,m"), Math(40, @"w\coloneq10\,\frac{kN}{m}"), script, use]);
        return (new DocumentCalculator(UnitPreferences.Si), document, script, use);
    }

    [Fact]
    public void The_interface_lines_name_inputs_and_outputs_with_units()
    {
        var (inputs, outputs, problem) = ScriptInterface.Read(Beam);
        Assert.Null(problem);
        Assert.Equal([new ScriptName("L", "m"), new ScriptName("w", "kN/m")], inputs);
        Assert.Equal([new ScriptName("M", "kN*m"), new ScriptName("R", "kN")], outputs);
        Assert.NotNull(ScriptInterface.Read("x = 1").Problem);                       // no # out:
        Assert.NotNull(ScriptInterface.Read("# out: M [furlongs]").Problem);         // not a unit
    }

    [Fact]
    public void Scripts_are_off_until_turned_on()
    {
        var (calculator, document, script, _) = Worksheet();
        var results = calculator.Update(document);
        Assert.Contains(results[script.Id].Diagnostics, d => d.Message.Contains("Scripts are off"));
    }

    [Fact]
    public void Inputs_go_in_their_units_and_outputs_come_back_as_names()
    {
        var (calculator, document, script, use) = Worksheet();
        var host = new BeamHost();
        calculator.ScriptHost = host;
        var results = calculator.Update(document);
        Assert.Equal(6.0, host.Last!.Inputs["L"]);
        Assert.Equal(10.0, host.Last.Inputs["w"]);                                     // kN/m, as asked
        Assert.False(results[script.Id].HasErrors);
        Assert.Equal(90_000.0, results[use.Id].Line!.Value!.Value.Magnitude, 6);        // 2·45 kN·m, in N·m
        Assert.Contains(@"\mathrm{kN}", OCP.Engine.Reports.ResultFormatting.ToLatex(results[script.Id].Line, new OCP.Core.Formatting.NumberFormat(4)));
    }

    [Fact]
    public void Python_runs_the_script_when_it_is_installed()
    {
        var python = new PythonScriptHost();
        var outcome = python.Run(new ScriptRequest("y = [v * 2 for v in x]\nz = math.sqrt(16)\ns = 'OK'", new Dictionary<string, object> { ["x"] = new List<object> { 1.0, 2.0 } }, ["y", "z", "s"]));
        if (outcome.Problem?.Contains("not found") == true)
            return;   // no Python on this computer
        Assert.Null(outcome.Problem);
        Assert.Equal([2.0, 4.0], outcome.Outputs!["y"].EnumerateArray().Select(e => e.GetDouble()));
        Assert.Equal(4, outcome.Outputs["z"].GetDouble());
        Assert.Equal("OK", outcome.Outputs["s"].GetString());
    }

    [Fact]
    public void A_Python_error_is_reported_without_its_traceback()
    {
        var outcome = new PythonScriptHost().Run(new ScriptRequest("y = 1 / 0", new Dictionary<string, object>(), ["y"]));
        if (outcome.Problem?.Contains("not found") == true)
            return;
        Assert.Equal("ZeroDivisionError: division by zero", outcome.Problem);
    }

    [Fact]
    public void A_script_that_runs_too_long_is_stopped()
    {
        var outcome = new PythonScriptHost(timeLimit: TimeSpan.FromSeconds(1)).Run(new ScriptRequest("while True: pass", new Dictionary<string, object>(), ["y"]));
        if (outcome.Problem?.Contains("not found") == true)
            return;
        Assert.Contains("longer than", outcome.Problem);
    }
}
