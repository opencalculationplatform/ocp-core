using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

// Range variables, as Mathcad's: i := 0..10, x := 1, 1.5..3. A range is a column of values; a
// worksheet line that uses one is calculated for each of them (see Sheet), and anywhere else
// (inside a function, say) it stands for the vector of its values.
public sealed partial class Evaluator
{
    private Value VisitRange(RangeLiteral range, IScope scope)
    {
        var errorsBefore = _diagnostics.Count;
        Quantity? Scalar(ExpressionNode node, string what)
        {
            var value = Visit(node, scope);
            if (value is ScalarValue { Quantity: var q })
                return q;
            if (_diagnostics.Count == errorsBefore)
                Fail(DiagnosticCode.InvalidArgument, $"A range's {what} value must be a single value.", node.Span);
            return null;
        }
        var first = Scalar(range.First, "first");
        var second = range.Second is { } node ? Scalar(node, "second") : null;
        var last = Scalar(range.Last, "last");
        if (_diagnostics.Count > errorsBefore || first is not { } a || last is not { } b)
            return Failed;

        // A plain 0 takes the others' unit, as in 0..L.
        var dimension = new[] { a, b, second ?? a }.FirstOrDefault(q => q.Magnitude != 0 || !q.Dimension.IsDimensionless).Dimension;
        if (new[] { a, b, second ?? a }.Any(q => q.Dimension != dimension && !(q.Magnitude == 0 && q.Dimension.IsDimensionless)))
            return Fail(DiagnosticCode.DimensionMismatch, "A range's values must be in compatible units.", range.Span);

        var step = second is { } s ? s.Magnitude - a.Magnitude : b.Magnitude >= a.Magnitude ? 1 : -1;
        if (step == 0)
            return Fail(DiagnosticCode.InvalidArgument, "A range's second value must differ from its first.", range.Second!.Span);
        if (second is null && !dimension.IsDimensionless)
            return Fail(DiagnosticCode.InvalidArgument, "A range of values with a unit needs its step: first, second..last, e.g. 0 m, 0.5 m..3 m.", range.Span);
        var span = b.Magnitude - a.Magnitude;
        if (span != 0 && Math.Sign(span) != Math.Sign(step))
            return Fail(DiagnosticCode.InvalidArgument, "A range's step goes away from its last value.", range.Span);

        // The last value counts when the step reaches it, to rounding (0, 0.1..1 has 11 values).
        var count = (long)Math.Floor(span / step + 1e-9) + 1;
        if (count > MatrixValue.MaxElements || count < 1)
            return Fail(DiagnosticCode.InvalidArgument, $"A range may have at most {MatrixValue.MaxElements:N0} values; this one has {count:N0}.", range.Span);
        _steps += (int)count;
        var values = Enumerable.Range(0, (int)count).Select(k => new Quantity(a.Magnitude + k * step, dimension));
        return new RangeValue(new MatrixValue((int)count, 1, values));
    }
}
