using System.Text.Json;

namespace OCP.Core.Persistence;

/// <summary>
/// The worksheets opened or saved most recently, newest first, kept in a small JSON
/// settings file (e.g. %LOCALAPPDATA%\EngCal\settings.json). Only paths are stored, never
/// worksheet content. A damaged or missing settings file means an empty list, and files
/// that no longer exist are left out when the list is read.
/// </summary>
public sealed class RecentFiles(string settingsPath)
{
    public const int MaxEntries = 10;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The recent worksheets that still exist, newest first.</summary>
    public IReadOnlyList<string> List() => Read().Where(File.Exists).ToList();

    /// <summary>Puts a worksheet at the top of the list.</summary>
    public void Add(string path)
    {
        var full = Path.GetFullPath(path);
        var entries = Read().Where(p => !string.Equals(p, full, StringComparison.OrdinalIgnoreCase)).Prepend(full).Take(MaxEntries).ToList();
        Write(entries);
    }

    /// <summary>Takes a worksheet off the list, e.g. one that could not be opened.</summary>
    public void Remove(string path)
    {
        var full = Path.GetFullPath(path);
        Write(Read().Where(p => !string.Equals(p, full, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    private List<string> Read()
    {
        try
        {
            if (!File.Exists(settingsPath))
                return [];
            var settings = JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(settingsPath), Json);
            return (settings?.RecentFiles ?? [])
                .OfType<string>()
                .Where(p => p.Trim().Length > 0 && Path.IsPathFullyQualified(p) && WorksheetFile.IsWorksheetPath(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxEntries)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void Write(List<string> entries)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!);
            var temporary = settingsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new SettingsDto(entries.Cast<string?>().ToList()), Json));
            File.Move(temporary, settingsPath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The list is a convenience: failing to update it must not stop opening or saving.
        }
    }

    private sealed record SettingsDto(List<string?>? RecentFiles);
}
