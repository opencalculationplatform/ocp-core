using System.Reflection;
using System.Runtime.Loader;

namespace OCP.Plugin.Runtime;

/// <summary>
/// The assembly load context of one plugin. Its own assemblies and their private dependencies
/// load into it, so plugins can use different versions of the same library; OCP's contract
/// assemblies (<see cref="SharedAssemblies"/>) and .NET itself come from OCP, so a plugin's types
/// and OCP's are the same types. Assemblies of plugins it depends on come from their contexts.
/// </summary>
/// <remarks>
/// Assemblies are read into memory rather than mapped from their files, so an installed
/// plugin's files are not locked and can be updated or removed while OCP runs. The context is
/// collectible: once a disabled plugin's objects are no longer used, it is unloaded.
/// <para>A load context is not a security boundary: the code runs with OCP's rights.</para>
/// </remarks>
public sealed class PluginLoadContext : AssemblyLoadContext
{
    /// <summary>Assemblies a plugin always shares with OCP, whatever it ships.</summary>
    public static IReadOnlyList<string> SharedAssemblies { get; } = ["OCP.Core", "OCP.Plugin.Abstractions", "OCP.Plugin.SDK"];

    private readonly string _folder;
    private readonly AssemblyDependencyResolver _resolver;
    private readonly IReadOnlyList<PluginLoadContext> _dependencies;

    /// <param name="pluginId">For the context's name, seen in diagnostics.</param>
    /// <param name="mainAssemblyPath">The plugin's entry assembly; its .deps.json, if any, says where its dependencies are.</param>
    /// <param name="dependencies">The contexts of the plugins it depends on.</param>
    public PluginLoadContext(string pluginId, string mainAssemblyPath, IReadOnlyList<PluginLoadContext> dependencies)
        : base($"plugin:{pluginId}", isCollectible: true)
    {
        _folder = Path.GetDirectoryName(Path.GetFullPath(mainAssemblyPath))!;
        _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
        _dependencies = dependencies;
    }

    /// <summary>Loads the plugin's entry assembly.</summary>
    public Assembly LoadMain(string path) => LoadFromFileInMemory(path);

    /// <inheritdoc />
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is { } name && SharedAssemblies.Contains(name, StringComparer.OrdinalIgnoreCase))
            return null;   // OCP's own copy, from the default context

        // A plugin this one depends on owns it: use that plugin's copy, so their types match.
        foreach (var dependency in _dependencies)
            if (dependency.Owns(assemblyName))
                return dependency.LoadFromAssemblyName(assemblyName);

        var path = _resolver.ResolveAssemblyToPath(assemblyName)
            ?? (assemblyName.Name is { } simple && File.Exists(Path.Combine(_folder, simple + ".dll")) ? Path.Combine(_folder, simple + ".dll") : null);
        return path is null ? null : LoadFromFileInMemory(path);
    }

    /// <inheritdoc />
    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }

    private bool Owns(AssemblyName name) =>
        name.Name is { } simple && !SharedAssemblies.Contains(simple, StringComparer.OrdinalIgnoreCase) && File.Exists(Path.Combine(_folder, simple + ".dll"));

    // With its symbols when they are there, so the plugin can be debugged.
    private Assembly LoadFromFileInMemory(string path)
    {
        using var assembly = new MemoryStream(File.ReadAllBytes(path));
        var symbols = Path.ChangeExtension(path, ".pdb");
        if (!File.Exists(symbols))
            return LoadFromStream(assembly);
        using var pdb = new MemoryStream(File.ReadAllBytes(symbols));
        return LoadFromStream(assembly, pdb);
    }
}
