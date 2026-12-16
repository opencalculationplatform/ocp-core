using OCP.Core.Units;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.SDK.Testing;

/// <summary>
/// Settings for tests: the defaults a settings provider declares, with any values changed.
/// </summary>
public sealed class TestSettings : IPluginSettings
{
    private readonly Dictionary<string, string> _defaults;
    private readonly Dictionary<string, string> _values;

    /// <param name="provider">The plugin's settings, or null for none.</param>
    /// <param name="values">Values that differ from the defaults.</param>
    public TestSettings(IPluginSettingsProvider? provider = null, params (string Key, string Value)[] values)
    {
        _defaults = (provider?.GetSettings() ?? []).ToDictionary(d => d.Key, d => d.DefaultValue, StringComparer.Ordinal);
        _values = new Dictionary<string, string>(_defaults, StringComparer.Ordinal);
        foreach (var (key, value) in values)
            _values[key] = _defaults.ContainsKey(key) ? value : throw new KeyNotFoundException($"The provider declares no setting \"{key}\".");
    }

    /// <inheritdoc />
    public string Get(string key) => _values.TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"No setting \"{key}\".");

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> Values => _values;

    /// <inheritdoc />
    public bool IsChanged(string key) => _values[key] != _defaults[key];
}

/// <summary>Component input for tests: each parameter at its default, with the values given.</summary>
public static class TestInput
{
    /// <summary>
    /// The input of <paramref name="descriptor"/>: choices and flags at their defaults unless
    /// given, quantities as given (OCP evaluates their expressions; tests give the values).
    /// </summary>
    /// <param name="descriptor">The component's descriptor.</param>
    /// <param name="settings">The plugin's settings provider, or null.</param>
    /// <param name="quantities">Quantity and number parameters, in SI units.</param>
    public static ComponentInput For(ComponentDescriptor descriptor, IPluginSettingsProvider? settings, params (string Key, Quantity Value)[] quantities) =>
        For(descriptor, new TestSettings(settings), quantities, []);

    /// <summary>The input of <paramref name="descriptor"/> with quantities and choices given.</summary>
    public static ComponentInput For(ComponentDescriptor descriptor, IPluginSettings settings, IEnumerable<(string Key, Quantity Value)> quantities, IEnumerable<(string Key, string Value)> choices)
    {
        var choiceValues = descriptor.Parameters
            .Where(p => p.Kind is ParameterKind.Choice or ParameterKind.Flag)
            .ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
        foreach (var (key, value) in choices)
            choiceValues[key] = choiceValues.ContainsKey(key) ? value : throw new KeyNotFoundException($"The component has no choice \"{key}\".");
        var quantityValues = new Dictionary<string, Quantity>(StringComparer.Ordinal);
        foreach (var (key, value) in quantities)
            quantityValues[key] = descriptor.Parameters.Any(p => p.Key == key) ? value : throw new KeyNotFoundException($"The component has no parameter \"{key}\".");
        return new ComponentInput(quantityValues, choiceValues, settings);
    }
}
