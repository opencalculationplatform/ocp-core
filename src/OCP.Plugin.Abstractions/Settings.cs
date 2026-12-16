using System.Globalization;

namespace OCP.Plugin.Abstractions;

/// <summary>Declares the settings a plugin has; the Plugin Manager shows and edits them.</summary>
public interface IPluginSettingsProvider : IPluginContribution
{
    /// <summary>The settings, in the order shown.</summary>
    IReadOnlyList<PluginSettingDefinition> GetSettings();
}

/// <summary>What kind of value a setting takes.</summary>
public enum SettingKind
{
    /// <summary>Free text.</summary>
    Text,

    /// <summary>A number, within <see cref="PluginSettingDefinition.Minimum"/> and <see cref="PluginSettingDefinition.Maximum"/>.</summary>
    Number,

    /// <summary>One of <see cref="PluginSettingDefinition.Options"/>.</summary>
    Choice,

    /// <summary>Yes or no.</summary>
    Flag,
}

/// <summary>A setting of a plugin.</summary>
/// <param name="Key">Its id, e.g. <c>gammaM0</c>.</param>
/// <param name="Label">What it is, e.g. "γM0, partial factor for cross-section resistance".</param>
/// <param name="Description">What it changes, and where its default comes from.</param>
/// <param name="Kind">What it takes.</param>
/// <param name="DefaultValue">Its value until the user changes it, as text (numbers in invariant culture).</param>
public sealed record PluginSettingDefinition(string Key, string Label, string Description, SettingKind Kind, string DefaultValue)
{
    /// <summary>The values of a <see cref="SettingKind.Choice"/>.</summary>
    public IReadOnlyList<ComponentOption> Options { get; init; } = [];

    /// <summary>The smallest number allowed; null for no limit.</summary>
    public double? Minimum { get; init; }

    /// <summary>The largest number allowed; null for no limit.</summary>
    public double? Maximum { get; init; }

    /// <summary>The problem with <paramref name="value"/> for this setting, or null when it is valid.</summary>
    public string? Validate(string value)
    {
        switch (Kind)
        {
            case SettingKind.Number:
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                    return $"{Label} must be a number.";
                if (number < Minimum || number > Maximum)
                    return $"{Label} must be from {Minimum?.ToString(CultureInfo.InvariantCulture) ?? "−∞"} to {Maximum?.ToString(CultureInfo.InvariantCulture) ?? "∞"}.";
                return null;
            case SettingKind.Choice:
                return Options.Any(o => o.Value == value) ? null : $"{Label} must be one of {string.Join(", ", Options.Select(o => o.Value))}.";
            case SettingKind.Flag:
                return value is "true" or "false" ? null : $"{Label} must be true or false.";
            default:
                return value.Length <= 1000 ? null : $"{Label} is too long.";
        }
    }
}

/// <summary>A plugin's settings as the user set them; unset ones have their default.</summary>
public interface IPluginSettings
{
    /// <summary>A setting's value as text.</summary>
    /// <exception cref="KeyNotFoundException">The plugin declares no such setting.</exception>
    string Get(string key);

    /// <summary>Every setting with its value, e.g. to show which were used in a report.</summary>
    IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>Whether the user changed the setting from its default.</summary>
    bool IsChanged(string key);
}

/// <summary>Typed reading of settings.</summary>
public static class PluginSettingsExtensions
{
    /// <summary>A number setting's value.</summary>
    public static double GetNumber(this IPluginSettings settings, string key) =>
        double.Parse(settings.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>A flag setting's value.</summary>
    public static bool GetFlag(this IPluginSettings settings, string key) => settings.Get(key) == "true";
}
