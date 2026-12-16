using OCP.Core.Persistence;

namespace OCP.Core.Documents;

/// <summary>What a region's link leads to.</summary>
public enum LinkKind
{
    /// <summary>An http or https address, opened in the browser.</summary>
    Web,

    /// <summary>A worksheet (OCP or Mathcad), opened in OCP.</summary>
    Worksheet,

    /// <summary>A document (PDF, Word, Excel, a picture, text), opened in its own program.</summary>
    Document,

    /// <summary>#Heading: a heading of this worksheet, scrolled to.</summary>
    Heading,

    /// <summary>Not followed: a kind of file that could run code, or a malformed link.</summary>
    Refused,
}

/// <summary>
/// A region's hyperlink (Insert › Hyperlink), as Mathcad's: followed with Ctrl+click. Only what
/// cannot run code is followed: web pages, worksheets, documents and headings; a program, a
/// script or a link of another kind is refused, whoever wrote the worksheet.
/// </summary>
public static class Hyperlinks
{
    public const int MaxLength = 2048;

    private static readonly HashSet<string> Worksheets = new(StringComparer.OrdinalIgnoreCase) { WorksheetFile.Extension, WorksheetFile.LegacyExtension, ".mcdx" };

    private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".doc", ".xlsx", ".xls", ".csv", ".txt", ".md", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".svg", ".dwg", ".dxf",
    };

    /// <summary>What the link leads to; a file is resolved from the worksheet's folder when relative.</summary>
    /// <param name="folder">The worksheet's folder, or null when it is not saved (a relative file is then refused).</param>
    public static (LinkKind Kind, string Target) Resolve(string link, string? folder)
    {
        var text = link.Trim();
        if (text.Length == 0 || text.Length > MaxLength || text.Any(char.IsControl))
            return (LinkKind.Refused, text);
        if (text.StartsWith('#'))
            return text.Length > 1 ? (LinkKind.Heading, text[1..].Trim()) : (LinkKind.Refused, text);
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return (LinkKind.Web, uri.AbsoluteUri);
        if (Uri.TryCreate(text, UriKind.Absolute, out var other) && !other.IsFile)
            return (LinkKind.Refused, text);   // mailto:, ftp:, javascript:…

        string path;
        try
        {
            if (Path.IsPathRooted(text))
                path = Path.GetFullPath(text);
            else if (folder is not null)
                path = Path.GetFullPath(Path.Combine(folder, text));
            else
                return (LinkKind.Refused, text);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (LinkKind.Refused, text);
        }
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return (LinkKind.Refused, path);   // a network share, as data files refuse them
        var extension = Path.GetExtension(path);
        return Worksheets.Contains(extension) ? (LinkKind.Worksheet, path)
            : Documents.Contains(extension) ? (LinkKind.Document, path)
            : (LinkKind.Refused, path);
    }
}
