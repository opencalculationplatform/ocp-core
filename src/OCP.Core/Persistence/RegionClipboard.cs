using OCP.Core.Documents;

namespace OCP.Core.Persistence;

/// <summary>
/// Regions as they go on the clipboard: a worksheet file holding only them, so pictures,
/// plots, tables and Excel sheets are copied whole, and another EngCal window can paste them.
/// </summary>
public static class RegionClipboard
{
    /// <summary>The clipboard format's name.</summary>
    public const string Format = "OCP.Regions";

    public static byte[] Write(IEnumerable<Region> regions)
    {
        using var memory = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument(regions), memory);
        return memory.ToArray();
    }

    /// <summary>The regions, in reading order.</summary>
    /// <exception cref="WorksheetFileException">The bytes are not regions EngCal can read.</exception>
    public static IReadOnlyList<Region> Read(byte[] bytes)
    {
        using var memory = new MemoryStream(bytes, writable: false);
        return WorksheetFile.Load(memory).Document.InEvaluationOrder().ToList();
    }

    /// <summary>What other programs get: each formula's or text's content, one per line.</summary>
    public static string Text(IEnumerable<Region> regions) =>
        string.Join(Environment.NewLine, regions
            .Where(r => r.Kind is RegionKind.Math or RegionKind.Text && !string.IsNullOrWhiteSpace(r.Content))
            .OrderBy(r => r.Y).ThenBy(r => r.X)
            .Select(r => r.Content));
}
