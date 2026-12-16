namespace OCP.Plugin.Abstractions;

/// <summary>
/// The contents of a plugin's <c>plugin.json</c>, as validated by OCP. The format is described
/// in docs/Plugins/Manifest.md and by docs/Plugins/plugin-manifest.schema.json.
/// </summary>
/// <param name="ManifestVersion">The version of the manifest format: 1.</param>
/// <param name="Id">The unique id, lower case, e.g. <c>ocp.structural-engineering</c> or <c>com.example.hvac</c>.</param>
/// <param name="Name">The name shown to users.</param>
/// <param name="Version">The plugin's version, a semantic version such as 1.2.0.</param>
/// <param name="Description">One or two sentences on what it does.</param>
/// <param name="Publisher">Who makes it.</param>
/// <param name="ApiVersion">The plugin API version it was built for, see <see cref="PluginApi"/>.</param>
/// <param name="Entry">The assembly and type OCP starts.</param>
/// <param name="Dependencies">Plugins that must be enabled before this one.</param>
/// <param name="Permissions">What the plugin says it needs, see <see cref="PluginPermissions"/>.</param>
public sealed record PluginManifest(
    int ManifestVersion,
    string Id,
    string Name,
    string Version,
    string Description,
    PluginPublisher Publisher,
    Version ApiVersion,
    PluginEntryPoint Entry,
    IReadOnlyList<PluginDependency> Dependencies,
    IReadOnlyList<string> Permissions)
{
    /// <summary>The licence, as an SPDX expression such as MIT; null if not stated.</summary>
    public string? License { get; init; }

    /// <summary>A web page about the plugin; null if none.</summary>
    public string? Homepage { get; init; }

    /// <summary>Subjects it belongs to, e.g. "Structural Engineering", for browsing.</summary>
    public IReadOnlyList<string> Categories { get; init; } = [];

    /// <summary>
    /// How it is distributed: <c>community</c> (the default), <c>premium</c> or <c>enterprise</c>.
    /// OCP itself loads every edition; a licensing module can refuse editions it does not cover.
    /// </summary>
    public string Edition { get; init; } = PluginEditions.Community;
}

/// <summary>Who makes a plugin.</summary>
/// <param name="Name">A person or organisation.</param>
/// <param name="Url">Their web page; null if none.</param>
public sealed record PluginPublisher(string Name, string? Url = null);

/// <summary>Where a plugin's code starts.</summary>
/// <param name="Assembly">The file name of the assembly in the plugin's folder, e.g. <c>Contoso.Hvac.dll</c>.</param>
/// <param name="Type">The full name of the type that implements <see cref="IOcpPlugin"/>.</param>
public sealed record PluginEntryPoint(string Assembly, string Type);

/// <summary>Another plugin this one needs.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Version">The versions accepted: <c>1.2.0</c> (exactly), <c>&gt;=1.2.0</c>, or <c>^1.2.0</c> (1.2.0 up to, not including, 2.0.0).</param>
public sealed record PluginDependency(string Id, string Version);

/// <summary>The editions a plugin can declare.</summary>
public static class PluginEditions
{
    /// <summary>Free and open: the default.</summary>
    public const string Community = "community";

    /// <summary>Sold to individuals; needs a licence once licensing exists.</summary>
    public const string Premium = "premium";

    /// <summary>Sold to organisations; needs a licence once licensing exists.</summary>
    public const string Enterprise = "enterprise";

    /// <summary>Every edition a manifest may declare.</summary>
    public static IReadOnlyList<string> All { get; } = [Community, Premium, Enterprise];
}

/// <summary>
/// The permissions a plugin can declare. OCP shows them before installing and in the Plugin
/// Manager. A plugin loaded into OCP's process is not sandboxed: the declaration informs the
/// user, it does not stop code from doing more. See docs/Plugins/Security.md.
/// </summary>
public static class PluginPermissions
{
    /// <summary>Reads files the user chooses or the plugin's own data folder.</summary>
    public const string FileSystemRead = "filesystem.read";

    /// <summary>Writes files outside the plugin's own data folder.</summary>
    public const string FileSystemWrite = "filesystem.write";

    /// <summary>Connects to the network.</summary>
    public const string Network = "network";

    /// <summary>Starts other programs.</summary>
    public const string Process = "process";

    /// <summary>Every permission a manifest may declare.</summary>
    public static IReadOnlyList<string> All { get; } = [FileSystemRead, FileSystemWrite, Network, Process];

    /// <summary>What a permission means, for the user.</summary>
    public static string Describe(string permission) => permission switch
    {
        FileSystemRead => "Read files",
        FileSystemWrite => "Write files outside its own folder",
        Network => "Connect to the internet or network",
        Process => "Start other programs",
        _ => permission,
    };
}
