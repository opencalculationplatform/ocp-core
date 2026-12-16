namespace OCP.Core.Diagnostics;

/// <summary>
/// A range of characters in a piece of source text, used to point diagnostics at the
/// offending part of an expression.
/// </summary>
public readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;

    public static TextSpan FromBounds(int start, int end) => new(start, end - start);

    public override string ToString() => $"[{Start}..{End})";
}
