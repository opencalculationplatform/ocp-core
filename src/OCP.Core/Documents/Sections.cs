namespace OCP.Core.Documents;

/// <summary>
/// What sections hold. A section covers the regions below its bar, down to its height: they
/// are not kept in it, so a region belongs to it by where it stands. Collapsing hides them and
/// nothing else: they keep their places, and are calculated as ever.
/// </summary>
public static class Sections
{
    /// <summary>The height of a section's bar, which a collapsed section is reduced to.</summary>
    public const double BarHeight = 24;

    /// <summary>Whether a region is inside a protected section (or is one), so it may not be changed.</summary>
    public static bool IsProtected(WorksheetDocument document, Region region) =>
        region is { Kind: RegionKind.Section, Locked: true }
        || document.Regions.Any(s => s is { Kind: RegionKind.Section, Locked: true } && s.Id != region.Id && Covers(s, region.Y));

    /// <summary>Whether a region at this height stands in this section.</summary>
    public static bool Covers(Region section, double y) =>
        section is { Kind: RegionKind.Section, Height: { } height } && y > section.Y && y < section.Y + height;

    /// <summary>
    /// What disabling these selected regions acts on: those that are calculated, all that is
    /// in a selected section, and every column of a selected input table.
    /// </summary>
    public static IReadOnlyList<Region> ToDisable(WorksheetDocument document, IReadOnlyList<Region> selected)
    {
        var chosen = selected.Select(r => r.Id).ToHashSet();
        var sections = selected.Where(r => r.Kind == RegionKind.Section).ToList();
        var tables = selected.Select(r => r.Input?.Table).OfType<string>().ToHashSet();
        return document.Regions.Where(r => r.CanBeDisabled
            && (chosen.Contains(r.Id) || sections.Any(s => Covers(s, r.Y)) || (r.Input is { } column && tables.Contains(column.Table)))).ToList();
    }

    /// <summary>Tells whether a region at a height is hidden by a collapsed section.</summary>
    public static Func<double, bool> HiddenIn(WorksheetDocument document)
    {
        var collapsed = document.Regions.Where(r => r is { Kind: RegionKind.Section, Collapsed: true }).ToList();
        return y => collapsed.Any(section => Covers(section, y));
    }
}
