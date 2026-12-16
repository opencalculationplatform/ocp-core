using OCP.Core.Diagnostics;
using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Syntax;

namespace OCP.Engine.Worksheet;

/// <summary>One series of a plot, its points in the plot's display units; NaN marks a gap.</summary>
public sealed record PlotLine(string Label, IReadOnlyList<double> X, IReadOnlyList<double> Y)
{
    /// <summary>Drawn against the right y axis.</summary>
    public bool RightAxis { get; init; }
}

/// <summary>An axis's limits and tick step as set by the user, in its display unit; null where left to fit the points.</summary>
public sealed record PlotAxisRange(double? Min, double? Max, double? Step);

/// <summary>A reference line at a value, in its axis's display unit.</summary>
public sealed record PlotReferenceLine(bool Vertical, double Value, string? Label, bool RightAxis);

/// <summary>A surface's values on its grid, in display units: Z[j][i] is z at (X[i], Y[j]); NaN where it cannot be evaluated.</summary>
public sealed record PlotGrid(IReadOnlyList<double> X, IReadOnlyList<double> Y, IReadOnlyList<IReadOnlyList<double>> Z, string Label);

/// <summary>A marked point, in the display units of its axes.</summary>
public sealed record PlotMarkedPoint(double X, double Y, string? Label, bool RightAxis);

/// <summary>What a plot region draws.</summary>
/// <param name="SkippedPoints">Points left out because their value could not be evaluated (e.g. 1/x at 0).</param>
public sealed record PlotResult(IReadOnlyList<PlotLine> Lines, Unit XUnit, Unit YUnit, int SkippedPoints)
{
    /// <summary>The right axis's unit; null when no series is drawn against it.</summary>
    public Unit? Y2Unit { get; init; }

    public PlotAxisRange? XAxis { get; init; }
    public PlotAxisRange? YAxis { get; init; }
    public PlotAxisRange? Y2Axis { get; init; }
    public IReadOnlyList<PlotReferenceLine> References { get; init; } = [];
    public IReadOnlyList<PlotMarkedPoint> Points { get; init; } = [];

    /// <summary>Surfaces: the values on the grid; null for other plots.</summary>
    public PlotGrid? Grid { get; init; }

    /// <summary>Surfaces: the unit of z.</summary>
    public Unit? ZUnit { get; init; }

    /// <summary>Surfaces: the colour scale's limits and step as set.</summary>
    public PlotAxisRange? ZAxis { get; init; }
}

/// <summary>An axis in SI: its dimension, the unit the user chose (or null), and the limits and step set.</summary>
public sealed record RawAxis(Dimension Dimension, Unit? Unit, double? Min, double? Max, double? Step);

/// <summary>A plot evaluated in SI units, so a change of display units only re-scales it.</summary>
public sealed record RawPlot(IReadOnlyList<(string Label, double[] X, double[] Y)> Lines, Dimension XDimension, Dimension YDimension, int SkippedPoints)
{
    /// <summary>For each line, whether it is drawn against the right axis.</summary>
    public IReadOnlyList<bool> Right { get; init; } = [];

    public RawAxis? X { get; init; }
    public RawAxis? Y { get; init; }
    public RawAxis? Y2 { get; init; }
    public IReadOnlyList<(bool Vertical, double Value, string? Label, bool Right)> References { get; init; } = [];
    public IReadOnlyList<(double X, double Y, string? Label, bool Right)> Points { get; init; } = [];

    /// <summary>Surfaces: the grid in SI, and z's axis.</summary>
    public (double[] X, double[] Y, double[][] Z, string Label)? Grid { get; init; }

    public RawAxis? Z { get; init; }

    public PlotResult ToResult(UnitPreferences preferences)
    {
        if (Grid is { } grid && Z is { } zAxis)
        {
            var (gx, gy) = (X?.Unit ?? preferences.PreferredUnit(XDimension), Y?.Unit ?? preferences.PreferredUnit(YDimension));
            var gz = zAxis.Unit ?? preferences.PreferredUnit(zAxis.Dimension);
            static PlotAxisRange? Set(RawAxis? axis, Unit unit) =>
                axis is null || axis.Min is null && axis.Max is null && axis.Step is null ? null : new(axis.Min / unit.Scale, axis.Max / unit.Scale, axis.Step / unit.Scale);
            return new PlotResult([], gx, gy, SkippedPoints)
            {
                Grid = new PlotGrid(grid.X.Select(v => v / gx.Scale).ToList(), grid.Y.Select(v => v / gy.Scale).ToList(),
                    grid.Z.Select(row => (IReadOnlyList<double>)row.Select(v => v / gz.Scale).ToList()).ToList(), grid.Label),
                ZUnit = gz,
                XAxis = Set(X, gx),
                YAxis = Set(Y, gy),
                ZAxis = Set(zAxis, gz),
                Points = Points.Select(p => new PlotMarkedPoint(p.X / gx.Scale, p.Y / gy.Scale, p.Label, false)).ToList(),
            };
        }
        Unit UnitOf(RawAxis? axis, Dimension dimension) => axis?.Unit ?? preferences.PreferredUnit(dimension);
        var xUnit = UnitOf(X, XDimension);
        var yUnit = UnitOf(Y, YDimension);
        var y2Unit = Y2 is { } y2 ? UnitOf(y2, y2.Dimension) : null;
        static PlotAxisRange? Range(RawAxis? axis, Unit unit) =>
            axis is null || axis.Min is null && axis.Max is null && axis.Step is null ? null
                : new(axis.Min / unit.Scale, axis.Max / unit.Scale, axis.Step / unit.Scale);
        var lines = Lines.Select((l, i) =>
        {
            var right = i < Right.Count && Right[i] && y2Unit is not null;
            var unit = right ? y2Unit! : yUnit;
            return new PlotLine(l.Label, l.X.Select(x => x / xUnit.Scale).ToList(), l.Y.Select(y => y / unit.Scale).ToList()) { RightAxis = right };
        }).ToList();
        return new PlotResult(lines, xUnit, yUnit, SkippedPoints)
        {
            Y2Unit = y2Unit,
            XAxis = Range(X, xUnit),
            YAxis = Range(Y, yUnit),
            Y2Axis = y2Unit is null ? null : Range(Y2, y2Unit),
            References = References.Select(r => new PlotReferenceLine(r.Vertical, r.Value / (r.Vertical ? xUnit : r.Right && y2Unit is not null ? y2Unit : yUnit).Scale, r.Label, r.Right && y2Unit is not null)).ToList(),
            Points = Points.Select(p => new PlotMarkedPoint(p.X / xUnit.Scale, p.Y / (p.Right && y2Unit is not null ? y2Unit : yUnit).Scale, p.Label, p.Right && y2Unit is not null)).ToList(),
        };
    }
}

/// <summary>
/// Evaluates a plot's expressions with the definitions above it. Expressions may be LaTeX or
/// plain text and go through the same translator and parser as formulas. A point whose
/// value cannot be evaluated becomes a gap; a series that fails everywhere, or values with
/// units that do not fit their axis, are reported as errors. Series may be drawn against a
/// second y axis with units of its own; the axes' limits, reference lines and marked points
/// are formulas too.
/// </summary>
public static class PlotEvaluator
{
    public static (RawPlot? Plot, IReadOnlyList<Diagnostic> Diagnostics) Evaluate(PlotData plot, IScope scope)
    {
        try
        {
            if (plot.Mode == PlotMode.Surface)
                return (Surface(plot, scope), []);
            var curves = plot.Mode == PlotMode.Data ? Data(plot, scope) : Sampled(plot, scope);
            return (Finish(plot, curves, scope), []);
        }
        catch (PlotError e)
        {
            return (null, [new Diagnostic(e.Code, e.Message, default)]);
        }
    }

    // The series' points in SI with their dimensions, before the axes are settled.
    private sealed record Curves(List<(string Label, double[] X, double[] Y, Dimension YDimension, bool Right)> Lines, Dimension XDimension, int Skipped);

    private static Curves Sampled(PlotData plot, IScope scope)
    {
        // With no range given, a range variable (x := 0 m, 0.5 m..6 m) gives the points, as in Mathcad.
        var noRange = string.IsNullOrWhiteSpace(plot.From) && string.IsNullOrWhiteSpace(plot.To);
        if (noRange && plot.Mode == PlotMode.Function && scope.Lookup(plot.Variable) is VariableBinding { Value: RangeValue range })
            return OverRange(plot, scope, range.Values);
        if (noRange)
            throw new PlotError(DiagnosticCode.InvalidArgument,
                $"Give the plot's range (from and to), or define {plot.Variable} as a range variable above, e.g. {plot.Variable} := 0, 0.5..10, and leave the range empty.");
        var from = Scalar(Value(plot.From, scope, "The start of the range"), "The start of the range");
        var to = Scalar(Value(plot.To, scope, "The end of the range"), "The end of the range");
        // A plain 0 goes with the other end's unit, as in Mathcad: from 0 to L.
        if (from.Dimension != to.Dimension && from.Dimension.IsDimensionless && from.Magnitude == 0)
            from = new Quantity(0, to.Dimension);
        else if (from.Dimension != to.Dimension && to.Dimension.IsDimensionless && to.Magnitude == 0)
            to = new Quantity(0, from.Dimension);
        if (from.Dimension != to.Dimension)
            throw new PlotError(DiagnosticCode.DimensionMismatch, "The start and end of the plot range must have compatible units.");
        if (from.Magnitude == to.Magnitude)
            throw new PlotError(DiagnosticCode.InvalidArgument, "The plot range is empty: its start and end are equal.");

        var parametric = plot.Mode == PlotMode.Parametric;
        // A function is calculated over what its x axis shows when both its limits are set (as panning
        // and zooming the plot set them), else over its range.
        if (!parametric)
            (from, to) = Limits(plot.Options?.X, from, to, scope, "x axis");
        // On a logarithmic x axis a function is sampled evenly on that axis: as many points per decade.
        var logarithmic = !parametric && plot.Options?.X?.Log == true && from.Magnitude > 0 && to.Magnitude > 0;
        var t = Enumerable.Range(0, plot.Samples).Select(k => logarithmic
            ? Math.Exp(Math.Log(from.Magnitude) + (Math.Log(to.Magnitude) - Math.Log(from.Magnitude)) * k / (plot.Samples - 1))
            : from.Magnitude + (to.Magnitude - from.Magnitude) * k / (plot.Samples - 1)).ToArray();
        var lines = new List<(string, double[], double[], Dimension, bool)>();
        Dimension? xDimension = parametric ? null : from.Dimension;
        var skipped = 0;
        for (var s = 0; s < plot.Series.Count; s++)
        {
            var series = plot.Series[s];
            var name = $"Series {s + 1}";
            var yExpression = Parse(series.Expression, parametric ? $"{name}'s y" : name);
            var xExpression = parametric ? Parse(series.X ?? string.Empty, $"{name}'s x") : null;
            var x = parametric ? new double[t.Length] : t;
            var y = new double[t.Length];
            Dimension? yDimension = null;
            Diagnostic? firstError = null;
            for (var k = 0; k < t.Length; k++)
            {
                var locals = new Dictionary<string, Binding>(StringComparer.Ordinal) { [plot.Variable] = new VariableBinding(new Quantity(t[k], from.Dimension)) };
                var at = new LayeredScope(scope, locals);
                var yValue = Point(yExpression, at, name, ref firstError);
                var xValue = xExpression is null ? (Quantity?)null : Point(xExpression, at, name, ref firstError);
                if (yValue is not { } yq || xExpression is not null && xValue is null)
                {
                    y[k] = double.NaN;
                    if (parametric)
                        x[k] = double.NaN;
                    skipped++;
                    continue;
                }
                yDimension ??= yq.Dimension;
                if (yq.Dimension != yDimension)
                    throw new PlotError(DiagnosticCode.DimensionMismatch, $"{name} changes unit along the range.");
                y[k] = yq.Magnitude;
                if (xValue is { } xq)
                {
                    xDimension ??= xq.Dimension;
                    if (xq.Dimension != xDimension)
                        throw new PlotError(DiagnosticCode.DimensionMismatch, $"{name}'s x is in {Describe(xq.Dimension)} but the x axis is in {Describe(xDimension.Value)}; all series need compatible units.");
                    x[k] = xq.Magnitude;
                }
            }
            if (y.All(double.IsNaN))
                throw new PlotError(firstError!.Code, $"{name} could not be evaluated: {firstError.Message}");
            lines.Add((Legend(series), x, y, yDimension!.Value, series.Style?.RightAxis == true));
        }
        return new Curves(lines, xDimension ?? default, skipped);
    }

    // A function plotted at each value of a range variable: the series as for a Data plot, with
    // the range as its x.
    private static Curves OverRange(PlotData plot, IScope scope, MatrixValue range)
    {
        if (range.HasComplex || range.HasTexts)
            throw new PlotError(DiagnosticCode.InvalidArgument, $"{plot.Variable} holds values a plot cannot have on its axis.");
        var x = range.Elements.Select(e => e.Magnitude).ToArray();
        var xDimension = range.Elements[0].Dimension;
        var lines = new List<(string, double[], double[], Dimension, bool)>();
        var skipped = 0;
        for (var s = 0; s < plot.Series.Count; s++)
        {
            var series = plot.Series[s];
            var name = $"Series {s + 1}";
            var expression = Parse(series.Expression, name);
            var y = new double[x.Length];
            Dimension? yDimension = null;
            Diagnostic? firstError = null;
            for (var k = 0; k < x.Length; k++)
            {
                var at = new LayeredScope(scope, new Dictionary<string, Binding>(StringComparer.Ordinal) { [plot.Variable] = new VariableBinding(range.Elements[k]) });
                if (Point(expression, at, name, ref firstError) is not { } q)
                {
                    y[k] = double.NaN;
                    skipped++;
                    continue;
                }
                yDimension ??= q.Dimension;
                if (q.Dimension != yDimension)
                    throw new PlotError(DiagnosticCode.DimensionMismatch, $"{name} changes unit along the range.");
                y[k] = q.Magnitude;
            }
            if (y.All(double.IsNaN))
                throw new PlotError(firstError!.Code, $"{name} could not be evaluated: {firstError.Message}");
            lines.Add((Legend(series), x, y, yDimension!.Value, series.Style?.RightAxis == true));
        }
        return new Curves(lines, xDimension, skipped);
    }

    // An axis's lower and upper limits in place of a range, when both are set and fit its unit.
    private static (Quantity From, Quantity To) Limits(PlotAxis? axis, Quantity from, Quantity to, IScope scope, string what)
    {
        if (string.IsNullOrWhiteSpace(axis?.Min) || string.IsNullOrWhiteSpace(axis.Max))
            return (from, to);
        var min = Fit(Scalar(Value(axis.Min, scope, $"The {what}'s lower limit"), $"The {what}'s lower limit"), from.Dimension, $"The {what}'s lower limit");
        var max = Fit(Scalar(Value(axis.Max, scope, $"The {what}'s upper limit"), $"The {what}'s upper limit"), from.Dimension, $"The {what}'s upper limit");
        return min.Magnitude < max.Magnitude ? (min, max) : (from, to);
    }

    // A range from two formulas: a plain 0 goes with the other end's unit.
    private static (Quantity From, Quantity To) Range(string fromText, string toText, string what, IScope scope)
    {
        var from = Scalar(Value(fromText, scope, $"The start of {what}"), $"The start of {what}");
        var to = Scalar(Value(toText, scope, $"The end of {what}"), $"The end of {what}");
        if (from.Dimension != to.Dimension && from.Dimension.IsDimensionless && from.Magnitude == 0)
            from = new Quantity(0, to.Dimension);
        else if (from.Dimension != to.Dimension && to.Dimension.IsDimensionless && to.Magnitude == 0)
            to = new Quantity(0, from.Dimension);
        if (from.Dimension != to.Dimension)
            throw new PlotError(DiagnosticCode.DimensionMismatch, $"The start and end of {what} must have compatible units.");
        if (from.Magnitude == to.Magnitude)
            throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} is empty: its start and end are equal.");
        return (from, to);
    }

    /// <summary>A surface: the first series evaluated at every point of the grid of the two variables.</summary>
    private static RawPlot Surface(PlotData plot, IScope scope)
    {
        var (x0, x1) = Range(plot.From, plot.To, $"the range of {plot.Variable}", scope);
        var (y0, y1) = Range(plot.From2 ?? string.Empty, plot.To2 ?? string.Empty, $"the range of {plot.Variable2}", scope);
        (x0, x1) = Limits(plot.Options?.X, x0, x1, scope, "x axis");
        (y0, y1) = Limits(plot.Options?.Y, y0, y1, scope, "y axis");
        var xs = Enumerable.Range(0, plot.Samples).Select(k => x0.Magnitude + (x1.Magnitude - x0.Magnitude) * k / (plot.Samples - 1)).ToArray();
        var ys = Enumerable.Range(0, plot.Samples2).Select(k => y0.Magnitude + (y1.Magnitude - y0.Magnitude) * k / (plot.Samples2 - 1)).ToArray();
        var series = plot.Series[0];
        var expression = Parse(series.Expression, "The surface");
        Dimension? zDimension = null;
        Diagnostic? firstError = null;
        var skipped = 0;
        var z = new double[ys.Length][];
        for (var j = 0; j < ys.Length; j++)
        {
            z[j] = new double[xs.Length];
            for (var i = 0; i < xs.Length; i++)
            {
                var locals = new Dictionary<string, Binding>(StringComparer.Ordinal)
                {
                    [plot.Variable] = new VariableBinding(new Quantity(xs[i], x0.Dimension)),
                    [plot.Variable2!] = new VariableBinding(new Quantity(ys[j], y0.Dimension)),
                };
                if (Point(expression, new LayeredScope(scope, locals), "The surface", ref firstError) is not { } value)
                {
                    z[j][i] = double.NaN;
                    skipped++;
                    continue;
                }
                zDimension ??= value.Dimension;
                if (value.Dimension != zDimension)
                    throw new PlotError(DiagnosticCode.DimensionMismatch, "The surface changes unit over its grid.");
                z[j][i] = value.Magnitude;
            }
        }
        if (zDimension is null)
            throw new PlotError(firstError!.Code, $"The surface could not be evaluated: {firstError.Message}");

        var options = plot.Options ?? PlotOptions.Default;
        RawAxis Axis(PlotAxis? axis, Dimension dimension, string what)
        {
            Unit? unit = null;
            if (!string.IsNullOrWhiteSpace(axis?.Unit))
            {
                unit = ExpressionEngine.ParseUnit(axis.Unit.Trim().Replace('·', '*')) ?? throw new PlotError(DiagnosticCode.UnknownUnit, $"\"{axis.Unit}\" is not a unit for the {what}.");
                if (unit.Dimension != dimension)
                    throw new PlotError(DiagnosticCode.DimensionMismatch, $"The {what} is in {Describe(dimension)}, so it cannot be shown in {axis.Unit}.");
            }
            double? Limit(string? formula, string name) =>
                string.IsNullOrWhiteSpace(formula) ? null : Fit(Scalar(Value(formula, scope, $"The {what}'s {name}"), $"The {what}'s {name}"), dimension, $"The {what}'s {name}").Magnitude;
            return new RawAxis(dimension, unit, Limit(axis?.Min, "lower limit"), Limit(axis?.Max, "upper limit"), Limit(axis?.Step, "step"));
        }
        var points = (options.Points ?? []).SelectMany((p, n) =>
        {
            var what = $"Marked point {n + 1}";
            var px = Values(Value(p.X, scope, $"{what}'s x"), $"{what}'s x");
            var py = Values(Value(p.Y, scope, $"{what}'s y"), $"{what}'s y");
            if (px.Count != py.Count)
                throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} has {px.Count} x values but {py.Count} y values.");
            return px.Select((q, k) => (Fit(q, x0.Dimension, $"{what}'s x").Magnitude, Fit(py[k], y0.Dimension, $"{what}'s y").Magnitude, k == 0 ? p.Label : null, false));
        }).ToList();
        return new RawPlot([], x0.Dimension, y0.Dimension, skipped)
        {
            X = Axis(options.X, x0.Dimension, "x axis"),
            Y = Axis(options.Y, y0.Dimension, "y axis"),
            Z = Axis(options.Z, zDimension.Value, "colour scale"),
            Grid = (xs, ys, z, Legend(series)),
            Points = points,
        };
    }

    // One value of a series, or null (a gap) when it cannot be evaluated there.
    private static Quantity? Point(ExpressionNode expression, IScope scope, string name, ref Diagnostic? firstError)
    {
        var result = Evaluator.Evaluate(expression, scope);
        if (result.Value is { } value)
            return value;
        if (result.Matrix is not null)
            throw new PlotError(DiagnosticCode.InvalidArgument, $"{name} gives a matrix; a function plot needs a single value at each point.");
        if (result.Complex is not null)
            throw new PlotError(DiagnosticCode.InvalidArgument, $"{name} gives a complex number; plot its Re(…), Im(…) or abs(…).");
        if (result.Diagnostics.Count == 0)
            throw new PlotError(DiagnosticCode.InvalidArgument, $"{name}: {result.Problem}.");
        firstError ??= result.Diagnostics[0];
        return null;
    }

    private static Curves Data(PlotData plot, IScope scope)
    {
        // A series that uses a range variable is calculated for each of its values, as a worksheet line is.
        var ys = plot.Series.Select((series, s) => Vector(LineValue(series.Expression, scope, $"Series {s + 1}"), $"Series {s + 1}")).ToList();
        // Without x data the values are numbered 1, 2, 3… — as bar charts of categories have them.
        var x = string.IsNullOrWhiteSpace(plot.XData)
            ? (Values: Enumerable.Range(1, ys.Max(y => y.Values.Length)).Select(i => (double)i).ToArray(), Dimension: default(Dimension))
            : Vector(LineValue(plot.XData, scope, "The x data"), "The x data");
        var lines = new List<(string, double[], double[], Dimension, bool)>();
        for (var s = 0; s < plot.Series.Count; s++)
        {
            var series = plot.Series[s];
            var y = ys[s];
            if (y.Values.Length != x.Values.Length)
                throw new PlotError(DiagnosticCode.InvalidArgument, $"Series {s + 1} has {y.Values.Length} values but the x data has {x.Values.Length}.");
            lines.Add((Legend(series), x.Values, y.Values, y.Dimension, series.Style?.RightAxis == true));
        }
        return new Curves(lines, x.Dimension, 0);
    }

    // The axes: series on each y axis share a unit; the user's limits, units, reference lines and points.
    private static RawPlot Finish(PlotData plot, Curves curves, IScope scope)
    {
        var lines = curves.Lines;
        if (lines.All(l => l.Right))
            lines = lines.Select(l => l with { Right = false }).ToList();   // a single axis is the left one
        Dimension? Shared(bool right)
        {
            Dimension? dimension = null;
            foreach (var (index, line) in lines.Index().Where(l => l.Item.Right == right))
            {
                dimension ??= line.YDimension;
                if (line.YDimension != dimension)
                    throw new PlotError(DiagnosticCode.DimensionMismatch,
                        $"Series {index + 1} is in {Describe(line.YDimension)} but the {(right ? "right" : "left")} y axis is in {Describe(dimension.Value)}; " +
                        (right ? "series on the right axis need compatible units." : "put it on the right axis, or give the series compatible units."));
            }
            return dimension;
        }
        var yDimension = Shared(false) ?? default;
        var y2Dimension = Shared(true);
        var options = plot.Options ?? PlotOptions.Default;

        RawAxis? Axis(PlotAxis? axis, Dimension dimension, string what)
        {
            if (axis is null || axis.IsDefault)
                return null;
            Unit? unit = null;
            if (!string.IsNullOrWhiteSpace(axis.Unit))
            {
                var text = axis.Unit.Trim().Replace('·', '*');
                unit = ExpressionEngine.ParseUnit(text) ?? throw new PlotError(DiagnosticCode.UnknownUnit, $"\"{axis.Unit}\" is not a unit for the {what}.");
                if (unit.Dimension != dimension)
                    throw new PlotError(DiagnosticCode.DimensionMismatch, $"The {what} is in {Describe(dimension)}, so it cannot be shown in {axis.Unit}.");
            }
            double? Limit(string? formula, string name) =>
                string.IsNullOrWhiteSpace(formula) ? null : Fit(Scalar(Value(formula, scope, $"The {what}'s {name}"), $"The {what}'s {name}"), dimension, $"The {what}'s {name}").Magnitude;
            var (min, max, step) = (Limit(axis.Min, "lower limit"), Limit(axis.Max, "upper limit"), Limit(axis.Step, "tick step"));
            if (min is { } a && max is { } b && a >= b)
                throw new PlotError(DiagnosticCode.InvalidArgument, $"The {what}'s lower limit must be below its upper limit.");
            if (step is <= 0)
                throw new PlotError(DiagnosticCode.InvalidArgument, $"The {what}'s tick step must be more than 0.");
            if (axis.Log && (min is <= 0 || max is <= 0))
                throw new PlotError(DiagnosticCode.InvalidArgument, $"A logarithmic {what} needs positive limits.");
            return new RawAxis(dimension, unit, min, max, step);
        }

        var references = (options.References ?? []).Select((r, i) =>
        {
            var what = $"Reference line {i + 1}";
            var axis = r.Vertical ? curves.XDimension : r.RightAxis && y2Dimension is { } d2 ? d2 : yDimension;
            return (r.Vertical, Fit(Scalar(Value(r.Value, scope, what), what), axis, what).Magnitude, r.Label, !r.Vertical && r.RightAxis && y2Dimension is not null);
        }).ToList();
        // A marked point at single values, or a set of them from two vectors (e.g. the design points of several combinations).
        var points = (options.Points ?? []).SelectMany((p, i) =>
        {
            var what = $"Marked point {i + 1}";
            var xs = Values(Value(p.X, scope, $"{what}'s x"), $"{what}'s x");
            var ys = Values(Value(p.Y, scope, $"{what}'s y"), $"{what}'s y");
            if (xs.Count != ys.Count)
                throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} has {xs.Count} x values but {ys.Count} y values.");
            return xs.Select((xq, k) =>
            {
                var x = Fit(xq, curves.XDimension, $"{what}'s x");
                var y = ys[k];
                var right = y.Dimension != yDimension && y2Dimension is { } d && (y.Dimension == d || y.Dimension.IsDimensionless && y.Magnitude == 0);
                y = Fit(y, right ? y2Dimension!.Value : yDimension, $"{what}'s y");
                return (x.Magnitude, y.Magnitude, k == 0 ? p.Label : null, right);   // the label once
            });
        }).ToList();

        return new RawPlot(lines.Select(l => (l.Label, l.X, l.Y)).ToList(), curves.XDimension, yDimension, curves.Skipped)
        {
            Right = lines.Select(l => l.Right).ToList(),
            X = Axis(options.X, curves.XDimension, "x axis"),
            Y = Axis(options.Y, yDimension, "y axis"),
            Y2 = y2Dimension is { } y2 ? Axis(options.Y2, y2, "right y axis") ?? new RawAxis(y2, null, null, null, null) : null,
            References = references,
            Points = points,
        };
    }

    // A value on an axis: in its dimension, or a plain 0 which goes with any.
    private static Quantity Fit(Quantity value, Dimension dimension, string what)
    {
        if (value.Dimension == dimension)
            return value;
        if (value.Dimension.IsDimensionless && value.Magnitude == 0)
            return new Quantity(0, dimension);
        throw new PlotError(DiagnosticCode.DimensionMismatch, $"{what} is in {Describe(value.Dimension)} but its axis is in {Describe(dimension)}.");
    }

    // A legend is plain text: a formula shows as "(1)/(T)", not as its LaTeX.
    private static string Legend(PlotSeries series) =>
        series.Label ?? LatexTranslator.Translate(series.Expression).Text ?? series.Expression;

    private static ExpressionNode Parse(string text, string what)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new PlotError(DiagnosticCode.EmptyExpression, $"{what} is empty.");
        var translation = LatexTranslator.Translate(text);
        if (translation.Text is not { } engcal)
            throw new PlotError(translation.Error!.Code, $"{what}: {translation.Error.Message}");
        var parsed = Parser.ParseExpression(engcal);
        return parsed.Node ?? throw new PlotError(parsed.Error!.Code, $"{what}: {parsed.Error.Message}");
    }

    private static Value LineValue(string text, IScope scope, string what)
    {
        var result = Sheet.EvaluateLine(Parse(text, what), scope);
        return result.Result ?? throw new PlotError(result.Diagnostics[0].Code, $"{what}: {result.Diagnostics[0].Message}");
    }

    private static Value Value(string text, IScope scope, string what)
    {
        var result = Evaluator.Evaluate(Parse(text, what), scope);
        return result.Result ?? throw new PlotError(result.Diagnostics[0].Code, $"{what}: {result.Diagnostics[0].Message}");
    }

    // A single value or the values of a vector.
    private static IReadOnlyList<Quantity> Values(Value value, string what) => value switch
    {
        ScalarValue scalar => [scalar.Quantity],
        MatrixValue { HasComplex: true } => throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} holds complex numbers; plot its Re(…), Im(…) or abs(…)."),
        MatrixValue { IsVector: true, HasTexts: false } vector => vector.Elements,
        MatrixValue { HasTexts: true } => throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} holds texts; a plot needs values."),
        _ => throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} must be a value or a vector."),
    };

    private static Quantity Scalar(Value value, string what) =>
        value is ScalarValue scalar ? scalar.Quantity : throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} must be a single value.");

    private static (double[] Values, Dimension Dimension) Vector(Value value, string what)
    {
        if (value is MatrixValue { HasComplex: true })
            throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} holds complex numbers; plot its Re(…), Im(…) or abs(…).");
        if (value is MatrixValue { HasTexts: true })
            throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} holds texts; a plot needs values (category names go in the bar chart's categories).");
        if (value is not MatrixValue { IsVector: true } vector)
            throw new PlotError(DiagnosticCode.InvalidArgument, $"{what} must be a vector (one row or one column), e.g. a named table.");
        var dimension = vector.Elements[0].Dimension;
        if (vector.Elements.Any(e => e.Dimension != dimension))
            throw new PlotError(DiagnosticCode.DimensionMismatch, $"{what} mixes units; every value of a plotted vector needs the same unit.");
        return (vector.Elements.Select(e => e.Magnitude).ToArray(), dimension);
    }

    private static string Describe(Dimension dimension) =>
        dimension.IsDimensionless ? "no unit" : UnitFormatter.PreferredUnit(dimension).Symbol;

    private sealed class PlotError(DiagnosticCode code, string message) : Exception(message)
    {
        public DiagnosticCode Code { get; } = code;
    }
}
