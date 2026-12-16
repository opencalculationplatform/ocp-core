using OCP.Core.Documents;
using OCP.Core.Formatting;
using OCP.Engine.Reports;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>
/// A ribbon entry's sample as one line of text with the answer OCP works out for it, such as
/// "sin(30 deg) = 0.5" or "factor(6·t² + 3·t) → 3·t·(2·t + 1)": a real example for its tool tip.
/// </summary>
public static class TemplateExamples
{
    // Rounding noise (polyfit's 2·10⁻¹⁴) shows as 0.
    private static readonly NumberFormat Format = NumberFormat.Default with { ZeroThreshold = 12 };

    /// <summary>The example (a definition as written, a program on several lines), or null when it cannot be written as text.</summary>
    public static string? Of(MathTemplate template) => Of(template.Sample);

    public static string? Of(string sampleLatex)
    {
        try
        {
            if (ProgramLatex.IsProgram(sampleLatex))
                return Program(sampleLatex);
            var translation = LatexTranslator.Translate(sampleLatex);
            if (!translation.IsSuccess || Parser.ParseStatement(translation.Text).Node is not { } statement)
                return null;
            var formula = ExpressionText.Write(statement);
            if (statement is not (EvaluationStatement or Definition { Symbolic: true } or FunctionDefinition { Symbolic: true }))
                return formula;   // a := 2, f(x) := 2·x: the definition is the example
            var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, sampleLatex);
            var line = new DocumentCalculator().Update(new WorksheetDocument([region]))[region.Id].Line;
            if (formula is null || line is null || line.HasErrors || Answer(line) is not { } answer)
                return null;
            return $"{formula} {answer}";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;   // an example is a help, never a reason for the ribbon to fail
        }
    }

    /// <summary>
    /// The example as LaTeX, to be shown as math: the sample followed by the result the
    /// worksheet would show (∫₀¹ x² dx = 0.333333); a definition alone. Null on an error.
    /// </summary>
    public static string? LatexOf(string sampleLatex)
    {
        try
        {
            var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, sampleLatex);
            var line = new DocumentCalculator().Update(new WorksheetDocument([region]))[region.Id].Line;
            if (line is null || line.HasErrors)
                return null;
            return ResultFormatting.ToLatex(line, Format) is { } result ? $"{sampleLatex} {result}" : sampleLatex;   // a space: \rightarrow t, not \rightarrowt
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    // A program as its lines read, with its result after the closing =.
    private static string? Program(string sampleLatex)
    {
        var region = new Region(RegionId.New(), RegionKind.Math, 0, 0, sampleLatex);
        var line = new DocumentCalculator().Update(new WorksheetDocument([region]))[region.Id].Line;
        if (line is null || line.HasErrors)
            return null;
        var text = ProgramLatex.Text(sampleLatex).Replace("\r\n", "\n").TrimEnd();
        foreach (var (from, to) in new[] { ("*", "·"), ("<=", "≤"), (">=", "≥"), ("!=", "≠"), (" .. ", ".."), ("^2", "²"), ("^3", "³") })
            text = text.Replace(from, to);
        return text.EndsWith('=') && Answer(line) is { } answer ? $"{text} {answer}" : text;
    }

    // The result as text: a number in its unit, a text, or the result's LaTeX read back as a formula.
    private static string? Answer(LineResult line)
    {
        if (line.Text is { } text)
            return $"\"{text}\"";
        if (line is { SymbolicLatex: null, DisplayMagnitude: { } magnitude, DisplayUnit: { } unit })
        {
            var number = NumberFormatter.Format(magnitude, Format).Replace('-', '−');
            return unit.Symbol.Length == 0 ? number : $"{number} {ExpressionText.Unit(unit.Symbol)}";
        }
        if (ResultFormatting.ToLatex(line, Format) is not { } latex)
            return null;
        var translation = LatexTranslator.Translate(latex);
        return translation.IsSuccess && Parser.ParseExpression(translation.Text).Node is { } value ? ExpressionText.Write(value) : null;
    }
}
