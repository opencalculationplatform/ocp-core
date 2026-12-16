namespace OCP.Core.Documents;

/// <summary>
/// A section a plugin wrote: which plugin and generator, and a signature of the input values it
/// last wrote for. When the inputs' values no longer match it, OCP asks the plugin again and
/// replaces what it wrote; without the plugin, the section stays as it is: ordinary content.
/// </summary>
/// <param name="Plugin">The plugin's id.</param>
/// <param name="Type">The generator's type id.</param>
/// <param name="TypeVersion">The version of the generator's inputs.</param>
/// <param name="Signature">The input values (and plugin state) last written for; empty before the first time.</param>
public sealed record GeneratorData(string Plugin, string Type, int TypeVersion, string Signature)
{
    /// <summary>The version of the plugin that last wrote it, for information.</summary>
    public string? PluginVersion { get; init; }

    /// <summary>The problem with this data, or null when it is valid.</summary>
    public string? Validate()
    {
        if (!ComponentData.PluginId().IsMatch(Plugin ?? string.Empty))
            return $"\"{Plugin}\" is not a valid plugin id.";
        if (!ComponentData.TypeId().IsMatch(Type ?? string.Empty))
            return $"\"{Type}\" is not a valid generator type.";
        if (TypeVersion is < 1 or > 10_000 || Signature is null || Signature.Length > 100_000 || PluginVersion is { Length: > 64 })
            return "The generator data is out of range.";
        return null;
    }
}

/// <summary>A region a plugin wrote into a section.</summary>
/// <param name="Section">The section (a region with <see cref="Region.Generator"/>).</param>
/// <param name="Input">The input's key when the region is one of the inputs the user edits; null for what the plugin wrote from them.</param>
public sealed record GeneratedTag(RegionId Section, string? Input = null)
{
    /// <summary>Whether the region is an input (kept when the section is written again).</summary>
    public bool IsInput => Input is not null;
}
