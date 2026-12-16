using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OCP.Core.Persistence;

/// <summary>What the directory holds: a worksheet component (.ocpc) or a table (.csv).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DirectoryKind>))]
public enum DirectoryKind
{
    Component,
    Table,
}

/// <summary>
/// One thing in OCP's directory, as its index lists it: what it is, who shared it, and its file,
/// with the file's size and SHA-256 so a download can be checked before it is used.
/// </summary>
/// <param name="Id">The component's id, or the table's name.</param>
/// <param name="File">Its path in the directory, e.g. components/footing.ocpc.</param>
public sealed record DirectoryItem(
    DirectoryKind Kind,
    string Id,
    string Title,
    string Category,
    string Description,
    int Version,
    string Author,
    string File,
    long Size,
    string Sha256,
    string? Published = null);

/// <summary>
/// The directory's index (index.json): everything shared, each with its file. The directory is a
/// public repository; its index is rebuilt from the files whenever a contribution is merged.
/// </summary>
public static partial class DirectoryIndex
{
    public const string FileName = "index.json";

    /// <summary>The largest file the directory hands out.</summary>
    public const long MaxFileBytes = 16 * 1024 * 1024;

    private const int MaxIndexBytes = 8 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record IndexFile(int Version, IReadOnlyList<DirectoryItem> Items);

    [GeneratedRegex(@"^(components|tables)/[A-Za-z0-9][A-Za-z0-9_\-]{0,80}\.(ocpc|csv)$")]
    private static partial Regex SafePath();

    [GeneratedRegex(@"^[0-9a-f]{64}$")]
    private static partial Regex Hash();

    /// <summary>The items of an index; those that are not well formed (a path outside the directory, no hash…) are left out.</summary>
    /// <exception cref="WorksheetFileException">It is not an index.</exception>
    public static IReadOnlyList<DirectoryItem> Read(string json)
    {
        if (json.Length > MaxIndexBytes)
            throw new WorksheetFileException("The directory's index is too large.");
        IndexFile? index;
        try
        {
            index = JsonSerializer.Deserialize<IndexFile>(json, Json);
        }
        catch (JsonException e)
        {
            throw new WorksheetFileException($"The directory's index cannot be read: {e.Message}");
        }
        if (index?.Items is null)
            throw new WorksheetFileException("The directory's index lists nothing.");
        return index.Items.Where(IsWellFormed).ToList();
    }

    public static string Write(IEnumerable<DirectoryItem> items) => JsonSerializer.Serialize(new IndexFile(1, items.ToList()), Json);

    /// <summary>Whether an item can be offered: its file is a component or table inside the directory, of a sane size, with its hash.</summary>
    public static bool IsWellFormed(DirectoryItem item) =>
        item is { Id.Length: > 0, Title.Length: > 0, File: not null, Sha256: not null }
        && SafePath().IsMatch(item.File)
        && item.File.EndsWith(item.Kind == DirectoryKind.Component ? ".ocpc" : ".csv", StringComparison.Ordinal)
        && item.Size is > 0 and <= MaxFileBytes
        && Hash().IsMatch(item.Sha256);

    /// <summary>A file's SHA-256, as the index writes it.</summary>
    public static string Sha256Of(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>The words someone searched for are all in the item's title, category, description, id or author.</summary>
    public static bool Matches(DirectoryItem item, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;
        var text = $"{item.Title} {item.Category} {item.Description} {item.Id} {item.Author}";
        return search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>What a contribution says about itself (components/x.json beside components/x.ocpc); the index is built from these.</summary>
public sealed record DirectorySubmission(DirectoryKind Kind, string Id, string Title, string Category, string Description, int Version, string Author, string Published);
