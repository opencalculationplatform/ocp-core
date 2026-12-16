using System.Text.Json;
using System.Text.RegularExpressions;
using OCP.Core.Documents;

namespace OCP.Core.Persistence;

/// <param name="Key">Identifies the editing session that wrote the copy.</param>
/// <param name="OriginalPath">The file the worksheet was opened from or last saved to, or null if never saved.</param>
public sealed record RecoveryEntry(string Key, string? OriginalPath, DateTimeOffset SavedAt, string FilePath);

/// <summary>
/// Autosaved copies of unsaved worksheets, kept apart from the user's own files so that
/// autosave never overwrites them. Each editing session writes under its own key; copies
/// left behind after a crash are offered for recovery at the next start.
/// </summary>
public sealed partial class RecoveryStore(string directory)
{
    public string Directory { get; } = directory;

    public void Save(string key, WorksheetDocument document, string? originalPath)
    {
        CheckKey(key);
        System.IO.Directory.CreateDirectory(Directory);
        WorksheetFile.SaveToFile(document, WorksheetPath(key));
        var info = new InfoDto(originalPath, DateTimeOffset.Now);
        File.WriteAllText(InfoPath(key), JsonSerializer.Serialize(info));
    }

    /// <summary>Copies left by sessions, newest first. Damaged or incomplete copies are skipped.</summary>
    public IReadOnlyList<RecoveryEntry> List()
    {
        if (!System.IO.Directory.Exists(Directory))
            return [];

        var entries = new List<RecoveryEntry>();
        // Copies autosaved before OCP was named have the legacy extension.
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.*").Where(WorksheetFile.IsWorksheetPath))
        {
            var key = Path.GetFileNameWithoutExtension(file);
            if (!KeyPattern().IsMatch(key) || !File.Exists(InfoPath(key)))
                continue;
            try
            {
                var info = JsonSerializer.Deserialize<InfoDto>(File.ReadAllText(InfoPath(key)));
                if (info is not null)
                    entries.Add(new RecoveryEntry(key, info.OriginalPath, info.SavedAt, file));
            }
            catch (Exception e) when (e is JsonException or IOException)
            {
                // Skip it; it can still be found in the folder by hand.
            }
        }
        return entries.OrderByDescending(e => e.SavedAt).ToList();
    }

    public void Delete(string key)
    {
        CheckKey(key);
        File.Delete(WorksheetPath(key));
        File.Delete(Path.Combine(Directory, key + WorksheetFile.LegacyExtension));
        File.Delete(InfoPath(key));
    }

    private string WorksheetPath(string key) => Path.Combine(Directory, key + WorksheetFile.Extension);

    private string InfoPath(string key) => Path.Combine(Directory, key + ".json");

    // Keys become file names, so only letters, digits and '-' are allowed.
    private static void CheckKey(string key)
    {
        if (!KeyPattern().IsMatch(key))
            throw new ArgumentException($"Invalid recovery key '{key}'.", nameof(key));
    }

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$")]
    private static partial Regex KeyPattern();

    private sealed record InfoDto(string? OriginalPath, DateTimeOffset SavedAt);
}
