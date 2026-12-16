namespace OCP.Core.Documents;

/// <summary>
/// The values a definition offers in a drop-down list (<c>Material ≔ "S275"</c> with S235, S275,
/// S355), each in the LaTeX the formula editor writes after <c>≔</c>: <c>\text{"S275"}</c>,
/// <c>6\,\mathrm{m}</c>. Picking one writes it as the definition's value; the value can still be
/// typed. A value, compared by its contents.
/// </summary>
public sealed class ChoiceList : IEquatable<ChoiceList>
{
    public const int MaxCount = 500;
    public const int MaxLength = 500;

    public ChoiceList(IEnumerable<string> values, ChoiceStyle style = ChoiceStyle.DropDown)
    {
        Values = values.Select(v => v.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        Style = Enum.IsDefined(style) ? style : ChoiceStyle.DropDown;
    }

    /// <summary>How the worksheet shows the values: a drop-down list, radio buttons or a list box.</summary>
    public ChoiceStyle Style { get; }

    /// <summary>The same values shown another way.</summary>
    public ChoiceList WithStyle(ChoiceStyle style) => new(Values, style);

    /// <summary>The values, in the order the list shows them.</summary>
    public IReadOnlyList<string> Values { get; }

    /// <summary>A problem that makes the list unfit to keep; null when it is fine.</summary>
    public string? Validate() =>
        Values.Count == 0 ? "a drop-down list needs at least one value"
        : Values.Count > MaxCount ? $"a drop-down list has at most {MaxCount} values"
        : Values.Any(v => v.Length > MaxLength) ? $"a drop-down value is at most {MaxLength} characters"
        : null;

    /// <summary>The LaTeX a text value is written as: <c>\text{"S275"}</c>.</summary>
    public static string Text(string text) => $@"\text{{""{text.Replace("\"", "'", StringComparison.Ordinal)}""}}";

    public bool Equals(ChoiceList? other) => other is not null && Style == other.Style && Values.SequenceEqual(other.Values, StringComparer.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ChoiceList);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Style);
        foreach (var value in Values)
            hash.Add(value, StringComparer.Ordinal);
        return hash.ToHashCode();
    }

    public override string ToString() => string.Join(" | ", Values);
}

/// <summary>How a definition's values are offered: Mathcad's list box and radio buttons, or a drop-down list.</summary>
public enum ChoiceStyle
{
    DropDown,
    RadioButtons,
    ListBox,
}
