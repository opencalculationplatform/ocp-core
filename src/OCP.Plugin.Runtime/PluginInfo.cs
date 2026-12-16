using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>Where a plugin comes from.</summary>
public enum PluginSource
{
    /// <summary>Shipped with OCP, in its <c>plugins</c> folder. It can be disabled, not uninstalled.</summary>
    Bundled,

    /// <summary>Installed by the user from a package.</summary>
    Installed,
}

/// <summary>Where a plugin stands.</summary>
public enum PluginStatus
{
    /// <summary>Loaded and running.</summary>
    Active,

    /// <summary>Disabled by the user.</summary>
    Disabled,

    /// <summary>Its manifest is missing or invalid.</summary>
    Invalid,

    /// <summary>Built for a plugin API this OCP does not support.</summary>
    Incompatible,

    /// <summary>A plugin it depends on is missing, disabled, failed, or of a version it does not accept.</summary>
    MissingDependency,

    /// <summary>Refused by the load policy, e.g. a licence it needs is missing.</summary>
    Refused,

    /// <summary>Its code failed to load or start.</summary>
    Failed,

    /// <summary>Another copy with the same id and a later version is used instead.</summary>
    Superseded,
}

/// <summary>What OCP knows about a plugin, for the Plugin Manager.</summary>
/// <param name="Id">Its id (from the manifest, or the folder's name when the manifest cannot be read).</param>
/// <param name="Folder">The folder it is in.</param>
/// <param name="Source">Where it comes from.</param>
/// <param name="Manifest">Its manifest; null when it is invalid.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Problems">Why it is not active, and anything that went wrong while it ran.</param>
public sealed record PluginInfo(string Id, string Folder, PluginSource Source, PluginManifest? Manifest, PluginStatus Status, IReadOnlyList<string> Problems)
{
    /// <summary>The name shown to users.</summary>
    public string Name => Manifest?.Name ?? Id;

    /// <summary>Whether the user has it enabled (it may still not be active, see <see cref="Status"/>).</summary>
    public bool Enabled { get; init; }

    /// <summary>How many of each kind of thing it contributes while active, e.g. "12 functions, 3 components".</summary>
    public string Contributions { get; init; } = string.Empty;

    /// <summary>Whether its API version is supported by this OCP.</summary>
    public bool IsCompatible => Manifest is { } manifest && PluginApi.Supports(manifest.ApiVersion);
}

/// <summary>
/// Decides whether a plugin may load, beyond its manifest and compatibility. OCP loads every
/// plugin by default; an edition of OCP with licensing replaces this policy to refuse premium
/// or enterprise plugins without a licence.
/// </summary>
public interface IPluginLoadPolicy
{
    /// <summary>Why the plugin may not load; null to let it.</summary>
    string? Refusal(PluginManifest manifest);
}

/// <summary>The default policy: every plugin may load.</summary>
public sealed class AllowAllPlugins : IPluginLoadPolicy
{
    /// <summary>The one instance.</summary>
    public static AllowAllPlugins Instance { get; } = new();

    /// <inheritdoc />
    public string? Refusal(PluginManifest manifest) => null;
}

/// <summary>Where the plugin runtime finds plugins and keeps its files.</summary>
/// <param name="HostVersion">The version of OCP.</param>
public sealed record PluginManagerOptions(Version HostVersion)
{
    /// <summary>The plugins shipped with OCP, one folder each; null for none.</summary>
    public string? BundledFolder { get; init; }

    /// <summary>Where packages are installed, one folder each; null disables installing.</summary>
    public string? InstallFolder { get; init; }

    /// <summary>Where the registry, settings, logs and plugins' data go; null keeps them in memory.</summary>
    public string? DataFolder { get; init; }

    /// <summary>Who may load.</summary>
    public IPluginLoadPolicy Policy { get; init; } = AllowAllPlugins.Instance;

    /// <summary>How long a plugin may take to start or shut down.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
}
