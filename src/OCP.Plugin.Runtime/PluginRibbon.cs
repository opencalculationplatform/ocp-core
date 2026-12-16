using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>
/// Where plugins' commands go on the ribbon (API 1.3): on the tab a command names, made for it
/// and shared by every plugin naming it, or on the Plugins tab.
/// </summary>
public static class PluginRibbon
{
    /// <summary>The tab for commands that name none.</summary>
    public const string DefaultTab = "Plugins";

    /// <summary>
    /// The tab a command goes on: the one it names when that is a usable name, else
    /// <see cref="DefaultTab"/>. OCP's own tabs (<paramref name="reserved"/>) are not given to plugins.
    /// </summary>
    public static string TabOf(string? requested, IEnumerable<string> reserved)
    {
        var name = requested?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > PluginCommand.MaxTabLength || name.Any(char.IsControl)
            || reserved.Any(r => string.Equals(r, name, StringComparison.OrdinalIgnoreCase)))
            return DefaultTab;
        return name;
    }

    /// <summary>The tab a plugin's library goes on: that of its first command with a tab of its own, else <see cref="DefaultTab"/>.</summary>
    public static string LibraryTab(IEnumerable<string> tabsOfItsCommands) =>
        tabsOfItsCommands.FirstOrDefault(t => t != DefaultTab) ?? DefaultTab;
}
