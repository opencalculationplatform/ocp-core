using System.Text.Json;

namespace OCP.Core.Persistence;

/// <summary>What the window shows, remembered between sessions.</summary>
/// <param name="ShowProblems">The panel beside the worksheet (problems and functions).</param>
/// <param name="ShowWarnings">Warnings on the worksheet page. Errors always show.</param>
/// <param name="FormulaFont">The font of formulas, one of RegionFormat.FontFamilies; null for the math font.</param>
/// <param name="FormulaSize">The size of formulas in points, as Mathcad's default.</param>
/// <param name="FormulaShortcuts">Whether a shortcut typed in a formula, such as "alpha" or "&lt;=", writes its symbol.</param>
/// <param name="ReportHeader">Whether exported reports open with the title, title block and summary.</param>
/// <param name="ReportContents">Whether exported reports have a table of contents of their headings.</param>
/// <param name="NumberHeadings">Whether exported reports number their headings (1, 1.1…), which [[Heading]] references then give.</param>
/// <param name="ShowGrid">The grid on the worksheet's paper, which regions snap to; off, the paper is plain (regions still snap).</param>
/// <param name="SuggestNames">Whether a list offers the names that start as the one being typed in a formula.</param>
/// <param name="DarkWorksheet">The worksheet in dark colours on screen; reports, PDFs and print stay white.</param>
/// <param name="ShortcutChanges">The user's changes to the formula editor's shortcuts: what a typed text writes, or null to remove one the editor has. Null for none.</param>
public sealed record ViewSettings(
    bool ShowProblems = true,
    bool ShowWarnings = true,
    string? FormulaFont = null,
    double FormulaSize = ViewSettings.DefaultFormulaSize,
    bool FormulaShortcuts = true,
    IReadOnlyDictionary<string, string?>? ShortcutChanges = null,
    bool ReportHeader = true,
    bool ReportContents = false,
    bool NumberHeadings = false,
    bool ShowGrid = true,
    bool SuggestNames = true,
    bool DarkWorksheet = false)
{
    public const double DefaultFormulaSize = 11;
    public const int MaxShortcuts = 2000;
    public const int MaxShortcutLength = 40;
    public const int MaxShortcutLatexLength = 500;

    /// <summary>
    /// The shortcut changes that may reach the page: a typed text of 1 to 40 characters with no
    /// space or control character, writing at most 500 characters. Others are left out.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> CheckedShortcuts(IReadOnlyDictionary<string, string?>? changes)
    {
        var kept = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (typed, latex) in changes ?? new Dictionary<string, string?>())
        {
            if (kept.Count >= MaxShortcuts)
                break;
            if (typed is not { Length: > 0 and <= MaxShortcutLength } || typed.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
                continue;
            if (latex is { Length: > MaxShortcutLatexLength } || (latex?.Any(char.IsControl) ?? false))
                continue;
            kept[typed] = latex;
        }
        return kept;
    }
}

/// <summary>
/// Keeps <see cref="ViewSettings"/> in a small JSON file. A damaged or missing file means the
/// defaults, and failing to write one must not get in the way of the work.
/// </summary>
public sealed class ViewSettingsFile(string path)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public ViewSettings Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<ViewSettings>(File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(ViewSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(settings, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A convenience, like the recent-files list.
        }
    }
}
