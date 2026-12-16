using System.Text.RegularExpressions;

namespace OCP.Core.Documents;

/// <summary>
/// A region from another program that EngCal shows but cannot edit or calculate, such as a
/// Mathcad Prime program or solve block. It is kept exactly as read, so saving back to that
/// program's format writes it unchanged.
/// </summary>
/// <param name="Format">Where it came from: <see cref="Mathcad"/>.</param>
/// <param name="Xml">The region as stored by that program; written back unchanged.</param>
/// <param name="Preview">A plain-text rendering, shown on the worksheet and in reports.</param>
/// <param name="Name">The variable the region defines, as EngCal names it; null if none.</param>
/// <param name="Value">
/// The value that program last calculated for <paramref name="Name"/>, as a number with an
/// optional unit (e.g. "0.0076 m"); null when none was saved. Formulas below use it, and are
/// told it is not recalculated.
/// </param>
public sealed partial record ForeignData(string Format, string Xml, string Preview, string? Name, string? Value)
{
    public const string Mathcad = "mcdx";

    /// <summary>
    /// How EngCal calculates this region itself: a line for the worksheet, in place of
    /// <see cref="Value"/>. Empty for an input of a calculated Excel component; null when the
    /// region is not calculated.
    /// </summary>
    public string? Live { get; init; }

    /// <summary>The workbook a calculated Excel component reads, while the worksheet is open; it is not saved.</summary>
    public object? Book { get; init; }

    public const int MaxLiveLength = 200_000;
    public const int MaxXmlLength = 2_000_000;
    public const int MaxPreviewLength = 4_000;

    /// <summary>The problem with this region, or null when it is valid.</summary>
    public string? Validate()
    {
        if (Format != Mathcad)
            return $"Unknown foreign format \"{Format}\".";
        if (Xml is null || Xml.Length > MaxXmlLength)
            return "The foreign region is too large.";
        if (Preview is null || Preview.Length > MaxPreviewLength)
            return "The foreign region's preview is too long.";
        if (Name is not null && !Identifier().IsMatch(Name))
            return $"\"{Name}\" is not a valid name.";
        if (Value is not null && (Name is null || Value.Length > 200))
            return "A foreign value needs a name and is at most 200 characters.";
        if (Live?.Length > MaxLiveLength)
            return "The foreign region's calculation is too long.";
        return null;
    }

    // A name as the engine reads it: a letter, then letters, digits, _, the subscript comma (M_c,Rd)
    // and combining marks (λ̄).
    [GeneratedRegex(@"^\p{L}[\p{L}\p{N}\p{Mn}_‚]{0,63}$")]
    private static partial Regex Identifier();
}
