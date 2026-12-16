using OCP.Core.Formatting;
using System.Globalization;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.SDK;

/// <summary>
/// Writes a generated section as an engineer writes a calculation: headings, given values,
/// formulas OCP evaluates, checks and a verdict. Names and expressions are LaTeX as the formula
/// editor writes it, e.g. <c>M_{c,Rd}</c>, <c>\frac{W_{pl,y}\cdot f_{y}}{\gamma_{M0}}</c>.
/// </summary>
/// <example>
/// <code>
/// var s = new SheetWriter();
/// s.Heading("Resistance");
/// s.Given(@"f_{y}", @"355\,\mathrm{MPa}", "EN 1993-1-1 Table 3.1");
/// s.Calc(@"N_{pl,Rd}", @"\frac{A\cdot f_{y}}{\gamma_{M0}}", @"\mathrm{kN}", "6.2.3(2), Eq. (6.6)");
/// s.Check(@"U_{N}", @"N_{Ed}", @"N_{pl,Rd}", "6.2.3(1), Eq. (6.5)");
/// return s.Build("Tension member", verdict: true);
/// </code>
/// </example>
public sealed class SheetWriter
{
    private readonly Stack<List<SheetItem>> _open = new([[]]);
    private readonly List<string> _checks = [];

    private List<SheetItem> Items => _open.Peek();

    /// <summary>The names of the checks written so far, e.g. <c>U_{N}</c>.</summary>
    public IReadOnlyList<string> CheckNames => _checks;

    /// <summary>A heading.</summary>
    public SheetWriter Heading(string text) => Add(new SheetHeading(text));

    /// <summary>A paragraph.</summary>
    public SheetWriter Text(string text, bool emphasis = false) => Add(new SheetText(text) { Emphasis = emphasis });

    /// <summary>A given value, e.g. from a table: <c>f_{y} ≔ 355 MPa</c>, with its source beside it.</summary>
    public SheetWriter Given(string name, string valueLatex, string? source = null) =>
        Add(new SheetFormula($@"{name}\coloneq {valueLatex}") { Note = source });

    /// <summary>A calculated value: <c>name ≔ expression =</c>, shown in <paramref name="unitLatex"/> when given.</summary>
    public SheetWriter Calc(string name, string expressionLatex, string? unitLatex = null, string? note = null) =>
        Add(new SheetFormula($@"{name}\coloneq {expressionLatex}={unitLatex}") { Note = note });

    /// <summary>Any formula, as written.</summary>
    public SheetWriter Formula(string latex, string? note = null) => Add(new SheetFormula(latex) { Note = note });

    /// <summary>
    /// A check: <c>U ≔ action/resistance =</c> with its clause beside it. The checks written are
    /// gathered by <see cref="Build"/> into the verdict.
    /// </summary>
    public SheetWriter Check(string name, string actionLatex, string resistanceLatex, string clause)
    {
        _checks.Add(name);
        return Add(new SheetFormula($@"{name}\coloneq\frac{{{actionLatex}}}{{{resistanceLatex}}}=") { Note = $"{clause} — met when ≤ 1" });
    }

    /// <summary>A check whose utilisation is an expression already (an interaction formula ≤ 1).</summary>
    public SheetWriter CheckExpression(string name, string expressionLatex, string clause)
    {
        _checks.Add(name);
        return Add(new SheetFormula($@"{name}\coloneq {expressionLatex}=") { Note = $"{clause} — met when ≤ 1" });
    }

    /// <summary>A drawing.</summary>
    public SheetWriter Image(string title, string svg) => Add(new SheetImage(title, svg));

    /// <summary>A sketch whose geometry and texts are formulas (API 1.4).</summary>
    public SheetWriter Sketch(OCP.Core.Documents.SketchData sketch, double width = 480, double height = 200) => Add(new SheetSketch(sketch, width, height));

    /// <summary>A chart or diagram of formulas (API 1.5).</summary>
    public SheetWriter Plot(OCP.Core.Documents.PlotData plot) => Add(new SheetPlot(plot));

    /// <summary>A table of text.</summary>
    public SheetWriter Table(IReadOnlyList<IReadOnlyList<string>> cells, bool header = true) => Add(new SheetTable(cells, header));

    /// <summary>A group the user can fold, with what <paramref name="write"/> writes inside it.</summary>
    public SheetWriter Group(string title, Action<SheetWriter> write, bool collapsed = false)
    {
        _open.Push([]);
        write(this);
        var items = _open.Pop();
        return Add(new SheetGroup(title, items) { Collapsed = collapsed });
    }

    /// <summary>
    /// The section. With <paramref name="verdict"/>, it ends with the largest utilisation of the
    /// checks, <c>U_{max}</c>, and whether the member is verified — both OCP formulas, so they
    /// follow the inputs.
    /// </summary>
    public GeneratedSection Build(string title, bool verdict = false)
    {
        if (verdict && _checks.Count > 0)
        {
            Heading("Verdict");
            Calc(@"U_{max}", _checks.Count == 1 ? _checks[0] : $@"\max\left({string.Join(",", _checks)}\right)", note: "The largest utilisation");
            Formula(@"\mathrm{if}\left(U_{max}\le 1,\text{""Verified""},\text{""NOT verified""}\right)=");
        }
        return new GeneratedSection(title, Items.ToList());
    }

    /// <summary>A number as LaTeX, invariant, to <paramref name="digits"/> significant digits.</summary>
    public static string Number(double value, int digits = 4)
    {
        if (value == 0 || !double.IsFinite(value))
            return "0";
        var decimals = Math.Max(0, digits - 1 - (int)Math.Floor(Math.Log10(Math.Abs(value))));
        return DecimalRounding.Round(value, Math.Min(decimals, 15)).ToString("0.###############", CultureInfo.InvariantCulture);
    }

    /// <summary>A quantity as LaTeX: <c>Quantity(355, "MPa")</c> is <c>355\,\mathrm{MPa}</c>; units joined with * and / become ⋅ and fractions as the editor writes them.</summary>
    public static string Quantity(double value, string unit) =>
        $@"{Number(value)}\,{UnitLatex(unit)}";

    /// <summary>A unit as LaTeX: <c>kN*m</c> is <c>\mathrm{kN}\cdot\mathrm{m}</c>, <c>mm^4</c> is <c>\mathrm{mm}^{4}</c>, <c>kN/m</c> is <c>\mathrm{kN}/\mathrm{m}</c>.</summary>
    public static string UnitLatex(string unit) => string.Join("", unit.Select(c => c switch
    {
        '*' => "\u0001",
        '/' => "\u0002",
        _ => c.ToString(),
    })).Split('\u0001', '\u0002') is var parts
        ? string.Concat(Enumerable.Range(0, parts.Length).Select(i =>
        {
            var part = parts[i];
            var power = part.Split('^');
            var latex = $@"\mathrm{{{power[0]}}}" + (power.Length == 2 ? $"^{{{power[1]}}}" : string.Empty);
            if (i == 0)
                return latex;
            var separator = unit[SeparatorIndex(unit, i)];
            return (separator == '*' ? @"\cdot " : "/") + latex;
        }))
        : unit;

    private static int SeparatorIndex(string unit, int n)
    {
        var count = 0;
        for (var i = 0; i < unit.Length; i++)
            if (unit[i] is '*' or '/' && ++count == n)
                return i;
        return 0;
    }

    private SheetWriter Add(SheetItem item)
    {
        Items.Add(item);
        return this;
    }
}
