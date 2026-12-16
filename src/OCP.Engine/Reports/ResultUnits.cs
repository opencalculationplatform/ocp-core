using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Syntax;
using OCP.Engine.Worksheet;

namespace OCP.Engine.Reports;

/// <summary>
/// Changing the unit a result is shown in. The unit is the one a formula can already ask for
/// after its '=' (<c>M = kN*cm</c>), so it is saved, undone, printed and written to Mathcad
/// like any other part of the formula.
/// </summary>
public static class ResultUnits
{
    // The units offered for a result, by dimension. Any other can be typed.
    private static readonly string[] Common =
    [
        "mm", "cm", "m", "km", "in", "ft",
        "mm^2", "cm^2", "m^2", "in^2", "ft^2",
        "mm^3", "cm^3", "m^3", "in^3", "ft^3",
        "mm^4", "cm^4", "m^4", "in^4",
        "gm", "kg", "tonne", "lb", "ton",
        "ms", "s", "min", "hr", "yr",
        "N", "kN", "MN", "kgf", "tonnef", "lbf", "kip",
        "N/m", "N/mm", "kN/m", "kN/cm", "kgf/m", "lbf/ft", "kip/ft",
        "N*m", "N*mm", "kN*m", "kN*cm", "kN*mm", "MN*m", "kgf*m", "lbf*ft", "kip*ft", "kip*in", "J", "kJ",
        "Pa", "kPa", "MPa", "GPa", "N/mm^2", "N/m^2", "kN/m^2", "kN/cm^2", "kgf/cm^2", "psi", "ksi",
        "kN/m^3", "N/m^3", "kg/m^3", "tonne/m^3",
        "W", "kW",
        // A number without a dimension may be an angle, in radians.
        "°", "deg", "rad", "gon", "rev", "DMS",
    ];

    private static readonly ILookup<Dimension, string> ByDimension =
        Common.ToLookup(symbol => ExpressionEngine.ParseUnit(symbol)!.Dimension);

    /// <summary>The units to offer for a result of <paramref name="dimension"/>.</summary>
    public static IReadOnlyList<string> Choices(Dimension dimension) => ByDimension[dimension].ToList();

    /// <summary>
    /// The unit <paramref name="line"/>'s result is shown in: empty for a plain number (which
    /// may be shown as an angle), null when it has no unit to change.
    /// </summary>
    public static string? Current(LineResult? line) =>
        DimensionOf(line) is null ? null : line!.DisplayUnit?.Symbol ?? line.MatrixUnits?[0].Symbol ?? string.Empty;

    /// <summary>The dimension of a result that is on show and is a number with a unit, or without one (an angle); null otherwise.</summary>
    public static Dimension? DimensionOf(LineResult? line)
    {
        if (line is not ({ Kind: LineKind.Evaluation } or { Kind: LineKind.Definition, ShowsValue: true }) || line.HasErrors)
            return null;
        var dimensions = line.Matrix is { } matrix
            ? matrix.Elements.Select(e => e.Dimension).Distinct().ToList()
            : line.Value is { } value ? [value.Dimension] : [];
        return dimensions is [var only] ? only : null;
    }

    /// <summary>The formula as shown beside its result: a unit after the '=' is in the result already.</summary>
    /// <param name="text">The EngCal text the formula was read as.</param>
    public static string Formula(string latex, string? text) =>
        HasDisplayUnit(text) ? UpToLastEquals(latex) : latex;

    /// <summary>A formula as shown. One with evaluation off has no result, and a unit on its own would read as one.</summary>
    /// <param name="text">The EngCal text the formula was read as; a formula with evaluation off is not read.</param>
    public static string Formula(Region region, string? text) =>
        Formula(region.Content, region.Format.EvaluationOff ? LatexTranslator.Translate(region.Content).Text : text);

    /// <summary>
    /// The formula with its result shown in <paramref name="unit"/>; an empty unit goes back
    /// to the worksheet's default.
    /// </summary>
    /// <param name="latex">The formula.</param>
    /// <param name="text">The EngCal text the formula was read as.</param>
    /// <param name="line">The formula's result.</param>
    /// <param name="unit">The unit as chosen or typed.</param>
    /// <returns>The new formula, or what is wrong with the unit.</returns>
    public static (string? Latex, string? Problem) WithUnit(string latex, string? text, LineResult? line, string unit)
    {
        if (DimensionOf(line) is not { } dimension)
            return (null, "This result has no unit to change.");

        var typed = unit.Replace('·', '*').Replace(" ", "");
        var head = ShowsResult(text) ? UpToLastEquals(latex) : latex + "=";
        if (typed.Length == 0)
            return (head, null);
        if (ExpressionEngine.ParseUnit(typed) is not { } parsed)
            return (null, $"\"{unit.Trim()}\" is not a unit.");
        if (parsed.Dimension != dimension)
            return (null, $"The result is in {Current(line)} and cannot be shown in {parsed.Symbol}.");
        return (head + LatexFormatter.Unit(parsed.Symbol), null);
    }

    // "r=kN/m" asks for a display unit.
    // Asked of the parsed statement, not of the last '=' in the text: solve(x^2-5x+6=0, x) -> has
    // an '=' inside its brackets and no unit after a result (the report cut the formula there).
    internal static bool HasDisplayUnit(string? text) =>
        text is not null && Parser.ParseStatement(text).Node switch
        {
            EvaluationStatement evaluation => evaluation.DisplayUnit is not null,
            Definition definition => definition.DisplayUnit is not null,
            SeveralDefinition several => several.DisplayUnit is not null,
            _ => false,
        };

    private static bool ShowsResult(string? text) =>
        text is not null && Parser.ParseStatement(text).Node is EvaluationStatement { HasEquals: true } or Definition { ShowsValue: true } or SeveralDefinition { ShowsValue: true };

    // The LaTeX up to and including its last '=' outside any braces.
    internal static string UpToLastEquals(string latex)
    {
        var depth = 0;
        var last = -1;
        for (var i = 0; i < latex.Length; i++)
        {
            switch (latex[i])
            {
                case '{': depth++; break;
                case '}': depth--; break;
                case '=' when depth == 0: last = i; break;
            }
        }
        return last < 0 ? latex : latex[..(last + 1)];
    }
}
