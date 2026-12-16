using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using OCP.Plugin.Abstractions;
using OCP.Plugin.Runtime;

namespace OCP.Plugins.Tests;

/// <summary>
/// Plugin folders for the tests: copies of the example plugin's build output, and plugins made
/// of this test assembly's own misbehaving plugin types, each in a temporary folder.
/// </summary>
public sealed class PluginFolders : IDisposable
{
    public PluginFolders()
    {
        Root = Directory.CreateTempSubdirectory("ocp-plugins-").FullName;
        Bundled = Directory.CreateDirectory(Path.Combine(Root, "bundled")).FullName;
        Installed = Path.Combine(Root, "installed");
        Data = Path.Combine(Root, "data");
    }

    public string Root { get; }
    public string Bundled { get; }
    public string Installed { get; }
    public string Data { get; }

    /// <summary>The example plugin's build output.</summary>
    public static string ExampleBuild { get; } = Path.GetFullPath(
        typeof(PluginFolders).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ExamplePluginFolder").Value!);

    public PluginManager Manager(IPluginLoadPolicy? policy = null, TimeSpan? timeout = null) =>
        new(new PluginManagerOptions(new Version(0, 1, 0))
        {
            BundledFolder = Bundled,
            InstallFolder = Installed,
            DataFolder = Data,
            Policy = policy ?? AllowAllPlugins.Instance,
            Timeout = timeout ?? TimeSpan.FromSeconds(30),
        });

    /// <summary>Copies the example plugin into the bundled folder, optionally changing its manifest.</summary>
    public string AddExample(string folderName = "geometry", Action<JsonObject>? changeManifest = null)
    {
        var target = Path.Combine(Bundled, folderName);
        CopyFolder(ExampleBuild, target);
        if (changeManifest is not null)
            ChangeManifest(target, changeManifest);
        return target;
    }

    /// <summary>A plugin whose entry type is one of this assembly's test plugins.</summary>
    public string AddTestPlugin(string id, Type entryType, string[]? dependsOn = null, string apiVersion = "1.0", string version = "1.0.0")
    {
        var target = Directory.CreateDirectory(Path.Combine(Bundled, id)).FullName;
        var assembly = typeof(PluginFolders).Assembly.Location;
        File.Copy(assembly, Path.Combine(target, Path.GetFileName(assembly)));
        var manifest = new JsonObject
        {
            ["manifestVersion"] = 1,
            ["id"] = id,
            ["name"] = id,
            ["version"] = version,
            ["description"] = "A test plugin.",
            ["publisher"] = new JsonObject { ["name"] = "Tests" },
            ["apiVersion"] = apiVersion,
            ["entry"] = new JsonObject { ["assembly"] = Path.GetFileName(assembly), ["type"] = entryType.FullName },
            ["dependencies"] = new JsonArray((dependsOn ?? []).Select(d => (JsonNode)new JsonObject { ["id"] = d, ["version"] = ">=1.0.0" }).ToArray()),
        };
        File.WriteAllText(Path.Combine(target, ManifestReader.FileName), manifest.ToJsonString());
        return target;
    }

    public static void ChangeManifest(string folder, Action<JsonObject> change)
    {
        var path = Path.Combine(folder, ManifestReader.FileName);
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        change(manifest);
        File.WriteAllText(path, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void CopyFolder(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Starts and offers one function, f_ok(x) = 2x.</summary>
public sealed class WorkingPlugin : IOcpPlugin
{
    public ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        context.Register(new OkFunctions());
        return ValueTask.CompletedTask;
    }

    public ValueTask ShutdownAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    private sealed class OkFunctions : ICalculationFunctionProvider
    {
        public IEnumerable<CalculationFunction> GetFunctions() =>
            [new("f_ok", 1, 1, "f_ok(x)", "Twice x.", "Tests", args => FunctionResult.Ok(args[0] with { Magnitude = 2 * args[0].Magnitude }))];
    }
}

/// <summary>Throws while starting.</summary>
public sealed class ThrowingPlugin : IOcpPlugin
{
    public ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("broken on purpose");

    public ValueTask ShutdownAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
}

/// <summary>Never finishes starting.</summary>
public sealed class HangingPlugin : IOcpPlugin
{
    public async ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken) =>
        await Task.Delay(Timeout.Infinite, cancellationToken);

    public ValueTask ShutdownAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
}

/// <summary>Offers a function whose name is a built-in, one that throws, and a unit that exists.</summary>
public sealed class ClashingPlugin : IOcpPlugin
{
    public ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        context.Register(new Clashes());
        return ValueTask.CompletedTask;
    }

    public ValueTask ShutdownAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    private sealed class Clashes : ICalculationFunctionProvider, IUnitProvider
    {
        public IEnumerable<CalculationFunction> GetFunctions() =>
        [
            new("sqrt", 1, 1, "sqrt(x)", "A clash.", "Tests", args => FunctionResult.Ok(args[0])),
            new("f_throws", 0, 0, "f_throws()", "Throws.", "Tests", _ => throw new InvalidOperationException("thrown by the plugin")),
        ];

        public IEnumerable<UnitDefinition> GetUnits() => [new("kN", 1, default, "A clash.")];
    }
}

/// <summary>Not a plugin at all.</summary>
public sealed class NotAPlugin;
