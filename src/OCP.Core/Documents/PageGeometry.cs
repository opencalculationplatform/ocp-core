namespace OCP.Core.Documents;

/// <summary>
/// A <see cref="PageSetup"/> in device-independent pixels (1/96 inch), and how region
/// positions fall onto pages.
/// </summary>
/// <remarks>
/// Region positions are measured from the top-left of the content area, as one continuous
/// strip: page 0 holds y from 0 up to <see cref="ContentHeight"/>, page 1 the next
/// <see cref="ContentHeight"/>, and so on. A region belongs to the page its top is on.
/// The worksheet page (wwwroot/worksheet.js) applies the same rules.
/// </remarks>
public sealed record PageGeometry(
    double PageWidth,
    double PageHeight,
    double MarginTop,
    double MarginBottom,
    double MarginLeft,
    double MarginRight)
{
    public const double DipPerMm = 96 / 25.4;

    public static PageGeometry From(PageSetup page) => new(
        page.WidthMm * DipPerMm,
        page.HeightMm * DipPerMm,
        page.MarginTopMm * DipPerMm,
        page.MarginBottomMm * DipPerMm,
        page.MarginLeftMm * DipPerMm,
        page.MarginRightMm * DipPerMm);

    public double ContentWidth => PageWidth - MarginLeft - MarginRight;

    public double ContentHeight => PageHeight - MarginTop - MarginBottom;

    /// <summary>The 0-based page a position's top falls on.</summary>
    public int PageOf(double y) => y <= 0 ? 0 : (int)Math.Floor(y / ContentHeight);

    /// <summary>Pages needed to hold every region's top.</summary>
    public int PageCount(IEnumerable<Region> regions) => regions.Select(r => PageOf(r.Y) + 1).DefaultIfEmpty(1).Max();
}
