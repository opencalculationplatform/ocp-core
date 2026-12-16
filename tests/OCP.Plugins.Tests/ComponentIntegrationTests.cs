using System.Text.Json;
using OCP.Core.Documents;
using OCP.Core.Persistence;
using OCP.Engine.Worksheet;
using OCP.Plugin.Abstractions;
using OCP.Plugin.Runtime;

// Plugins register units in OCP's one unit catalog: tests that load plugins run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace OCP.Plugins.Tests;

/// <summary>Plugin components on a worksheet: calculation, recalculation, a missing plugin, saving.</summary>
public sealed class ComponentIntegrationTests : IDisposable
{
    private const string Plugin = "ocp.example.geometry";
    private readonly PluginFolders _folders = new();

    public void Dispose() => _folders.Dispose();

    private static Region Formula(double y, string latex) => new(RegionId.New(), RegionKind.Math, 0, y, latex);

    private static Region Polygon(double y, string side, string? name = "A_c") =>
        new(RegionId.New(), RegionKind.Component, 0, y, "Regular polygon")
        {
            Component = new ComponentData(Plugin, "regular-polygon", 1, new Dictionary<string, string> { ["side"] = side }) { Name = name },
        };

    private async Task<PluginManager> Started()
    {
        _folders.AddExample();
        var manager = _folders.Manager();
        await manager.InitializeAsync();
        return manager;
    }

    private static DocumentCalculator Calculator(PluginManager manager) =>
        new(library: manager.Contributions.Library, components: new PluginComponentHost(manager));

    [Fact]
    public async Task A_component_uses_the_names_above_it_and_defines_its_own()
    {
        await using var manager = await Started();
        var side = Formula(0, @"a\coloneq 2\,\mathrm{m}");
        var polygon = Polygon(40, "a");
        var below = Formula(200, "A_c=");
        var calculator = Calculator(manager);

        var results = calculator.Update(new WorksheetDocument([side, polygon, below]));

        var component = results[polygon.Id].Component!;
        Assert.False(component.Missing);
        var payload = Assert.IsType<ComponentResult>(component.Payload);
        Assert.Equal(ComponentStatus.Calculated, payload.Status);
        Assert.Single(payload.Visuals);
        // 6 sides of 2 m: 6·4/(4·tan 30°) = 6√3 m².
        Assert.Equal(6 * Math.Sqrt(3), results[below.Id].Line!.Value!.Value.Magnitude, 9);
    }

    [Fact]
    public async Task Changing_a_name_it_uses_recalculates_it_and_nothing_else_does()
    {
        await using var manager = await Started();
        var side = Formula(0, @"a\coloneq 2\,\mathrm{m}");
        var unrelated = Formula(20, @"z\coloneq 1");
        var polygon = Polygon(40, "a");
        var calculator = Calculator(manager);
        calculator.Update(new WorksheetDocument([side, unrelated, polygon]));

        calculator.Update(new WorksheetDocument([side, unrelated with { Content = @"z\coloneq 2" }, polygon]));
        Assert.DoesNotContain(3, calculator.LastEvaluatedLines);

        var results = calculator.Update(new WorksheetDocument([side with { Content = @"a\coloneq 1\,\mathrm{m}" }, unrelated, polygon]));
        Assert.Contains(3, calculator.LastEvaluatedLines);
        Assert.Equal(3 * Math.Sqrt(3) / 2, results[polygon.Id].Component!.Value!.Value.Magnitude, 9);
    }

    [Fact]
    public async Task A_setting_change_recalculates_the_component()
    {
        await using var manager = await Started();
        var polygon = Polygon(0, "100 mm");
        var calculator = Calculator(manager);
        var before = ((ComponentResult)calculator.Update(new WorksheetDocument([polygon]))[polygon.Id].Component!.Payload!).Summary;

        manager.SetSetting(Plugin, "digits", "2");
        var after = ((ComponentResult)calculator.Update(new WorksheetDocument([polygon]))[polygon.Id].Component!.Payload!).Summary;

        Assert.Equal("A = 25980 mm²", before);
        Assert.Equal("A = 26000 mm²", after);
    }

    [Theory]
    [InlineData("3 kN", "must be in m")]
    [InlineData("b_undefined", "b_undefined")]
    [InlineData("", "empty")]
    public async Task Wrong_input_is_reported_against_its_parameter(string side, string expected)
    {
        await using var manager = await Started();
        var polygon = Polygon(0, side);

        var result = Calculator(manager).Update(new WorksheetDocument([polygon]))[polygon.Id];

        var error = Assert.Single(result.Diagnostics);
        Assert.Contains("Side length (a)", error.Message);
        Assert.Contains(expected, error.Message);
        Assert.Equal(ComponentStatus.Error, ((ComponentResult)result.Component!.Payload!).Status);
    }

    [Fact]
    public async Task Without_its_plugin_a_component_is_kept_and_says_so()
    {
        await using var manager = await Started();
        await manager.SetEnabledAsync(Plugin, false);
        var polygon = Polygon(0, "a");
        var below = Formula(100, "A_c=");

        var results = Calculator(manager).Update(new WorksheetDocument([polygon, below]));

        Assert.True(results[polygon.Id].Component!.Missing);
        Assert.Contains("not installed or is disabled", results[polygon.Id].Diagnostics.Single().Message);
        Assert.True(results[below.Id].HasErrors);   // A_c is unknown, not a stale value

        await manager.SetEnabledAsync(Plugin, true);
        var again = Calculator(manager).Update(new WorksheetDocument([Formula(-20, @"a\coloneq 1\,\mathrm{m}"), polygon, below]));
        Assert.False(again[polygon.Id].Component!.Missing);
        Assert.False(again[below.Id].HasErrors);
    }

    [Fact]
    public void A_component_survives_saving_and_loading_including_fields_this_version_does_not_know()
    {
        var unknown = JsonDocument.Parse("""{ "layout": { "columns": 2 } }""").RootElement;
        var region = Polygon(0, "L/2") with
        {
            Component = new ComponentData("com.example.future", "beam-v9", 3, new Dictionary<string, string> { ["span"] = "L/2", ["grade"] = "S355" })
            {
                Name = "U_1",
                PluginVersion = "9.1.0",
                Expanded = false,
                Unknown = new Dictionary<string, JsonElement> { ["layout"] = unknown.GetProperty("layout") },
            },
        };
        using var memory = new MemoryStream();

        WorksheetFile.Save(new WorksheetDocument([region]), memory);
        memory.Position = 0;
        var loaded = WorksheetFile.Load(memory).Document.Regions.Single();

        Assert.Equal(RegionKind.Component, loaded.Kind);
        var data = loaded.Component!;
        Assert.Equal(("com.example.future", "beam-v9", 3, "U_1", "9.1.0", false), (data.Plugin, data.Type, data.TypeVersion, data.Name, data.PluginVersion, data.Expanded));
        Assert.Equal("L/2", data.Values["span"]);
        Assert.Equal(2, data.Unknown!["layout"].GetProperty("columns").GetInt32());
        Assert.Equal(WorksheetFile.SerializeContent(new WorksheetDocument([region])), WorksheetFile.SerializeContent(new WorksheetDocument([loaded])));
    }

    [Theory]
    [InlineData("Bad Id", "steel-beam")]
    [InlineData("ocp.structural", "1beam")]
    public void An_invalid_component_is_refused_on_loading(string plugin, string type)
    {
        var region = Polygon(0, "1 m") with { Component = new ComponentData(plugin, type, 1, new Dictionary<string, string>()) };
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([region]), memory);
        memory.Position = 0;

        Assert.Contains("invalid component", Assert.Throws<WorksheetFileException>(() => WorksheetFile.Load(memory)).Message);
    }
}
