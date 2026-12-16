using System.Text.Json.Nodes;
using OCP.Core.Units;
using OCP.Engine;
using OCP.Plugin.Abstractions;
using OCP.Plugin.Runtime;

namespace OCP.Plugins.Tests;

/// <summary>Discovery, compatibility, dependencies, loading, enabling and disabling.</summary>
public sealed class PluginLifecycleTests : IDisposable
{
    private readonly PluginFolders _folders = new();

    public void Dispose() => _folders.Dispose();

    private static double Evaluate(PluginManager manager, string expression) =>
        ExpressionEngine.Evaluate(expression, library: manager.Contributions.Library).Value!.Value.Magnitude;

    [Fact]
    public async Task Loads_the_example_plugin_and_its_functions_work()
    {
        _folders.AddExample();
        await using var manager = _folders.Manager();

        await manager.InitializeAsync();

        var plugin = Assert.Single(manager.Plugins);
        Assert.Equal(PluginStatus.Active, plugin.Status);
        Assert.Equal("ocp.example.geometry", plugin.Id);
        Assert.Contains("3 functions", plugin.Contributions);
        // A hexagon of side 1 m: 3·√3/2 m².
        Assert.Equal(3 * Math.Sqrt(3) / 2, Evaluate(manager, "A_poly(6, 1 m)"), 12);
        Assert.Single(manager.Contributions.Components);
        Assert.Single(manager.Contributions.Commands);
        Assert.Single(manager.Contributions.Templates);
    }

    [Fact]
    public async Task A_plugins_unit_is_there_while_it_is_enabled()
    {
        _folders.AddExample();
        await using var manager = _folders.Manager();
        await manager.InitializeAsync();

        Assert.Equal(1.8288, Evaluate(manager, "1 fathom"), 12);

        await manager.SetEnabledAsync("ocp.example.geometry", false);

        Assert.False(UnitCatalog.Contains("fathom"));
        Assert.Equal(PluginStatus.Disabled, manager.Plugins.Single().Status);
        Assert.Empty(manager.Contributions.Functions);

        await manager.SetEnabledAsync("ocp.example.geometry", true);

        Assert.True(UnitCatalog.Contains("fathom"));
        Assert.Equal(PluginStatus.Active, manager.Plugins.Single().Status);
    }

    [Fact]
    public async Task Disabling_is_remembered()
    {
        _folders.AddExample();
        await using (var first = _folders.Manager())
        {
            await first.InitializeAsync();
            await first.SetEnabledAsync("ocp.example.geometry", false);
        }

        await using var second = _folders.Manager();
        await second.InitializeAsync();

        Assert.Equal(PluginStatus.Disabled, second.Plugins.Single().Status);
        Assert.False(second.Plugins.Single().Enabled);
    }

    [Fact]
    public async Task A_plugin_for_another_api_is_not_loaded()
    {
        _folders.AddExample(changeManifest: m => m["apiVersion"] = "2.0");
        await using var manager = _folders.Manager();

        await manager.InitializeAsync();

        var plugin = manager.Plugins.Single();
        Assert.Equal(PluginStatus.Incompatible, plugin.Status);
        Assert.Contains("plugin API 2.0", plugin.Problems.Single());
    }

    [Fact]
    public async Task An_invalid_manifest_is_reported_and_nothing_loads()
    {
        _folders.AddExample(changeManifest: m => m.Remove("entry"));
        await using var manager = _folders.Manager();

        await manager.InitializeAsync();

        var plugin = manager.Plugins.Single();
        Assert.Equal(PluginStatus.Invalid, plugin.Status);
        Assert.Contains(plugin.Problems, p => p.Contains("entry"));
    }

    [Fact]
    public async Task Dependencies_load_first_and_missing_ones_are_reported()
    {
        _folders.AddTestPlugin("test.base", typeof(WorkingPlugin));
        _folders.AddTestPlugin("test.dependent", typeof(WorkingPlugin), dependsOn: ["test.base"]);
        _folders.AddTestPlugin("test.orphan", typeof(WorkingPlugin), dependsOn: ["test.absent"]);
        await using var manager = _folders.Manager();

        await manager.InitializeAsync();

        Assert.Equal(PluginStatus.Active, manager.Plugins.Single(p => p.Id == "test.base").Status);
        Assert.Equal(PluginStatus.MissingDependency, manager.Plugins.Single(p => p.Id == "test.orphan").Status);
        Assert.Contains("not installed", manager.Plugins.Single(p => p.Id == "test.orphan").Problems.Single());
        // Both offer f_ok: the first loaded (the dependency) keeps it, the other is told why not.
        var dependent = manager.Plugins.Single(p => p.Id == "test.dependent");
        Assert.Equal(PluginStatus.Active, dependent.Status);
        Assert.Contains(dependent.Problems, p => p.Contains("another plugin already has it"));
    }

    [Fact]
    public async Task Disabling_a_dependency_stops_its_dependents()
    {
        _folders.AddTestPlugin("test.base", typeof(WorkingPlugin));
        _folders.AddTestPlugin("test.dependent", typeof(WorkingPlugin), dependsOn: ["test.base"]);
        await using var manager = _folders.Manager();
        await manager.InitializeAsync();

        await manager.SetEnabledAsync("test.base", false);

        var dependent = manager.Plugins.Single(p => p.Id == "test.dependent");
        Assert.Equal(PluginStatus.MissingDependency, dependent.Status);
        Assert.Contains("disabled", dependent.Problems.Single());
    }

    [Fact]
    public async Task A_dependency_cycle_loads_neither()
    {
        _folders.AddTestPlugin("test.one", typeof(WorkingPlugin), dependsOn: ["test.two"]);
        _folders.AddTestPlugin("test.two", typeof(WorkingPlugin), dependsOn: ["test.one"]);
        await using var manager = _folders.Manager();

        await manager.InitializeAsync();

        Assert.All(manager.Plugins, p => Assert.Equal(PluginStatus.MissingDependency, p.Status));
        Assert.All(manager.Plugins, p => Assert.Contains("cycle", p.Problems.Single()));
    }

    [Theory]
    [InlineData(typeof(ThrowingPlugin), "broken on purpose")]
    [InlineData(typeof(NotAPlugin), "does not implement")]
    public async Task A_plugin_that_fails_is_reported_and_the_others_still_load(Type entry, string expected)
    {
        _folders.AddTestPlugin("test.bad", entry);
        _folders.AddTestPlugin("test.good", typeof(WorkingPlugin));
        await using var manager = _folders.Manager();

        await manager.InitializeAsync();

        var bad = manager.Plugins.Single(p => p.Id == "test.bad");
        Assert.Equal(PluginStatus.Failed, bad.Status);
        Assert.Contains(expected, bad.Problems.Single());
        Assert.Equal(PluginStatus.Active, manager.Plugins.Single(p => p.Id == "test.good").Status);
        Assert.Contains(manager.Log.EntriesOf(PluginLog.RuntimeSource), e => e.Level == PluginLogLevel.Error && e.Properties["Id"] == "test.bad");
    }

    [Fact]
    public async Task A_plugin_that_never_starts_times_out()
    {
        _folders.AddTestPlugin("test.hangs", typeof(HangingPlugin));
        await using var manager = _folders.Manager(timeout: TimeSpan.FromMilliseconds(200));

        await manager.InitializeAsync();

        Assert.Contains("did not start", manager.Plugins.Single().Problems.Single());
    }

    [Fact]
    public async Task Clashing_contributions_are_refused_and_a_throwing_function_is_an_error()
    {
        _folders.AddTestPlugin("test.clash", typeof(ClashingPlugin));
        await using var manager = _folders.Manager();

        await manager.InitializeAsync();

        var plugin = manager.Plugins.Single();
        Assert.Equal(PluginStatus.Active, plugin.Status);
        Assert.Contains(plugin.Problems, p => p.Contains("built-in"));
        Assert.Contains(plugin.Problems, p => p.Contains("kN"));
        Assert.Equal(1000, UnitCatalog.Get("kN").Scale);
        var result = ExpressionEngine.Evaluate("f_throws()", library: manager.Contributions.Library);
        Assert.Contains("thrown by the plugin", result.Diagnostics.Single().Message);
    }

    [Fact]
    public async Task The_load_policy_can_refuse_a_plugin()
    {
        _folders.AddExample(changeManifest: m => m["edition"] = "premium");
        await using var manager = _folders.Manager(new PremiumNeedsLicence());

        await manager.InitializeAsync();

        Assert.Equal(PluginStatus.Refused, manager.Plugins.Single().Status);
    }

    [Fact]
    public async Task The_later_of_two_copies_is_used()
    {
        _folders.AddExample("old");
        _folders.AddExample("new", m => m["version"] = "0.2.0");
        await using var manager = _folders.Manager();

        await manager.InitializeAsync();

        Assert.Equal(PluginStatus.Active, manager.Plugins.Single(p => p.Folder.EndsWith("new")).Status);
        Assert.Equal(PluginStatus.Superseded, manager.Plugins.Single(p => p.Folder.EndsWith("old")).Status);
    }

    [Fact]
    public async Task Settings_are_validated_saved_and_change_the_stamp()
    {
        _folders.AddExample();
        await using (var manager = _folders.Manager())
        {
            await manager.InitializeAsync();
            var stamp = manager.StampOf("ocp.example.geometry");

            Assert.Contains("from 2 to 10", manager.SetSetting("ocp.example.geometry", "digits", "50"));
            Assert.Null(manager.SetSetting("ocp.example.geometry", "digits", "6"));

            Assert.NotEqual(stamp, manager.StampOf("ocp.example.geometry"));
        }

        await using var again = _folders.Manager();
        await again.InitializeAsync();
        Assert.Equal("6", again.SettingsOf("ocp.example.geometry")!.Get("digits"));
    }

    private sealed class PremiumNeedsLicence : IPluginLoadPolicy
    {
        public string? Refusal(PluginManifest manifest) => manifest.Edition == PluginEditions.Premium ? "No licence." : null;
    }
}
