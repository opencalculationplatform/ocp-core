using System.Text.Json;

namespace OCP.Plugin.Runtime;

/// <summary>
/// The local plugin registry: which plugins the user enabled or disabled, and which installed
/// folders wait to be removed (a folder in use when uninstalled is removed at the next start).
/// Kept as JSON; a damaged file is treated as empty, which enables every plugin.
/// </summary>
public sealed class PluginStateStore
{
    private readonly string? _file;
    private StateDto _state;

    /// <param name="file">Where the registry is kept; null keeps it in memory only.</param>
    public PluginStateStore(string? file)
    {
        _file = file;
        _state = Load(file);
    }

    /// <summary>Whether a plugin is enabled. Plugins are enabled until the user disables them.</summary>
    public bool IsEnabled(string id) => !_state.Disabled.Contains(id);

    /// <summary>Records whether a plugin is enabled.</summary>
    public void SetEnabled(string id, bool enabled)
    {
        if (enabled)
            _state.Disabled.Remove(id);
        else if (!_state.Disabled.Contains(id))
            _state.Disabled.Add(id);
        Save();
    }

    /// <summary>Folders to delete at the next start.</summary>
    public IReadOnlyList<string> PendingRemovals => _state.PendingRemovals;

    /// <summary>Records a folder to delete at the next start.</summary>
    public void AddPendingRemoval(string folder)
    {
        if (!_state.PendingRemovals.Contains(folder, StringComparer.OrdinalIgnoreCase))
            _state.PendingRemovals.Add(folder);
        Save();
    }

    /// <summary>Forgets a folder that was deleted.</summary>
    public void RemovePendingRemoval(string folder)
    {
        _state.PendingRemovals.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    private static StateDto Load(string? file)
    {
        try
        {
            if (file is not null && File.Exists(file))
                return JsonSerializer.Deserialize<StateDto>(File.ReadAllText(file)) ?? new StateDto();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Start from an empty registry.
        }
        return new StateDto();
    }

    private void Save()
    {
        if (_file is null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Kept for this session.
        }
    }

    private sealed class StateDto
    {
        public List<string> Disabled { get; set; } = [];
        public List<string> PendingRemovals { get; set; } = [];
    }
}
