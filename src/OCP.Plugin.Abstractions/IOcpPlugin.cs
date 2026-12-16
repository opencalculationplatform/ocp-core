namespace OCP.Plugin.Abstractions;

/// <summary>The version of the plugin API this assembly defines.</summary>
/// <remarks>
/// A plugin declares the API version it was built for in its manifest (<c>apiVersion</c>).
/// OCP loads it when the major versions are equal and the plugin's minor version is at most
/// <see cref="Version"/>'s: minor versions only add to the API, major versions may break it.
/// </remarks>
public static class PluginApi
{
    /// <summary>The API version of this build of OCP: 1.3 (1.1 added worksheet generators, 1.2 drawn command icons, 1.3 plugin ribbon tabs, 1.4 sketches in sections, 1.5 charts and diagrams in sections).</summary>
    public static Version Version { get; } = new(1, 5);

    /// <summary>Whether a plugin built for <paramref name="required"/> can run on this API.</summary>
    public static bool Supports(Version required) =>
        required.Major == Version.Major && required.Minor <= Version.Minor;
}

/// <summary>
/// The entry point of a plugin: the type its manifest names in <c>entry.type</c>. OCP creates
/// one instance with its public parameterless constructor, calls <see cref="InitializeAsync"/>
/// once when the plugin is enabled, and <see cref="ShutdownAsync"/> once when it is disabled,
/// uninstalled or OCP closes.
/// </summary>
/// <remarks>
/// A plugin contributes by calling <see cref="IPluginContext.Register"/> during
/// <see cref="InitializeAsync"/>. What it registered is withdrawn by OCP when it shuts down;
/// it does not need to unregister.
/// </remarks>
public interface IOcpPlugin
{
    /// <summary>Starts the plugin and registers what it contributes.</summary>
    /// <param name="context">The plugin's view of OCP. Valid until <see cref="ShutdownAsync"/> returns.</param>
    /// <param name="cancellationToken">Cancelled when OCP gives up waiting (startup takes too long or OCP closes).</param>
    ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken);

    /// <summary>Releases what the plugin holds. Called once, after a successful <see cref="InitializeAsync"/>.</summary>
    /// <param name="cancellationToken">Cancelled when OCP gives up waiting.</param>
    ValueTask ShutdownAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Something a plugin adds to OCP, registered with <see cref="IPluginContext.Register"/>.
/// OCP understands the provider interfaces of this assembly that derive from it:
/// <see cref="ICalculationFunctionProvider"/>, <see cref="IUnitProvider"/>,
/// <see cref="IWorksheetGeneratorProvider"/>, <see cref="IWorksheetComponentProvider"/>, <see cref="ICommandProvider"/>,
/// <see cref="ITemplateProvider"/> and <see cref="IPluginSettingsProvider"/>.
/// A contribution may implement several of them.
/// </summary>
public interface IPluginContribution;

/// <summary>What OCP offers a plugin while it runs.</summary>
public interface IPluginContext
{
    /// <summary>The plugin's manifest, as validated by OCP.</summary>
    PluginManifest Manifest { get; }

    /// <summary>The version of OCP the plugin runs in.</summary>
    Version HostVersion { get; }

    /// <summary>A structured log for the plugin, shown in the Plugin Manager and written to OCP's log.</summary>
    IPluginLogger Logger { get; }

    /// <summary>The plugin's settings, as the user set them in the Plugin Manager.</summary>
    IPluginSettings Settings { get; }

    /// <summary>A folder only this plugin writes to, for caches or data it downloads with permission. Created on first use.</summary>
    string DataDirectory { get; }

    /// <summary>Adds a contribution. Allowed during <see cref="IOcpPlugin.InitializeAsync"/> only.</summary>
    /// <exception cref="InvalidOperationException">Called after initialization, or the contribution implements no known provider interface.</exception>
    void Register(IPluginContribution contribution);
}
