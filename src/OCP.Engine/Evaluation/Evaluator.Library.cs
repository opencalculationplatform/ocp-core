using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

// Mathcad's statistics, sorting and matrix-building functions: they take whole vectors and
// matrices (never element by element), keep units, and number rows and columns from ORIGIN.
public sealed partial class Evaluator
{
    private Value CallLibraryFunction(FunctionCall call, Value[] arguments, IScope scope)
    {
        var name = call.Name;
        switch (name)
        {
            case "mean" or "median" or "gmean" or "hmean" or "var" or "Var" or "stdev" or "Stdev":
                return Statistic(call, arguments);
            case "identity":
            {
                if (!Count(call, arguments, 1, 1))
                    return Failed;
                var errorsBefore = _diagnostics.Count;
                var n = WholeNumber(arguments[0], call.Arguments[0], "The size");
                if (_diagnostics.Count > errorsBefore)
                    return Failed;
                if (n < 1 || n * n > MatrixValue.MaxElements)
                    return Fail(DiagnosticCode.InvalidArgument, $"The size must be from 1 to {(int)Math.Sqrt(MatrixValue.MaxElements)}.", call.Arguments[0].Span);
                return new MatrixValue((int)n, (int)n, Enumerable.Range(0, (int)(n * n)).Select(i => Quantity.Dimensionless(i / n == i % n ? 1 : 0)));
            }
            case "augment" or "stack":
                return Join(call, arguments);
        }

        if (!Count(call, arguments, name is "csort" or "rsort" or "cross" ? 2 : name == "submatrix" ? 5 : 1, name is "csort" or "rsort" or "cross" ? 2 : name == "submatrix" ? 5 : 1))
            return Failed;
        if (AsMatrix(arguments[0]) is not { } m)
            return Fail(DiagnosticCode.InvalidArgument, $"'{name}' takes a vector or a matrix.", call.Arguments[0].Span);
        _steps += m.Elements.Count;

        switch (name)
        {
            case "sort":
            {
                if (!m.IsVector)
                    return Fail(DiagnosticCode.InvalidArgument, $"'sort' takes a vector, not {Size(m)}; csort and rsort sort a matrix by a column or a row.", call.Arguments[0].Span);
                if (!SameUnit(m.Elements, call.Arguments[0], "'sort'"))
                    return Failed;
                return new MatrixValue(m.Elements.Count, 1, m.Elements.OrderBy(e => e.Magnitude));
            }
            case "reverse":
                // The rows in reverse order (a vector's elements), as in Mathcad.
                return m.Rows == 1
                    ? m.Pick(1, m.Columns, Enumerable.Range(0, m.Columns).Reverse())
                    : m.Pick(m.Rows, m.Columns, Enumerable.Range(0, m.Rows).Reverse().SelectMany(r => Enumerable.Range(0, m.Columns).Select(c => r * m.Columns + c)));
            case "csort" or "rsort":
            {
                var byColumn = name == "csort";
                var errorsBefore = _diagnostics.Count;
                var origin = Origin(scope);
                var at = WholeNumber(arguments[1], call.Arguments[1], byColumn ? "The column number" : "The row number") - origin;
                if (_diagnostics.Count > errorsBefore)
                    return Failed;
                var count = byColumn ? m.Columns : m.Rows;
                if (at < 0 || at >= count)
                    return Fail(DiagnosticCode.InvalidArgument, $"The matrix has {count} {(byColumn ? "column" : "row")}(s), numbered from {origin}.", call.Arguments[1].Span);
                // The sort key's positions; texts sort by character code, values by size.
                var keyPositions = (byColumn ? Enumerable.Range(0, m.Rows).Select(r => r * m.Columns + (int)at) : Enumerable.Range(0, m.Columns).Select(c => (int)at * m.Columns + c)).ToList();
                List<int> order;
                if (keyPositions.All(p => m.TextAt(p) is not null))
                    order = Enumerable.Range(0, keyPositions.Count).OrderBy(i => m.TextAt(keyPositions[i]), StringComparer.Ordinal).ToList();
                else if (keyPositions.Any(p => m.TextAt(p) is not null))
                    return Fail(DiagnosticCode.InvalidArgument, $"'{name}' sorts by a {(byColumn ? "column" : "row")} of all values or all texts, not both.", call.Arguments[1].Span);
                else
                {
                    var keys = keyPositions.Select(p => m.Elements[p]).ToList();
                    if (!SameUnit(keys, call.Arguments[0], $"'{name}'"))
                        return Failed;
                    order = Enumerable.Range(0, keys.Count).OrderBy(i => keys[i].Magnitude).ToList();
                }
                return byColumn
                    ? m.Pick(m.Rows, m.Columns, order.SelectMany(r => Enumerable.Range(0, m.Columns).Select(c => r * m.Columns + c)))
                    : m.Pick(m.Rows, m.Columns, Enumerable.Range(0, m.Rows).SelectMany(r => order.Select(c => r * m.Columns + c)));
            }
            case "submatrix":
            {
                var errorsBefore = _diagnostics.Count;
                var origin = Origin(scope);
                var bounds = Enumerable.Range(1, 4).Select(i => WholeNumber(arguments[i], call.Arguments[i], "A row or column number") - origin).ToArray();
                if (_diagnostics.Count > errorsBefore)
                    return Failed;
                var (r0, r1, c0, c1) = (Math.Min(bounds[0], bounds[1]), Math.Max(bounds[0], bounds[1]), Math.Min(bounds[2], bounds[3]), Math.Max(bounds[2], bounds[3]));
                if (r0 < 0 || r1 >= m.Rows || c0 < 0 || c1 >= m.Columns)
                    return Fail(DiagnosticCode.InvalidArgument, $"The matrix is {Size(m)}; its rows and columns are numbered from {origin}.", call.Span);
                var (rows, columns) = ((int)(r1 - r0 + 1), (int)(c1 - c0 + 1));
                return m.Pick(rows, columns, Enumerable.Range(0, rows).SelectMany(r => Enumerable.Range(0, columns).Select(c => ((int)r0 + r) * m.Columns + (int)c0 + c)));
            }
            case "diag":
            {
                if (!m.IsVector)
                    return Fail(DiagnosticCode.InvalidArgument, $"'diag' takes a vector, not {Size(m)}.", call.Arguments[0].Span);
                var n = m.Elements.Count;
                if ((long)n * n > MatrixValue.MaxElements)
                    return Fail(DiagnosticCode.InvalidArgument, $"A matrix may hold at most {MatrixValue.MaxElements:N0} elements.", call.Span);
                return new MatrixValue(n, n, Enumerable.Range(0, n * n).Select(i => i / n == i % n ? m.Elements[i / n] : new Quantity(0, m.Elements[i / n].Dimension)));
            }
            case "tr":
            {
                if (!Uniform(m, call.Arguments[0], "a trace", out var dimension))
                    return Failed;
                return new Quantity(Enumerable.Range(0, m.Rows).Sum(i => m[i, i].Magnitude), dimension);
            }
            case "rank":
                return Quantity.Dimensionless(Rank(m));
            case "norme" or "norm1" or "normi":
            {
                if (!SameUnit(m.Elements, call.Arguments[0], $"'{name}'"))
                    return Failed;
                var dimension = m.Elements[0].Dimension;
                var value = name switch
                {
                    "norme" => Math.Sqrt(m.Elements.Sum(e => e.Magnitude * e.Magnitude)),
                    // Of a vector, as of a matrix: the largest column (norm1) or row (normi) sum of absolute values.
                    "norm1" when m.IsVector => m.Elements.Sum(e => Math.Abs(e.Magnitude)),
                    "normi" when m.IsVector => m.Elements.Max(e => Math.Abs(e.Magnitude)),
                    "norm1" => Enumerable.Range(0, m.Columns).Max(c => Enumerable.Range(0, m.Rows).Sum(r => Math.Abs(m[r, c].Magnitude))),
                    _ => Enumerable.Range(0, m.Rows).Max(r => Enumerable.Range(0, m.Columns).Sum(c => Math.Abs(m[r, c].Magnitude))),
                };
                return new Quantity(value, dimension);
            }
            default:   // cross
            {
                if (AsMatrix(arguments[1]) is not { } w || !m.IsVector || !w.IsVector || m.Elements.Count != 3 || w.Elements.Count != 3)
                    return Fail(DiagnosticCode.InvalidArgument, "'cross' takes two vectors of 3 elements.", call.Span);
                if (!SameUnit(m.Elements, call.Arguments[0], "'cross'") || !SameUnit(w.Elements, call.Arguments[1], "'cross'"))
                    return Failed;
                var (a, b) = (m.Elements, w.Elements);
                var dimension = a[0].Dimension.Multiply(b[0].Dimension);
                return new MatrixValue(3, 1, new[]
                {
                    a[1].Magnitude * b[2].Magnitude - a[2].Magnitude * b[1].Magnitude,
                    a[2].Magnitude * b[0].Magnitude - a[0].Magnitude * b[2].Magnitude,
                    a[0].Magnitude * b[1].Magnitude - a[1].Magnitude * b[0].Magnitude,
                }.Select(v => new Quantity(v, dimension)));
            }
        }
    }

    private bool Count(FunctionCall call, Value[] arguments, int min, int max)
    {
        if (arguments.Length >= min && arguments.Length <= max)
            return true;
        var expected = min == max ? $"{min} argument{(min == 1 ? "" : "s")}" : max == int.MaxValue ? $"at least {min} argument{(min == 1 ? "" : "s")}" : $"{min} to {max} arguments";
        Fail(DiagnosticCode.WrongArgumentCount, $"'{call.Name}' takes {expected} but was given {arguments.Length}.", call.Span);
        return false;
    }

    // A single value counts as a 1 × 1 matrix.
    private static MatrixValue? AsMatrix(Value value) => value switch
    {
        MatrixValue m => m,
        ScalarValue { Quantity: var q } => new MatrixValue(1, 1, [q]),
        _ => null,
    };

    // Values compared or added together must share one unit; a plain 0 takes the others'.
    private bool SameUnit(IReadOnlyList<Quantity> values, ExpressionNode at, string what)
    {
        var dimension = values.FirstOrDefault(v => v.Magnitude != 0 || !v.Dimension.IsDimensionless).Dimension;
        if (values.All(v => v.Dimension == dimension || (v.Magnitude == 0 && v.Dimension.IsDimensionless)))
            return true;
        Fail(DiagnosticCode.DimensionMismatch, $"{what} needs all its values in compatible units.", at.Span);
        return false;
    }

    // mean, median, gmean, hmean, var/Var (population/sample variance), stdev/Stdev: over every
    // element of every argument, in their shared unit (the variance in its square).
    private Value Statistic(FunctionCall call, Value[] arguments)
    {
        if (!Count(call, arguments, 1, int.MaxValue))
            return Failed;
        var values = new List<Quantity>();
        for (var i = 0; i < arguments.Length; i++)
        {
            if (AsMatrix(arguments[i]) is not { } m)
                return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes values, vectors and matrices.", call.Arguments[i].Span);
            values.AddRange(m.Elements);
        }
        _steps += values.Count;
        if (!SameUnit(values, call, $"'{call.Name}'"))
            return Failed;
        var dimension = values.FirstOrDefault(v => v.Magnitude != 0 || !v.Dimension.IsDimensionless).Dimension;
        var x = values.Select(v => v.Magnitude).ToArray();
        var n = x.Length;
        var sample = call.Name is "Var" or "Stdev";
        if (sample && n < 2)
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' (of a sample) needs at least 2 values.", call.Span);
        if (call.Name is "gmean" or "hmean" && x.Any(v => v <= 0))
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' needs values greater than 0.", call.Span);
        var mean = x.Average();
        var variance = x.Sum(v => (v - mean) * (v - mean)) / (sample ? n - 1 : n);
        return call.Name switch
        {
            "mean" => new Quantity(mean, dimension),
            "median" => new Quantity(Median(x), dimension),
            "gmean" => new Quantity(Math.Exp(x.Average(Math.Log)), dimension),
            "hmean" => new Quantity(n / x.Sum(v => 1 / v), dimension),
            "var" or "Var" => new Quantity(variance, dimension.Pow(2)),
            _ => new Quantity(Math.Sqrt(variance), dimension),
        };

        static double Median(double[] x)
        {
            var sorted = x.Order().ToArray();
            var middle = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        }
    }

    // augment: side by side (the same number of rows); stack: one above the other (the same number of columns).
    private Value Join(FunctionCall call, Value[] arguments)
    {
        if (!Count(call, arguments, 1, int.MaxValue))
            return Failed;
        var side = call.Name == "augment";
        var parts = new List<MatrixValue>();
        for (var i = 0; i < arguments.Length; i++)
        {
            if ((AsMatrix(arguments[i]) ?? (arguments[i] is TextValue text ? MatrixValue.FromCells(1, 1, [text]) : null)) is not { } m)
                return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes values, texts, vectors and matrices.", call.Arguments[i].Span);
            if (parts.Count > 0 && (side ? m.Rows != parts[0].Rows : m.Columns != parts[0].Columns))
                return Fail(DiagnosticCode.InvalidArgument,
                    side ? $"'augment' puts matrices side by side, so they need the same number of rows: {parts[0].Rows} and {m.Rows}."
                         : $"'stack' puts matrices one above the other, so they need the same number of columns: {parts[0].Columns} and {m.Columns}.", call.Arguments[i].Span);
            parts.Add(m);
        }
        var rows = side ? parts[0].Rows : parts.Sum(p => p.Rows);
        var columns = side ? parts.Sum(p => p.Columns) : parts[0].Columns;
        if ((long)rows * columns > MatrixValue.MaxElements)
            return Fail(DiagnosticCode.InvalidArgument, $"A matrix may hold at most {MatrixValue.MaxElements:N0} elements.", call.Span);
        _steps += rows * columns;
        var cells = side
            ? Enumerable.Range(0, rows).SelectMany(r => parts.SelectMany(p => Enumerable.Range(0, p.Columns).Select(c => p.Cell(r, c))))
            : parts.SelectMany(p => Enumerable.Range(0, p.Elements.Count).Select(i => p.Cell(i)));
        return MatrixValue.FromCells(rows, columns, cells);
    }

    // The number of independent rows: Gaussian elimination with each column's own scale.
    private static int Rank(MatrixValue m)
    {
        var a = new double[m.Rows, m.Columns];
        for (var r = 0; r < m.Rows; r++)
            for (var c = 0; c < m.Columns; c++)
                a[r, c] = m[r, c].Magnitude;
        var rank = 0;
        for (var c = 0; c < m.Columns && rank < m.Rows; c++)
        {
            var scale = Enumerable.Range(0, m.Rows).Max(r => Math.Abs(a[r, c]));
            var pivot = Enumerable.Range(rank, m.Rows - rank).MaxBy(r => Math.Abs(a[r, c]));
            if (scale == 0 || Math.Abs(a[pivot, c]) <= 1e-12 * scale)
                continue;
            for (var k = 0; k < m.Columns; k++)
                (a[rank, k], a[pivot, k]) = (a[pivot, k], a[rank, k]);
            for (var r = rank + 1; r < m.Rows; r++)
            {
                var factor = a[r, c] / a[rank, c];
                for (var k = c; k < m.Columns; k++)
                    a[r, k] -= factor * a[rank, k];
            }
            rank++;
        }
        return rank;
    }
}
