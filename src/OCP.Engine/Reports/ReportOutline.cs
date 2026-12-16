using System.Text.RegularExpressions;
using OCP.Core.Documents;

namespace OCP.Engine.Reports;

/// <summary>A heading in a report's table of contents.</summary>
/// <param name="Number">"2.1" when headings are numbered; null otherwise.</param>
/// <param name="Anchor">The heading's id in the report, which the contents link to.</param>
public sealed record ContentsEntry(int Level, string? Number, string Title, string Anchor);

/// <summary>
/// A report's outline, from its Heading 1 and Heading 2 texts: numbers (1, 1.1, 2…) when asked,
/// a table of contents when asked, and cross-references: [[Loads]] in a text becomes
/// "section 2.1" (or “Loads” without numbers) wherever the heading Loads is.
/// </summary>
public static partial class ReportOutline
{
    [GeneratedRegex(@"\[\[([^\[\]\r\n]{1,200})\]\]")]
    private static partial Regex Reference();

    public static Report Apply(Report report, bool contents, bool numberHeadings)
    {
        var entries = new List<ContentsEntry>();
        var byTitle = new Dictionary<string, ContentsEntry>(StringComparer.OrdinalIgnoreCase);
        int first = 0, second = 0;

        ReportItem Heading(ReportItem item)
        {
            var level = item.Format.Style switch { TextStyle.Heading1 => 1, TextStyle.Heading2 => 2, _ => 0 };
            var title = item.Content.Split('\n')[0].Trim();
            if (item.Kind != RegionKind.Text || level == 0 || title.Length == 0)
                return item;
            if (level == 1)
            {
                first++;
                second = 0;
            }
            else
                second++;
            var number = level == 1 ? $"{first}" : first > 0 ? $"{first}.{second}" : $"{second}";
            var entry = new ContentsEntry(level, numberHeadings ? number : null, title, $"heading-{entries.Count + 1}");
            entries.Add(entry);
            byTitle.TryAdd(title, entry);
            return item with { Anchor = entry.Anchor, Content = numberHeadings ? $"{number}  {item.Content}" : item.Content };
        }

        var rows = report.Rows.Select(row => row with { Items = row.Items.Select(Heading).ToList() }).ToList();

        // Cross-references, now every heading is known (a reference may come before its heading).
        string Resolve(Match m) => byTitle.TryGetValue(m.Groups[1].Value.Trim(), out var heading)
            ? heading.Number is { } number ? $"section {number}" : $"“{heading.Title}”"
            : m.Value;
        rows = rows.Select(row => row with
        {
            Items = row.Items.Select(item => item.Kind == RegionKind.Text && item.Anchor is null && item.Content.Contains("[[")
                ? item with { Content = Reference().Replace(item.Content, Resolve) }
                : item).ToList(),
        }).ToList();

        return report with { Rows = rows, Contents = contents && entries.Count > 0 ? entries : null };
    }
}
