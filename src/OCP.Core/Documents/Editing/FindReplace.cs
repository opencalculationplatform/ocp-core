using System.Text;
using OCP.Core.Formatting;

namespace OCP.Core.Documents.Editing;

/// <summary>What Find and replace looks in, and how it matches.</summary>
/// <param name="MatchCase">Text only: "Beam" does not find "beam". Names in formulas always match case.</param>
/// <param name="WholeWords">Text only: "beam" does not find "beams". Names in formulas always match whole.</param>
public sealed record FindOptions(bool InFormulas = true, bool InText = true, bool MatchCase = false, bool WholeWords = false);

/// <summary>
/// Find and replace across a worksheet. In formulas a name is found whole, as it is written in
/// the formula (M_Ed is found as M_{Ed}, and M does not find M_Ed or Mx), so renaming a variable
/// renames every use; in text regions the text is found as typed.
/// </summary>
public static class FindReplace
{
    /// <summary>The regions holding a match, in reading order (top to bottom, then left to right).</summary>
    public static IReadOnlyList<RegionId> Find(WorksheetDocument document, string query, FindOptions options) =>
        Searched(document, options).Where(r => Count(r, query, options) > 0).Select(r => r.Id).ToList();

    /// <summary>The number of matches in a region.</summary>
    public static int Count(Region region, string query, FindOptions options) =>
        string.IsNullOrEmpty(query) ? 0 : Matches(region, query, options).Count;

    /// <summary>The region's content with every match replaced, or null when it has none.</summary>
    public static string? Replace(Region region, string query, string replacement, FindOptions options)
    {
        if (string.IsNullOrEmpty(query))
            return null;
        var matches = Matches(region, query, options);
        if (matches.Count == 0)
            return null;
        var with = region.Kind == RegionKind.Math ? NameLatex(replacement) : replacement;
        var result = new StringBuilder(region.Content);
        foreach (var (start, length) in matches.OrderByDescending(m => m.Start))
            result.Remove(start, length).Insert(start, with);
        return result.ToString();
    }

    private static IEnumerable<Region> Searched(WorksheetDocument document, FindOptions options) =>
        document.Regions
            .Where(r => r.Kind == RegionKind.Math && options.InFormulas || r.Kind == RegionKind.Text && options.InText)
            .OrderBy(r => r.Y).ThenBy(r => r.X);

    private static List<(int Start, int Length)> Matches(Region region, string query, FindOptions options) => region.Kind switch
    {
        RegionKind.Math when options.InFormulas => NameMatches(region.Content, NameLatex(query)),
        RegionKind.Text when options.InText => TextMatches(region.Content, query, options),
        _ => [],
    };

    // A name as the formula editor writes it: σ_Ed as \sigma_{Ed} (no space after a command
    // unless a letter follows).
    private static string NameLatex(string name) =>
        System.Text.RegularExpressions.Regex.Replace(Names.Latex(name.Trim()), @"(\\[A-Za-z]+) (?![A-Za-z])", "$1");

    // A name in a formula's LaTeX: not inside a longer name or a command (\sigma in \sigmax,
    // M in M_{Ed}, Mx or \mathrm{M}… is not the name M).
    private static List<(int Start, int Length)> NameMatches(string latex, string name)
    {
        var found = new List<(int, int)>();
        if (name.Length == 0)
            return found;
        for (var at = latex.IndexOf(name, StringComparison.Ordinal); at >= 0; at = latex.IndexOf(name, at + name.Length, StringComparison.Ordinal))
        {
            var before = at > 0 ? latex[at - 1] : ' ';
            var after = at + name.Length < latex.Length ? latex[at + name.Length] : ' ';
            var startsWord = !char.IsLetter(before) && before != '\\' && before != '_' && !(char.IsLetter(name[0]) && char.IsDigit(before) && Command(latex, at));
            var endsWord = !char.IsLetterOrDigit(after) && after != '_' && after != '\'' && !(after == '{' && name[^1] == '_');
            if (startsWord && endsWord)
                found.Add((at, name.Length));
        }
        return found;
    }

    // Whether the letters at i continue a \command (a digit before them is a number, as 5kN).
    private static bool Command(string latex, int i)
    {
        var start = i;
        while (start > 0 && char.IsLetter(latex[start - 1]))
            start--;
        return start > 0 && latex[start - 1] == '\\';
    }

    private static List<(int Start, int Length)> TextMatches(string text, string query, FindOptions options)
    {
        var found = new List<(int, int)>();
        var comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (var at = text.IndexOf(query, comparison); at >= 0; at = text.IndexOf(query, at + query.Length, comparison))
        {
            if (options.WholeWords && (at > 0 && char.IsLetterOrDigit(text[at - 1]) || at + query.Length < text.Length && char.IsLetterOrDigit(text[at + query.Length])))
                continue;
            found.Add((at, query.Length));
        }
        return found;
    }
}
