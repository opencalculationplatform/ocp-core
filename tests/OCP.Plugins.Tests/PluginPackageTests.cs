using System.IO.Compression;
using OCP.Plugin.Runtime;

namespace OCP.Plugins.Tests;

/// <summary>Packaging, installing and uninstalling.</summary>
public sealed class PluginPackageTests : IDisposable
{
    private readonly PluginFolders _folders = new();

    public void Dispose() => _folders.Dispose();

    private string Package()
    {
        var path = Path.Combine(_folders.Root, "geometry.ocpplugin");
        PluginPackage.Create(PluginFolders.ExampleBuild, path);
        return path;
    }

    [Fact]
    public void A_package_leaves_out_ocps_own_assemblies()
    {
        using var archive = ZipFile.OpenRead(Package());
        var names = archive.Entries.Select(e => e.FullName).ToList();

        Assert.Contains("plugin.json", names);
        Assert.Contains("OCP.Example.Geometry.dll", names);
        Assert.DoesNotContain(names, n => n.StartsWith("OCP.Core.") || n.StartsWith("OCP.Plugin.Abstractions."));
    }

    [Fact]
    public void The_package_built_by_the_sdk_targets_is_valid()
    {
        var built = Directory.GetFiles(Path.Combine(PluginFolders.ExampleBuild, "..", "..", "packages"), "*.ocpplugin").Single();

        Assert.Equal("ocp.example.geometry", PluginPackage.ReadManifest(built).Id);
    }

    [Fact]
    public async Task Installs_runs_and_uninstalls_a_package()
    {
        await using var manager = _folders.Manager();
        await manager.InitializeAsync();
        Assert.Empty(manager.Plugins);

        var installed = await manager.InstallAsync(Package());

        Assert.Equal(PluginStatus.Active, installed.Status);
        Assert.Equal(PluginSource.Installed, installed.Source);
        Assert.Single(manager.Contributions.Components);

        await manager.UninstallAsync("ocp.example.geometry");

        Assert.Empty(manager.Plugins);
        Assert.Empty(manager.Contributions.Components);
        Assert.False(Directory.Exists(installed.Folder));
    }

    [Fact]
    public async Task Installing_again_replaces_the_installed_version()
    {
        await using var manager = _folders.Manager();
        await manager.InitializeAsync();
        await manager.InstallAsync(Package());

        var again = await manager.InstallAsync(Package());

        Assert.Equal(PluginStatus.Active, again.Status);
        Assert.Single(manager.Plugins);
    }

    [Fact]
    public async Task A_bundled_plugin_cannot_be_uninstalled()
    {
        _folders.AddExample();
        await using var manager = _folders.Manager();
        await manager.InitializeAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.UninstallAsync("ocp.example.geometry"));
    }

    [Fact]
    public void A_package_that_writes_outside_its_folder_is_refused()
    {
        var path = Path.Combine(_folders.Root, "evil.ocpplugin");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(Path.Combine(PluginFolders.ExampleBuild, "plugin.json"), "plugin.json");
            archive.CreateEntryFromFile(Path.Combine(PluginFolders.ExampleBuild, "OCP.Example.Geometry.dll"), "OCP.Example.Geometry.dll");
            using var writer = new StreamWriter(archive.CreateEntry("../../outside.txt").Open());
            writer.Write("escaped");
        }
        var target = Path.Combine(_folders.Root, "target");

        var error = Assert.Throws<PluginPackageException>(() => PluginPackage.Extract(path, target));

        Assert.Contains("outside", error.Message);
        Assert.False(File.Exists(Path.Combine(_folders.Root, "outside.txt")));
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void A_file_that_is_not_a_package_is_refused()
    {
        var path = Path.Combine(_folders.Root, "not.ocpplugin");
        File.WriteAllText(path, "hello");

        Assert.Contains("not a plugin package", Assert.Throws<PluginPackageException>(() => PluginPackage.ReadManifest(path)).Message);
    }

    [Fact]
    public void A_package_without_a_manifest_is_refused()
    {
        var path = Path.Combine(_folders.Root, "empty.ocpplugin");
        using (ZipFile.Open(path, ZipArchiveMode.Create))
        {
        }

        Assert.Contains("plugin.json", Assert.Throws<PluginPackageException>(() => PluginPackage.ReadManifest(path)).Message);
    }
}
