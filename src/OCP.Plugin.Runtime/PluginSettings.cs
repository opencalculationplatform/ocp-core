using System.Text.Json;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>
/// One plugin's settings: what it declares (<see cref="IPluginSettingsProvider"/>) and what the
/// user set, saved as JSON in a file of its own. Values the plugin no longer declares are kept in
/// the file, so a downgrade and upgrade do not lose them.
/// </summary>
public sealed class PluginSettings : IPluginSettings
{
    private readonly string? _file;
    private readonly Dictionary<string, string> _saved;
    private readonly List<PluginSettingDefinition> _definitions = [];
    private readonly Lock _lock = new();

    /// <param name="file">The file to keep the values in; null keeps them in memory only.</param>
    public PluginSettings(string? file)
    {
        _file = file;
        _saved = Load(file);
    }

    /// <summary>Raised after a value changes.</summary>
    public event Action<string>? Changed;

    /// <summary>The settings the plugin declares, in order.</summary>
    public IReadOnlyList<PluginSettingDefinition> Definitions
    {
        get
        {
            lock (_lock)
                return _definitions.ToList();
        }
    }

    /// <summary>Adds the settings a provider declares. A key declared twice keeps its first definition.</summary>
    public void Declare(IEnumerable<PluginSettingDefinition> definitions)
    {
        lock (_lock)
        {
            foreach (var definition in definitions)
                if (_definitions.All(d => d.Key != definition.Key) && definition.Validate(definition.DefaultValue) is null)
                    _definitions.Add(definition);
        }
    }

    /// <summary>Forgets the declarations, when the plugin is shut down. Saved values stay.</summary>
    public void Clear()
    {
        lock (_lock)
            _definitions.Clear();
    }

    /// <inheritdoc />
    public string Get(string key)
    {
        lock (_lock)
        {
            var definition = _definitions.FirstOrDefault(d => d.Key == key) ?? throw new KeyNotFoundException($"The plugin declares no setting \"{key}\".");
            return _saved.TryGetValue(key, out var value) && definition.Validate(value) is null ? value : definition.DefaultValue;
        }
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> Values
    {
        get
        {
            lock (_lock)
                return _definitions.ToDictionary(d => d.Key, d => Get(d.Key), StringComparer.Ordinal);
        }
    }

    /// <inheritdoc />
    public bool IsChanged(string key)
    {
        lock (_lock)
            return _definitions.FirstOrDefault(d => d.Key == key) is { } definition && Get(key) != definition.DefaultValue;
    }

    /// <summary>A text that changes whenever a value does, to know when results must be recalculated.</summary>
    public string Stamp
    {
        get
        {
            lock (_lock)
                return string.Join("|", _definitions.Select(d => $"{d.Key}={Get(d.Key)}"));
        }
    }

    /// <summary>Sets a value, or resets it to its default with null.</summary>
    /// <returns>Null when set, else why the value is not allowed.</returns>
    public string? Set(string key, string? value)
    {
        lock (_lock)
        {
            if (_definitions.FirstOrDefault(d => d.Key == key) is not { } definition)
                return $"There is no setting \"{key}\".";
            if (value is not null && definition.Validate(value) is { } problem)
                return problem;
            if (value is null || value == definition.DefaultValue)
                _saved.Remove(key);
            else
                _saved[key] = value;
            Save();
        }
        Changed?.Invoke(key);
        return null;
    }

    private static Dictionary<string, string> Load(string? file)
    {
        try
        {
            if (file is not null && File.Exists(file) && new FileInfo(file).Length < 256 * 1024)
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) is { } values
                    ? new Dictionary<string, string>(values, StringComparer.Ordinal)
                    : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Damaged settings fall back to the defaults.
        }
        return new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private void Save()
    {
        if (_file is null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_saved, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Kept in memory for this session.
        }
    }
}
