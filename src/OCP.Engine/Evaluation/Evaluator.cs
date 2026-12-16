using OCP.Core.Formatting;
using System.Runtime.CompilerServices;
using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

/// <summary>
/// Interprets an expression tree with dimensional analysis. Input is only ever walked as
/// data: nothing is compiled or executed. All problems found in one expression are
/// reported together, e.g. every undefined variable rather than just the first.
/// </summary>
/// <remarks>
/// <para>
/// Dimension rules: '+' and '-' need equal dimensions; '*' and '/' combine them; '^' needs a
/// dimensionless exponent, and a base with a dimension needs a rational exponent so that
/// (4 m^2)^0.5 is exactly 2 m. Comparisons need equal dimensions and give 1 or 0;
/// <c>==</c> and <c>!=</c> treat values within a relative <see cref="EqualityTolerance"/>
/// as equal, so 0.1 + 0.2 == 0.3 holds.
/// </para>
/// <para>
/// Text ("OK"), as Mathcad's strings: <c>==</c> and <c>!=</c> compare it exactly, <c>&lt;</c> and
/// <c>&gt;</c> alphabetically (by character code); it takes no arithmetic and has no unit.
/// </para>
/// <para>
/// As in Mathcad, a built-in function of single values (sqrt, sin, ln, …) given a matrix is
/// applied to each element, and a vector (not square) is raised to a power element by element.
/// </para>
/// <para>
/// Vectorize, as Mathcad's arrow: inside <c>vectorize(…)</c> every operation on matrices
/// works element by element (products, quotients, powers, comparisons, functions), and a
/// single value goes with every element. Matrices combined there need the same size.
/// </para>
/// <para>
/// Logic and conditions, as in Mathcad: a condition is a number without a unit, true when
/// not 0. ∧, ∨ and ¬ give 1 or 0 and evaluate their right side only when needed; a chain
/// a &lt; b &lt; c holds when every comparison does; if(…) evaluates only the branch taken.
/// </para>
/// <para>
/// Matrices: elements are quantities with their own units. '+' and '-' work element by
/// element on matrices of the same size; a number times a matrix scales it; a matrix times a
/// matrix is the matrix product (each sum of products needs one dimension); two vectors of
/// the same length multiply to their dot product. Indices count from 0, as Mathcad's default
/// ORIGIN does: v[0] is the first element.
/// </para>
/// <para>
/// Limits: user-function calls nest at most <see cref="MaxCallDepth"/> deep and one
/// evaluation visits at most <see cref="MaxSteps"/> nodes (matrix elements count as steps),
/// so input cannot hang the app.
/// </para>
/// </remarks>
public sealed partial class Evaluator
{
    public const int MaxCallDepth = 64;
    public const int MaxSteps = 1_000_000;
    public const double EqualityTolerance = 1e-12;

    private static readonly ScalarValue Failed = new(Quantity.Dimensionless(double.NaN));

    private List<Diagnostic> _diagnostics = [];
    private int _steps;
    private int _callDepth;
    private Diagnostic? _abort;

    // Inside vectorize(…): operations on matrices work element by element.
    private int _elementWise;

    private Evaluator()
    {
    }

    public static EvaluationResult Evaluate(ExpressionNode expression, IReadOnlyDictionary<string, Quantity> variables) =>
        Evaluate(expression, DictionaryScope.FromVariables(variables));

    public static EvaluationResult Evaluate(ExpressionNode expression, IScope scope) => Evaluate(expression, scope, null);

    /// <param name="randomKey">What seeds rnd, runif and rnorm: the line as written, so its random values stay the same.</param>
    public static EvaluationResult Evaluate(ExpressionNode expression, IScope scope, string? randomKey)
    {
        var evaluator = new Evaluator { _randomKey = randomKey };
        var value = evaluator.Visit(expression, scope);

        // Limits abort the whole evaluation and are reported once, at the expression,
        // because the node that hit them may lie inside a function body on another line.
        if (evaluator._abort is { } abort)
            return EvaluationResult.Failure(abort with { Span = expression.Span });

        if (evaluator._diagnostics.Count > 0)
            return EvaluationResult.Failure(evaluator._diagnostics);

        var finite = value switch
        {
            ScalarValue scalar => double.IsFinite(scalar.Quantity.Magnitude),
            MatrixValue matrix => Enumerable.Range(0, matrix.Elements.Count).All(i => matrix.TextAt(i) is not null || double.IsFinite(matrix.Elements[i].Magnitude) && double.IsFinite(matrix.Imaginary(i))),
            TextValue => true,
            ComplexValue complex => double.IsFinite(complex.Re) && double.IsFinite(complex.Im),
            RangeValue => true,
            _ => false,
        };
        if (!finite)
        {
            return EvaluationResult.Failure(new Diagnostic(
                DiagnosticCode.NonFiniteResult,
                value is MatrixValue ? "An element of the result is not a finite real number." : "The result is not a finite real number.",
                expression.Span));
        }

        return EvaluationResult.Success(value);
    }

    // Returns Failed for any sub-expression that produced a diagnostic, so evaluation can
    // continue and collect further diagnostics without reporting knock-on errors.
    private Value Visit(ExpressionNode node, IScope scope)
    {
        if (_abort is not null)
            return Failed;

        if (++_steps > MaxSteps)
            return Abort(DiagnosticCode.EvaluationTooComplex, $"The calculation needs more than {MaxSteps:N0} steps and was stopped.");

        // Function calls can nest bodies inside bodies; stop cleanly before the stack runs out.
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return Abort(DiagnosticCode.ExpressionTooDeep, "The calculation is nested too deeply to evaluate.");

        switch (node)
        {
            case NumberLiteral literal:
                return Quantity.Dimensionless(literal.Value);

            case RangeLiteral range:
                return VisitRange(range, scope);

            case ImaginaryLiteral imaginary:
                return ComplexOf(new System.Numerics.Complex(0, imaginary.Value), default);

            case TextLiteral text:
                return new TextValue(text.Text);

            case QuantityLiteral literal:
                return Quantity.Of(literal.Number, literal.Unit);

            case VariableReference reference:
                return VisitReference(reference, scope);

            case UnaryExpression { Operator: UnaryOperator.Not } not:
            {
                var operand = Condition(not.Operand, scope);
                return operand is null ? Failed : Quantity.Dimensionless(operand.Value ? 0 : 1);
            }

            case UnaryExpression unary:
            {
                var operand = Visit(unary.Operand, scope);
                if (operand is TextValue)
                    return Fail(DiagnosticCode.InvalidArgument, "A text cannot take a sign.", unary.Span);
                if (operand is MatrixValue { HasTexts: true })
                    return Fail(DiagnosticCode.InvalidArgument, TextMatrixMessage, unary.Span);
                if (unary.Operator != UnaryOperator.Negate)
                    return operand;
                return operand switch
                {
                    ScalarValue scalar => scalar.Quantity with { Magnitude = -scalar.Quantity.Magnitude },
                    MatrixValue { HasComplex: true } complexMatrix => MatrixValue.FromCells(complexMatrix.Rows, complexMatrix.Columns,
                        Enumerable.Range(0, complexMatrix.Elements.Count).Select(i => ComplexOf(-new System.Numerics.Complex(complexMatrix.Elements[i].Magnitude, complexMatrix.Imaginary(i)), complexMatrix.Elements[i].Dimension))),
                    MatrixValue matrix => Map(matrix, q => q with { Magnitude = -q.Magnitude }),
                    ComplexValue complex => new ComplexValue(-complex.Re, -complex.Im, complex.Dimension),
                    _ => operand,
                };
            }

            case BinaryExpression { Operator: BinaryOperator.And or BinaryOperator.Or } logic:
                return VisitLogic(logic, scope);

            case BinaryExpression binary:
                return VisitBinaryChain(binary, scope);

            case ConditionalExpression conditional:
                return VisitConditional(conditional, scope);

            case FunctionCall call:
                return VisitCall(call, scope);

            case MatrixLiteral matrix:
                return VisitMatrix(matrix, scope);

            case IndexExpression index:
                return VisitIndex(index, scope);

            case SumExpression sum:
                return VisitSum(sum, scope);

            case IntegralExpression integral:
                return VisitIntegral(integral, scope);

            default:
                throw new InvalidOperationException($"Unhandled expression node {node.GetType().Name}.");
        }
    }

    // --- Logic and conditions -----------------------------------------------------------

    private Value VisitLogic(BinaryExpression logic, IScope scope)
    {
        if (Condition(logic.Left, scope) is not { } left)
            return Failed;
        // The left side decides: false ∧ …, true ∨ …
        if (left == (logic.Operator == BinaryOperator.Or))
            return Quantity.Dimensionless(left ? 1 : 0);
        return Condition(logic.Right, scope) is { } right ? Quantity.Dimensionless(right ? 1 : 0) : Failed;
    }

    private Value VisitConditional(ConditionalExpression conditional, IScope scope)
    {
        foreach (var branch in conditional.Branches)
        {
            switch (Condition(branch.Condition, scope))
            {
                case null:
                    return Failed;
                case true:
                    return Visit(branch.Value, scope);
            }
        }
        if (conditional.Otherwise is { } otherwise)
            return Visit(otherwise, scope);
        return Fail(DiagnosticCode.InvalidArgument, "No condition holds, and there is no 'otherwise' value to give instead.", conditional.Span);
    }

    // True when the value is not 0; null (with a diagnostic) when it is not a number without a unit.
    private bool? Condition(ExpressionNode node, IScope scope)
    {
        var errorsBefore = _diagnostics.Count;
        var value = Visit(node, scope);
        if (_diagnostics.Count > errorsBefore || _abort is not null)
            return null;
        if (value is not ScalarValue { Quantity: var q } || !q.Dimension.IsDimensionless || double.IsNaN(q.Magnitude))
        {
            Fail(DiagnosticCode.InvalidArgument, "A condition must be a single number without a unit, such as a comparison a < b.", node.Span);
            return null;
        }
        return q.Magnitude != 0;
    }

    private Value VisitReference(VariableReference reference, IScope scope)
    {
        switch (scope.Lookup(reference.Name))
        {
            case VariableBinding { Value: RangeValue range }:
                return range.Values;   // where a line is not calculated for each value: the vector of them
            case VariableBinding variable:
                return variable.Value;
            case FunctionBinding:
            case NativeFunctionBinding:
                return Fail(DiagnosticCode.FunctionUsedAsValue, $"'{reference.Name}' is a function; call it with arguments, e.g. {reference.Name}(…).", reference.Span);
            case TableBinding table:
                return Fail(DiagnosticCode.FunctionUsedAsValue, $"'{reference.Name}' is a table; ask it for a value by row and column, e.g. {table.Table.Usage}.", reference.Span);
            case PythonBinding python:
                return Fail(DiagnosticCode.FunctionUsedAsValue, $"'{reference.Name}' is a Python function; call it with arguments: {python.Function.Usage}.", reference.Span);
        }

        if (BuiltIns.Constants.TryGetValue(reference.Name, out var constant))
            return Quantity.Dimensionless(constant);

        if (BuiltIns.Functions.ContainsKey(reference.Name))
            return Fail(DiagnosticCode.FunctionUsedAsValue, $"'{reference.Name}' is a function; call it with arguments, e.g. {reference.Name}(…).", reference.Span);

        var hint = UnitCatalog.Contains(reference.Name)
            ? $" '{reference.Name}' is a unit; units follow a number, e.g. 1 {reference.Name}."
            : string.Empty;
        return Fail(DiagnosticCode.UndefinedVariable, $"'{reference.Name}' is not defined.{hint}", reference.Span);
    }

    // --- Matrices ---------------------------------------------------------------------

    private Value VisitMatrix(MatrixLiteral literal, IScope scope)
    {
        var errorsBefore = _diagnostics.Count;
        // Single values and texts: a table may hold section names beside their sizes.
        var elements = new List<Value>();
        foreach (var element in literal.Rows.SelectMany(row => row))
        {
            var value = Visit(element, scope);
            if (value is not (ScalarValue or TextValue or ComplexValue))
            {
                Fail(DiagnosticCode.InvalidArgument, "A matrix element must be a single value or a text, not a matrix.", element.Span);
                continue;
            }
            elements.Add(value);
        }
        if (_diagnostics.Count > errorsBefore || _abort is not null)
            return Failed;
        return MatrixValue.FromCells(literal.Rows.Count, literal.Rows[0].Count, elements);
    }

    private Value VisitIndex(IndexExpression index, IScope scope)
    {
        var errorsBefore = _diagnostics.Count;
        var target = Visit(index.Target, scope);
        if (target is WorkbookValue workbook)
            return ReadWorkbook(index, workbook, scope);
        var origin = Origin(scope);
        var positions = new int[index.Indices.Count];
        for (var i = 0; i < positions.Length; i++)
            positions[i] = IndexValue(Visit(index.Indices[i], scope), index.Indices[i], origin);
        if (_diagnostics.Count > errorsBefore || _abort is not null)
            return Failed;

        if (target is not MatrixValue matrix)
            return Fail(DiagnosticCode.InvalidArgument, "Only a matrix or a vector can be indexed.", index.Target.Span);

        int row, column;
        if (positions.Length == 1)
        {
            if (!matrix.IsVector)
                return Fail(DiagnosticCode.InvalidArgument, $"This is a {matrix.Rows} × {matrix.Columns} matrix; give a row and a column, e.g. M[0, 1].", index.Span);
            (row, column) = matrix.Columns == 1 ? (positions[0], 0) : (0, positions[0]);
        }
        else
        {
            (row, column) = (positions[0], positions[1]);
        }

        if (row >= matrix.Rows || column >= matrix.Columns)
        {
            var size = matrix.IsVector ? $"{Math.Max(matrix.Rows, matrix.Columns)} elements, numbered from {origin}" : $"{matrix.Rows} × {matrix.Columns}, numbered from {origin}";
            return Fail(DiagnosticCode.InvalidArgument, $"The index is outside the matrix ({size}).", index.Span);
        }
        return matrix.Cell(row, column);
    }

    // excel["Results!B7"]: a cell or range of a component's workbook.
    private Value ReadWorkbook(IndexExpression index, WorkbookValue workbook, IScope scope)
    {
        if (index.Indices.Count != 1 || Visit(index.Indices[0], scope) is not TextValue { Text: var address })
            return _diagnostics.Count > 0 ? Failed : Fail(DiagnosticCode.InvalidArgument, "A workbook takes a cell as a text, such as excel[\"Results!B7\"].", index.Span);
        try
        {
            return workbook.Read(address);
        }
        catch (WorkbookReadException e)
        {
            return Fail(DiagnosticCode.InvalidArgument, e.Message, index.Span);
        }
    }

    /// <summary>
    /// The number of the first element, as Mathcad's ORIGIN: 0 unless ORIGIN is defined (as a
    /// worksheet setting, or by the worksheet) as 0 or 1.
    /// </summary>
    public const string OriginName = "ORIGIN";

    internal static int Origin(IScope scope) =>
        scope.Lookup(OriginName) is VariableBinding { Value: ScalarValue { Quantity: { Magnitude: 1, Dimension.IsDimensionless: true } } } ? 1 : 0;

    // A matrix index: a whole, dimensionless number from the origin up; the position from 0.
    private int IndexValue(Value value, ExpressionNode at, int origin)
    {
        if (value is not ScalarValue { Quantity: var q } || !q.Dimension.IsDimensionless || q.Magnitude < origin || q.Magnitude != Math.Floor(q.Magnitude) || q.Magnitude > int.MaxValue)
        {
            if (!ReferenceEquals(value, Failed))
                Fail(DiagnosticCode.InvalidArgument, $"An index must be a whole number from {origin} up, without a unit.", at.Span);
            return 0;
        }
        return (int)q.Magnitude - origin;
    }

    private MatrixValue Map(MatrixValue matrix, Func<Quantity, Quantity> change)
    {
        _steps += matrix.Elements.Count;
        return new MatrixValue(matrix.Rows, matrix.Columns, matrix.Elements.Select(change));
    }

    // --- Sums and integrals -----------------------------------------------------------

    /// <summary>Most terms one sum may add up.</summary>
    public const int MaxSumTerms = 100_000;

    private Value VisitSum(SumExpression sum, IScope scope)
    {
        var errorsBefore = _diagnostics.Count;
        var lower = WholeNumber(Visit(sum.Lower, scope), sum.Lower, "The first value of a sum's index");
        var upper = WholeNumber(Visit(sum.Upper, scope), sum.Upper, "The last value of a sum's index");
        if (_diagnostics.Count > errorsBefore || _abort is not null)
            return Failed;
        if (upper < lower)
            return Quantity.Dimensionless(0);   // an empty sum
        if (upper - lower + 1 > MaxSumTerms)
            return Fail(DiagnosticCode.EvaluationTooComplex, $"A sum may add at most {MaxSumTerms:N0} terms; this one has {upper - lower + 1:N0}.", sum.Span);

        // Adding the terms reuses '+', so their units must agree and matrices add element by element.
        var add = new BinaryExpression(BinaryOperator.Add, sum.Body, sum.Body, sum.Span, sum.Span);
        Value? total = null;
        var failed = false;
        for (var i = lower; i <= upper && !failed && _abort is null; i++)
        {
            var locals = new Dictionary<string, Binding>(StringComparer.Ordinal) { [sum.Index] = new VariableBinding(Quantity.Dimensionless(i)) };
            var before = _diagnostics.Count;
            var term = Visit(sum.Body, new LayeredScope(scope, locals));
            if (_diagnostics.Count > before)
                return Failed;
            total = total is null ? term : Apply(add, total, term, ref failed);
        }
        return failed || _abort is not null ? Failed : total!;
    }

    private long WholeNumber(Value value, ExpressionNode at, string what)
    {
        if (value is not ScalarValue { Quantity: var q } || !q.Dimension.IsDimensionless || q.Magnitude != Math.Floor(q.Magnitude) || Math.Abs(q.Magnitude) > 1e15)
        {
            if (!ReferenceEquals(value, Failed))
                Fail(DiagnosticCode.InvalidArgument, $"{what} must be a whole number without a unit.", at.Span);
            return 0;
        }
        return (long)q.Magnitude;
    }

    /// <summary>Relative accuracy an integral is computed to.</summary>
    public const double IntegralTolerance = 1e-10;

    /// <summary>Most pieces the integration interval is split into before giving up.</summary>
    public const int MaxIntegralIntervals = 500;

    // Gauss–Kronrod 7/15 nodes and weights on [-1, 1]: the 15-point rule gives the value,
    // the difference from the embedded 7-point Gauss rule estimates its error.
    private static readonly double[] KronrodNodes =
    [
        0.991455371120812639, 0.949107912342758525, 0.864864423359769073, 0.741531185599394440,
        0.586087235467691130, 0.405845151377397167, 0.207784955007898468, 0.000000000000000000,
    ];
    private static readonly double[] KronrodWeights =
    [
        0.022935322010529225, 0.063092092629978553, 0.104790010322250184, 0.140653259715525919,
        0.169004726639267903, 0.190350578064785410, 0.204432940075298892, 0.209482141084727828,
    ];
    private static readonly double[] GaussWeights = [0.129484966168869693, 0.279705391489276668, 0.381830050505118945, 0.417959183673469388];

    /// <summary>
    /// A definite integral by adaptive Gauss–Kronrod quadrature: the interval is halved where
    /// the error estimate is largest until the total estimate is within
    /// <see cref="IntegralTolerance"/> of the value. Infinite bounds and integrands that do
    /// not converge (singularities) are reported rather than approximated silently.
    /// </summary>
    private Value VisitIntegral(IntegralExpression integral, IScope scope)
    {
        var errorsBefore = _diagnostics.Count;
        var lowerValue = Visit(integral.Lower, scope);
        var upperValue = Visit(integral.Upper, scope);
        if (_diagnostics.Count > errorsBefore || _abort is not null)
            return Failed;
        if (lowerValue is not ScalarValue { Quantity: var a } || upperValue is not ScalarValue { Quantity: var b })
            return Fail(DiagnosticCode.InvalidArgument, "The bounds of an integral must be single values.", integral.Span);
        if (a.Dimension != b.Dimension)
            return Fail(DiagnosticCode.DimensionMismatch, $"The bounds of an integral must have compatible units, but they are {Describe(a.Dimension)} and {Describe(b.Dimension)}.", integral.Span);
        if (!double.IsFinite(a.Magnitude) || !double.IsFinite(b.Magnitude))
            return Fail(DiagnosticCode.InvalidArgument, "Integrals over infinite ranges are not supported; use finite bounds.", integral.Span);
        if (a.Magnitude == b.Magnitude)
            return Quantity.Dimensionless(0);

        Dimension? integrandDimension = null;
        var evaluationFailed = false;
        double F(double x)
        {
            if (evaluationFailed)
                return double.NaN;
            var locals = new Dictionary<string, Binding>(StringComparer.Ordinal) { [integral.Variable] = new VariableBinding(new Quantity(x, a.Dimension)) };
            var before = _diagnostics.Count;
            var value = Visit(integral.Integrand, new LayeredScope(scope, locals));
            if (_diagnostics.Count > before || _abort is not null)
            {
                evaluationFailed = true;
                return double.NaN;
            }
            if (value is not ScalarValue { Quantity: var q })
            {
                evaluationFailed = true;
                Fail(DiagnosticCode.InvalidArgument, "The integrand must be a single value, not a matrix.", integral.Integrand.Span);
                return double.NaN;
            }
            if (integrandDimension is { } d && d != q.Dimension)
            {
                evaluationFailed = true;
                Fail(DiagnosticCode.DimensionMismatch, "The integrand's unit changes along the interval.", integral.Integrand.Span);
                return double.NaN;
            }
            integrandDimension = q.Dimension;
            return q.Magnitude;
        }

        // Each piece: its bounds, value and error estimate; split the worst until accurate.
        var pieces = new List<(double From, double To, double Value, double Error)> { Kronrod(F, a.Magnitude, b.Magnitude) };
        while (!evaluationFailed && _abort is null)
        {
            var total = pieces.Sum(p => p.Value);
            var error = pieces.Sum(p => p.Error);
            if (!double.IsFinite(total))
                return Fail(DiagnosticCode.NonFiniteResult, "The integrand is not finite somewhere in the interval.", integral.Integrand.Span);
            if (error <= Math.Max(IntegralTolerance * Math.Abs(total), 1e-300))
                return new Quantity(total, (integrandDimension ?? default).Multiply(a.Dimension));
            if (pieces.Count >= MaxIntegralIntervals)
                return Fail(DiagnosticCode.NonFiniteResult, $"The integral did not converge (estimated error {error:G3} on {total:G6}); the integrand may be singular or oscillate in the interval.", integral.Span);

            var worst = pieces.IndexOf(pieces.MaxBy(p => p.Error));
            var piece = pieces[worst];
            var middle = (piece.From + piece.To) / 2;
            pieces[worst] = Kronrod(F, piece.From, middle);
            pieces.Add(Kronrod(F, middle, piece.To));
        }
        return Failed;
    }

    private static (double From, double To, double Value, double Error) Kronrod(Func<double, double> f, double from, double to)
    {
        var center = (from + to) / 2;
        var half = (to - from) / 2;
        var centerValue = f(center);
        var kronrod = KronrodWeights[7] * centerValue;
        var gauss = GaussWeights[3] * centerValue;
        for (var i = 0; i < 7; i++)
        {
            var dx = half * KronrodNodes[i];
            var sum = f(center - dx) + f(center + dx);
            kronrod += KronrodWeights[i] * sum;
            if (i % 2 == 1)
                gauss += GaussWeights[i / 2] * sum;
        }
        return (from, to, kronrod * half, Math.Abs((kronrod - gauss) * half));
    }

    // --- Matrix functions -------------------------------------------------------------

    /// <summary>Functions that take a matrix: transpose(M), det(M), rows(M), cols(M), length(v), last(v), matrow(M, i), matcol(M, j).</summary>
    public static IReadOnlySet<string> MatrixFunctions { get; } = new HashSet<string>(StringComparer.Ordinal) { "transpose", "det", "rows", "cols", "length", "last", "matrow", "matcol" };

    // format("D9:D{0}", 10): the values written into a text, as Mathcad does.
    private Value Format(FunctionCall call, Value[] arguments)
    {
        if (arguments.Length == 0 || arguments[0] is not TextValue { Text: var text })
            return Fail(DiagnosticCode.InvalidArgument, "'format' takes a text, then the values to write into it.", call.Span);
        for (var i = 1; i < arguments.Length; i++)
        {
            var written = arguments[i] switch
            {
                ScalarValue { Quantity.Magnitude: var number } => number.ToString("G15", System.Globalization.CultureInfo.InvariantCulture),
                TextValue { Text: var value } => value,
                _ => null,
            };
            if (written is null)
                return Fail(DiagnosticCode.InvalidArgument, "'format' writes single values and texts.", call.Arguments[i].Span);
            text = text.Replace($"{{{i - 1}}}", written, StringComparison.Ordinal);
        }
        return new TextValue(text);
    }

    // One row or column of a matrix, numbered like an index (see ORIGIN).
    private Value RowOrColumn(FunctionCall call, Value[] arguments, IScope scope)
    {
        var isRow = call.Name == "matrow";
        var part = isRow ? "row" : "column";
        if (arguments.Length != 2)
            return Fail(DiagnosticCode.WrongArgumentCount, $"'{call.Name}' takes a matrix and a {part} number, but was given {arguments.Length} argument(s).", call.Span);
        if (arguments[0] is not MatrixValue m)
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes a matrix or a vector.", call.Arguments[0].Span);

        var errorsBefore = _diagnostics.Count;
        var origin = Origin(scope);
        var position = WholeNumber(arguments[1], call.Arguments[1], $"The {part} number") - origin;
        if (_diagnostics.Count > errorsBefore)
            return Failed;
        var count = isRow ? m.Rows : m.Columns;
        if (position < 0 || position >= count)
            return Fail(DiagnosticCode.InvalidArgument, $"The matrix has {count} {part}(s), numbered from {origin}.", call.Arguments[1].Span);

        var at = (int)position;
        _steps += isRow ? m.Columns : m.Rows;
        return isRow
            ? m.Pick(1, m.Columns, Enumerable.Range(0, m.Columns).Select(c => at * m.Columns + c))
            : m.Pick(m.Rows, 1, Enumerable.Range(0, m.Rows).Select(r => r * m.Columns + at));
    }

    private Value CallMatrixFunction(FunctionCall call, Value[] arguments, IScope scope)
    {
        if (call.Name is "matrow" or "matcol")
            return RowOrColumn(call, arguments, scope);
        if (arguments.Length != 1)
            return Fail(DiagnosticCode.WrongArgumentCount, $"'{call.Name}' takes 1 argument but was given {arguments.Length}.", call.Span);
        if (arguments[0] is not MatrixValue m)
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes a matrix or a vector.", call.Arguments[0].Span);

        switch (call.Name)
        {
            case "transpose":
                _steps += m.Elements.Count;
                return m.Pick(m.Columns, m.Rows, Enumerable.Range(0, m.Columns).SelectMany(c => Enumerable.Range(0, m.Rows).Select(r => r * m.Columns + c)));
            case "rows":
                return Quantity.Dimensionless(m.Rows);
            case "cols":
                return Quantity.Dimensionless(m.Columns);
            // As in Mathcad, of a vector: its number of elements, and the index of its last one.
            case "length" or "last" when m.Rows != 1 && m.Columns != 1:
                return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes a vector, not {Size(m)}.", call.Arguments[0].Span);
            case "length":
                return Quantity.Dimensionless(m.Elements.Count);
            case "last":
                return Quantity.Dimensionless(Origin(scope) + m.Elements.Count - 1);
            default:
            {
                if (m.HasComplex)
                    return ComplexDeterminant(call, m);
                if (!Uniform(m, call, "a determinant", out var dimension))
                    return Failed;
                var (determinant, _) = Decompose(m);
                return new Quantity(determinant, dimension.Pow(new Rational(m.Rows, 1)));
            }
        }
    }

    // det and inverse need a square matrix whose elements share one unit.
    private bool Uniform(MatrixValue m, ExpressionNode at, string what, out Dimension dimension)
    {
        dimension = m.Elements[0].Dimension;
        if (m.Rows != m.Columns)
        {
            Fail(DiagnosticCode.InvalidArgument, $"{char.ToUpperInvariant(what[0])}{what[1..]} needs a square matrix, not {Size(m)}.", at.Span);
            return false;
        }
        var first = dimension;
        if (m.Elements.Any(e => e.Dimension != first))
        {
            Fail(DiagnosticCode.DimensionMismatch, $"{char.ToUpperInvariant(what[0])}{what[1..]} needs every element in the same unit.", at.Span);
            return false;
        }
        return true;
    }

    // Gaussian elimination with partial pivoting: the determinant, and the inverse (null when singular).
    private (double Determinant, double[,]? Inverse) Decompose(MatrixValue m)
    {
        var n = m.Rows;
        _steps += n * n * n;
        var a = new double[n, 2 * n];
        var scale = m.Elements.Max(e => Math.Abs(e.Magnitude));
        for (var r = 0; r < n; r++)
        {
            for (var c = 0; c < n; c++)
                a[r, c] = m[r, c].Magnitude;
            a[r, n + r] = 1;
        }

        var determinant = 1.0;
        for (var c = 0; c < n; c++)
        {
            var pivot = Enumerable.Range(c, n - c).MaxBy(r => Math.Abs(a[r, c]));
            if (Math.Abs(a[pivot, c]) <= 1e-14 * scale)
                return (0, null);
            if (pivot != c)
            {
                determinant = -determinant;
                for (var k = 0; k < 2 * n; k++)
                    (a[c, k], a[pivot, k]) = (a[pivot, k], a[c, k]);
            }
            determinant *= a[c, c];
            var p = a[c, c];
            for (var k = 0; k < 2 * n; k++)
                a[c, k] /= p;
            for (var r = 0; r < n; r++)
            {
                if (r == c || a[r, c] == 0)
                    continue;
                var factor = a[r, c];
                for (var k = 0; k < 2 * n; k++)
                    a[r, k] -= factor * a[c, k];
            }
        }

        var inverse = new double[n, n];
        for (var r = 0; r < n; r++)
        {
            for (var c = 0; c < n; c++)
                inverse[r, c] = a[r, n + c];
        }
        return (determinant, inverse);
    }

    // M^n for a whole n: repeated products; M^-1 (and M^-n) the inverse.
    private Value MatrixPower(BinaryExpression node, MatrixValue m, Quantity exponent, ref bool failed)
    {
        // A vector, which is not square, is raised to a power element by element, as Mathcad
        // Prime does (Base_Plate2: √(e² + f²) of vectors e and f).
        if (m.IsVector && m.Rows != m.Columns)
            return ElementWise(node, m, new MatrixValue(m.Rows, m.Columns, Enumerable.Repeat(exponent, m.Elements.Count)), ref failed);
        if (!exponent.Dimension.IsDimensionless || exponent.Magnitude != Math.Floor(exponent.Magnitude) || Math.Abs(exponent.Magnitude) > 64)
            return MatrixFail(ref failed, node, "A matrix can only be raised to a whole power from -64 to 64 (-1 is the inverse).");
        if (!Uniform(m, node, "a matrix power", out var dimension))
        {
            failed = true;
            return Failed;
        }

        var n = (int)exponent.Magnitude;
        var basis = m;
        if (n < 0)
        {
            var (_, inverse) = Decompose(m);
            if (inverse is null)
                return MatrixFail(ref failed, node, "The matrix is singular (its determinant is 0), so it has no inverse.");
            var size = m.Rows;
            var inverseDimension = dimension.Pow(new Rational(-1, 1));
            basis = new MatrixValue(size, size, Enumerable.Range(0, size * size).Select(i => new Quantity(inverse[i / size, i % size], inverseDimension)));
            n = -n;
        }
        if (n == 0)
            return new MatrixValue(m.Rows, m.Rows, Enumerable.Range(0, m.Rows * m.Rows).Select(i => Quantity.Dimensionless(i / m.Rows == i % m.Rows ? 1 : 0)));

        Value result = basis;
        for (var i = 1; i < n && !failed; i++)
            result = Multiply(node, (MatrixValue)result, basis, ref failed);
        return result;
    }

    // --- Calls ------------------------------------------------------------------------

    private Value VisitCall(FunctionCall call, IScope scope)
    {
        if (ExpressionFunctions.Contains(call.Name) && scope.Lookup(call.Name) is null)
            return VisitExpressionFunction(call, scope);
        if (OdeFunctions.Contains(call.Name) && scope.Lookup(call.Name) is null)
            return VisitOde(call, scope);
        if (call.Name == "derivative" && scope.Lookup(call.Name) is null)
            return VisitDerivative(call, scope);
        if (call.Name is "expand" or "factor" && call.Arguments.Count == 1 && scope.Lookup(call.Name) is null)
            return Visit(call.Arguments[0], scope);
        if (call.Name == "float" && call.Arguments.Count is 1 or 2 && scope.Lookup(call.Name) is null)
            return Visit(call.Arguments[0], scope);   // with =, simply its value
        if (call.Name is "series" or "collect" or "parfrac" or "assume" && scope.Lookup(call.Name) is null)
            return Fail(DiagnosticCode.InvalidArgument, $"{call.Name} gives its answer with →: {call.Name}(…) →.", call.Span);
        if (call.Name == "substitute" && scope.Lookup(call.Name) is null)
            return Fail(DiagnosticCode.InvalidArgument, "substitute gives its answer with →: substitute(a·x², x = 2) → 4·a.", call.Span);
        if (call.Name is "limit" or "antiderivative" && scope.Lookup(call.Name) is null)
            return Fail(DiagnosticCode.InvalidArgument, call.Name == "limit"
                ? "A limit gives its answer with →: lim x→0 sin(x)/x → 1."
                : "An integral without limits gives its formula with →; give it limits for a value with =.", call.Span);
        if (call.Name == "solve" && scope.Lookup(call.Name) is null)
            return Fail(DiagnosticCode.InvalidArgument, "solve(…) gives its answer with →: solve(a·x + b = 0, x) →. For a number, use root(…) or the equation solver.", call.Span);
        if (call.Name == "vectorize" && scope.Lookup(call.Name) is null)
        {
            if (call.Arguments.Count != 1)
                return Fail(DiagnosticCode.WrongArgumentCount, "'vectorize' takes 1 argument: the expression to apply element by element.", call.Span);
            _elementWise++;
            try
            {
                return Visit(call.Arguments[0], scope);
            }
            finally
            {
                _elementWise--;
            }
        }

        var errorsBefore = _diagnostics.Count;
        var arguments = new Value[call.Arguments.Count];
        for (var i = 0; i < arguments.Length; i++)
            arguments[i] = Visit(call.Arguments[i], scope);
        var argumentsFailed = _diagnostics.Count > errorsBefore || _abort is not null;
        return Dispatch(call, scope, arguments, argumentsFailed);
    }

    // Under vectorize, a function of single values is applied to each element of its matrix
    // arguments in turn (all of one size), single values going with every element.
    private Value MapElements(FunctionCall call, IScope scope, Value[] arguments)
    {
        var matrices = arguments.OfType<MatrixValue>().ToList();
        var (rows, columns) = (matrices[0].Rows, matrices[0].Columns);
        if (matrices.Any(m => m.Rows != rows || m.Columns != columns))
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' is applied element by element, to matrices of different sizes.", call.Span);
        var elements = new Value[rows * columns];
        for (var i = 0; i < elements.Length; i++)
        {
            var element = arguments.Select(a => a is MatrixValue m ? m.Cell(i) : a).ToArray();
            var value = Dispatch(call, scope, element, false);
            if (value is ScalarValue { Quantity: var q } && !double.IsNaN(q.Magnitude) || value is ComplexValue)   // (Failed is NaN)
                elements[i] = value;
            else
                return Failed;
        }
        _steps += elements.Length;
        return MatrixValue.FromCells(rows, columns, elements);
    }

    /// <summary>Built-in functions that take a matrix holding texts: they move, measure or look up its elements.</summary>
    public static IReadOnlySet<string> TextMatrixFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "transpose", "rows", "cols", "length", "last", "matrow", "matcol", "submatrix", "augment", "stack", "reverse", "csort", "rsort",
        "match", "lookup", "vlookup", "hlookup", "IsString",
    };

    private const string TextMatrixMessage = "This matrix holds texts, so it takes no arithmetic; index it, or look values up in it with match, lookup or vlookup.";

    private Value Dispatch(FunctionCall call, IScope scope, Value[] arguments, bool argumentsFailed)
    {
        if (!argumentsFailed && arguments.Any(a => a is MatrixValue { HasComplex: true }) && scope.Lookup(call.Name) is null
            && !ComplexMatrixFunctions.Contains(call.Name) && !ComplexFunctions.Contains(call.Name))
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' {ComplexMatrixMessage}.", call.Span);
        // A worksheet's own functions may take a table of texts (to index it); built-in ones that calculate may not.
        if (!argumentsFailed && arguments.Any(a => a is MatrixValue { HasTexts: true }) && scope.Lookup(call.Name) is null && !TextMatrixFunctions.Contains(call.Name))
            return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}': {char.ToLowerInvariant(TextMatrixMessage[0])}{TextMatrixMessage[1..]}", call.Span);

        // Under vectorize every function, and always a built-in one (sqrt, sin, ln, …), is
        // applied to each element of a matrix argument, as Mathcad does.
        if (!argumentsFailed && arguments.Any(a => a is MatrixValue) && !MatrixFunctions.Contains(call.Name) && !SolvingFunctions.Contains(call.Name) && call.Name is not ("min" or "max" or "gcd" or "lcm")
            && !((BuiltIns.LibraryFunctions.Contains(call.Name) || BuiltIns.TextFunctions.Contains(call.Name) || RandomFunctions.Contains(call.Name)) && scope.Lookup(call.Name) is null)
            && (_elementWise > 0 || ((BuiltIns.Functions.ContainsKey(call.Name) || BuiltIns.ComplexParts.Contains(call.Name)) && scope.Lookup(call.Name) is null)))
            return MapElements(call, scope, arguments);

        switch (scope.Lookup(call.Name))
        {
            case VariableBinding:
                return Fail(DiagnosticCode.NotAFunction, $"'{call.Name}' is a variable, not a function.", call.NameSpan);
            case FunctionBinding function:
                return argumentsFailed ? Failed : CallUserFunction(function.Function, call, arguments);
            case NativeFunctionBinding native:
                return argumentsFailed || !AllScalars(call, arguments, out var nativeArguments) ? Failed : CallNativeFunction(native.Function, call, nativeArguments);
            case TableBinding table:
                return argumentsFailed ? Failed : CallTable(table.Table, call, arguments);
            case PythonBinding python:
                return argumentsFailed ? Failed : CallPython(python.Function, call, arguments);
        }

        if (!argumentsFailed && IsComplexCall(call, arguments))
            return CallComplexFunction(call, arguments);

        if (MatrixFunctions.Contains(call.Name))
            return argumentsFailed ? Failed : CallMatrixFunction(call, arguments, scope);
        if (call.Name == "format")
            return argumentsFailed ? Failed : Format(call, arguments);
        if (SolvingFunctions.Contains(call.Name))
            return argumentsFailed ? Failed : CallSolvingFunction(call, arguments);
        if (BuiltIns.LibraryFunctions.Contains(call.Name))
            return argumentsFailed ? Failed : CallLibraryFunction(call, arguments, scope);
        if (BuiltIns.TextFunctions.Contains(call.Name))
            return argumentsFailed ? Failed : CallTextFunction(call, arguments, scope);
        if (BuiltIns.FileFunctions.Contains(call.Name))
            return argumentsFailed ? Failed : CallFileFunction(call, arguments, scope);
        if (RandomFunctions.Contains(call.Name))
            return argumentsFailed ? Failed : CallRandomFunction(call, arguments, scope);
        if (call.Name == "include")
            return Fail(DiagnosticCode.InvalidArgument, "include(\"file\") stands on a line of its own, where it brings in the other worksheet's definitions.", call.Span);

        // min, max, gcd and lcm take every element of a vector or matrix, as in Mathcad.
        if (call.Name is "min" or "max" or "gcd" or "lcm" && !argumentsFailed && arguments.Any(a => a is MatrixValue))
            arguments = arguments.SelectMany(a => a is MatrixValue m ? m.Elements.Select(e => (Value)new ScalarValue(e)) : [a]).ToArray();

        if (BuiltIns.Functions.TryGetValue(call.Name, out var arity))
            return argumentsFailed || !AllScalars(call, arguments, out var scalars) ? Failed : CallBuiltIn(call, scalars, arity);

        return Fail(DiagnosticCode.UndefinedFunction, $"The function '{call.Name}' is not defined.", call.NameSpan);
    }

    // A user's table: IPE("IPE 300", "A") is row "IPE 300", column "A".
    private Value CallTable(TableFunction table, FunctionCall call, Value[] arguments)
    {
        if (arguments.Length != 2)
            return Fail(DiagnosticCode.InvalidArgument, $"'{table.Name}' takes a row and a column: {table.Usage}.", call.NameSpan);
        var (value, problem, argument) = table.Lookup(arguments[0], arguments[1]);
        return value ?? Fail(DiagnosticCode.InvalidArgument, problem!, call.Arguments[argument].Span);
    }

    // A user's Python function: moment(10 kN/m, 6 m).
    private Value CallPython(PythonFunction function, FunctionCall call, Value[] arguments)
    {
        var (value, problem, argument) = function.Call(arguments);
        return value ?? Fail(DiagnosticCode.InvalidArgument, problem!, argument is { } i ? call.Arguments[i].Span : call.NameSpan);
    }

    private bool AllScalars(FunctionCall call, Value[] arguments, out Quantity[] scalars)
    {
        scalars = new Quantity[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] is not ScalarValue scalar)
            {
                Fail(DiagnosticCode.InvalidArgument, arguments[i] is ComplexValue
                    ? $"'{call.Name}' {ComplexOnlyMessage}."
                    : $"'{call.Name}' takes single values, not {(arguments[i] is TextValue ? "a text" : "a matrix")}.", call.Arguments[i].Span);
                return false;
            }
            scalars[i] = scalar.Quantity;
        }
        return true;
    }

    private Value CallUserFunction(UserFunction function, FunctionCall call, Value[] arguments)
    {
        if (arguments.Length != function.Parameters.Count)
            return Fail(DiagnosticCode.WrongArgumentCount, $"'{function.Name}' takes {Count(function.Parameters.Count)} but was given {arguments.Length}.", call.Span);

        // A function's body means what it says, even when called under vectorize.
        var elementWise = _elementWise;
        _elementWise = 0;
        try
        {
            return CallUserFunctionBody(function, call, arguments);
        }
        finally
        {
            _elementWise = elementWise;
        }
    }

    private Value CallUserFunctionBody(UserFunction function, FunctionCall call, Value[] arguments)
    {

        if (_callDepth >= MaxCallDepth)
            return Abort(DiagnosticCode.CallDepthExceeded, $"Function calls are nested more than {MaxCallDepth} levels deep.");

        var locals = new Dictionary<string, Binding>(StringComparer.Ordinal);
        for (var i = 0; i < arguments.Length; i++)
            locals[function.Parameters[i]] = new VariableBinding(arguments[i]);

        // Diagnostics inside the body point into the definition line, so collect them apart
        // and report one diagnostic at this call instead.
        var outer = _diagnostics;
        var inner = new List<Diagnostic>();
        _diagnostics = inner;
        _callDepth++;
        var result = Visit(function.Body, new LayeredScope(function.Captured, locals));
        _callDepth--;
        _diagnostics = outer;

        if (_abort is not null)
            return Failed;

        if (inner.Count > 0)
        {
            var first = inner[0];
            var message = first.Code == DiagnosticCode.FunctionEvaluationFailed ? first.Message : $"In {function.Name}: {first.Message}";
            return Fail(DiagnosticCode.FunctionEvaluationFailed, message, call.Span);
        }

        return result;
    }

    private Value CallNativeFunction(NativeFunction function, FunctionCall call, Quantity[] arguments)
    {
        if (arguments.Length < function.MinArguments || arguments.Length > function.MaxArguments)
        {
            var expected = function.MaxArguments == int.MaxValue ? $"at least {Count(function.MinArguments)}"
                : function.MinArguments == function.MaxArguments ? Count(function.MinArguments)
                : $"{function.MinArguments} to {Count(function.MaxArguments)}";
            return Fail(DiagnosticCode.WrongArgumentCount, $"'{function.Name}' takes {expected} but was given {arguments.Length}. Usage: {function.Signature}.", call.Span);
        }

        NativeResult result;
        try
        {
            result = function.Invoke(arguments);
        }
        catch (Exception e) when (e is ArithmeticException or ArgumentException or InvalidOperationException)
        {
            // A fault in a library function must not take the worksheet down with it.
            return Fail(DiagnosticCode.InvalidArgument, $"'{function.Name}' could not be evaluated: {e.Message}", call.Span);
        }

        if (result.Value is { } value)
            return value;

        var span = result.ArgumentIndex is { } index && index >= 0 && index < call.Arguments.Count
            ? call.Arguments[index].Span
            : call.Span;
        return Fail(result.Code, $"'{function.Name}': {result.Error}", span);
    }

    private Value CallBuiltIn(FunctionCall call, Quantity[] arguments, (int Min, int Max) arity)
    {
        if (arguments.Length < arity.Min || arguments.Length > arity.Max)
        {
            var expected = arity.Max == int.MaxValue ? $"at least {Count(arity.Min)}" : Count(arity.Min);
            return Fail(DiagnosticCode.WrongArgumentCount, $"'{call.Name}' takes {expected} but was given {arguments.Length}.", call.Span);
        }

        var x = arguments[0];
        switch (call.Name)
        {
            case "sqrt":
                return new Quantity(Math.Sqrt(x.Magnitude), x.Dimension.Pow(new Rational(1, 2)));

            case "abs":
                return x with { Magnitude = Math.Abs(x.Magnitude) };

            case "min":
            case "max":
            {
                var best = x;
                for (var i = 1; i < arguments.Length; i++)
                {
                    (best, arguments[i]) = ZeroTakesUnit(best, arguments[i]);
                    if (arguments[i].Dimension != best.Dimension)
                    {
                        return Fail(DiagnosticCode.DimensionMismatch,
                            $"'{call.Name}' needs all arguments in compatible units, but got {Describe(x.Dimension)} and {Describe(arguments[i].Dimension)}.",
                            call.Arguments[i].Span);
                    }
                    var isBetter = call.Name == "min" ? arguments[i].Magnitude < best.Magnitude : arguments[i].Magnitude > best.Magnitude;
                    if (isBetter)
                        best = arguments[i];
                }
                return best;
            }

            case "round" when arguments.Length == 2:
            {
                // round(x, n): to n decimal places.
                if (!x.Dimension.IsDimensionless || !arguments[1].Dimension.IsDimensionless)
                    return RequireDimensionless(call, x.Dimension.IsDimensionless ? arguments[1] : x, "dimensionless values");
                var places = arguments[1].Magnitude;
                if (places != Math.Floor(places) || places is < -15 or > 15)
                    return Fail(DiagnosticCode.InvalidArgument, $"'round' needs a whole number of decimal places from -15 to 15, not {places}.", call.Arguments[1].Span);
                // As written, not as stored: round(2.675, 2) is 2.68 (2.675·100 is 267.4999… in binary).
                return Quantity.Dimensionless(DecimalRounding.Round(x.Magnitude, (int)places));
            }

            case "log" when arguments.Length == 2:
            {
                // log(x, b): the logarithm to base b, as in Mathcad.
                var b = arguments[1];
                if (!x.Dimension.IsDimensionless)
                    return RequireDimensionless(call, x, "a dimensionless value");
                if (!b.Dimension.IsDimensionless)
                    return Fail(DiagnosticCode.DimensionMismatch, $"'log' needs a dimensionless base, but got {Describe(b.Dimension)}.", call.Arguments[1].Span);
                if (!(b.Magnitude > 0) || b.Magnitude == 1)
                    return Fail(DiagnosticCode.InvalidArgument, $"A logarithm's base must be positive and not 1, not {b.Magnitude}.", call.Arguments[1].Span);
                return Quantity.Dimensionless(Math.Log(x.Magnitude) / Math.Log(b.Magnitude));
            }

            case "mod":
            {
                // x − y·trunc(x / y): the sign of x, as in Mathcad.
                var y = arguments[1];
                if (y.Dimension != x.Dimension)
                    return Fail(DiagnosticCode.DimensionMismatch, $"'mod' needs both arguments in compatible units, but got {Describe(x.Dimension)} and {Describe(y.Dimension)}.", call.Arguments[1].Span);
                if (y.Magnitude == 0)
                    return Fail(DiagnosticCode.DivisionByZero, "'mod' divides by zero: its second argument is 0.", call.Arguments[1].Span);
                return x with { Magnitude = x.Magnitude - y.Magnitude * Math.Truncate(x.Magnitude / y.Magnitude) };
            }

            case "atan2":
            {
                // atan2(x, y): the angle from the x axis to the point (x, y), from −π to π, as in Mathcad.
                var (px, py) = ZeroTakesUnit(x, arguments[1]);
                if (px.Dimension != py.Dimension)
                    return Fail(DiagnosticCode.DimensionMismatch, $"'atan2' needs x and y in compatible units, but got {Describe(px.Dimension)} and {Describe(py.Dimension)}.", call.Arguments[1].Span);
                return Quantity.Dimensionless(Math.Atan2(py.Magnitude, px.Magnitude));
            }

            case "sign":
                return Quantity.Dimensionless(Math.Sign(x.Magnitude));

            case "gcd":
            case "lcm":
            {
                var whole = new long[arguments.Length];
                for (var i = 0; i < arguments.Length; i++)
                {
                    var a = arguments[i];
                    if (!a.Dimension.IsDimensionless || a.Magnitude != Math.Floor(a.Magnitude) || Math.Abs(a.Magnitude) > 1e15)
                        return Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes whole numbers without a unit.", call.Arguments[Math.Min(i, call.Arguments.Count - 1)].Span);
                    whole[i] = Math.Abs((long)a.Magnitude);
                }
                static long Gcd(long a, long b) => b == 0 ? a : Gcd(b, a % b);
                var result = whole[0];
                for (var i = 1; i < whole.Length; i++)
                    result = call.Name == "gcd" ? Gcd(result, whole[i]) : result == 0 || whole[i] == 0 ? 0 : result / Gcd(result, whole[i]) * whole[i];
                return Quantity.Dimensionless(result);
            }

            case "sin":
            case "cos":
            case "tan":
            case "cot":
            case "sec":
            case "csc":
                if (!x.Dimension.IsDimensionless)
                    return RequireDimensionless(call, x, "an angle (rad or deg) or a dimensionless value");
                return Quantity.Dimensionless(call.Name switch
                {
                    "sin" => Math.Sin(x.Magnitude),
                    "cos" => Math.Cos(x.Magnitude),
                    "cot" => 1 / Math.Tan(x.Magnitude),
                    "sec" => 1 / Math.Cos(x.Magnitude),
                    "csc" => 1 / Math.Sin(x.Magnitude),
                    _ => Math.Tan(x.Magnitude),
                });

            default:
                if (!x.Dimension.IsDimensionless)
                    return RequireDimensionless(call, x, "a dimensionless value");
                return Quantity.Dimensionless(call.Name switch
                {
                    "asin" => Math.Asin(x.Magnitude),
                    "acos" => Math.Acos(x.Magnitude),
                    "atan" => Math.Atan(x.Magnitude),
                    "ln" => Math.Log(x.Magnitude),
                    "log" => Math.Log10(x.Magnitude),
                    "exp" => Math.Exp(x.Magnitude),
                    "ceil" => Math.Ceiling(x.Magnitude),
                    "floor" => Math.Floor(x.Magnitude),
                    "trunc" => Math.Truncate(x.Magnitude),
                    "round" => Math.Round(x.Magnitude, MidpointRounding.AwayFromZero),
                    "acot" => Math.PI / 2 - Math.Atan(x.Magnitude),
                    "sinh" => Math.Sinh(x.Magnitude),
                    "cosh" => Math.Cosh(x.Magnitude),
                    "tanh" => Math.Tanh(x.Magnitude),
                    "coth" => 1 / Math.Tanh(x.Magnitude),
                    "asinh" => Math.Asinh(x.Magnitude),
                    "acosh" => Math.Acosh(x.Magnitude),
                    "atanh" => Math.Atanh(x.Magnitude),
                    "Γ" => SpecialFunctions.Gamma(x.Magnitude),
                    "erf" => SpecialFunctions.Erf(x.Magnitude),
                    "erfc" => SpecialFunctions.Erfc(x.Magnitude),
                    _ => throw new InvalidOperationException($"Unhandled built-in function {call.Name}."),
                });
        }
    }

    private Value RequireDimensionless(FunctionCall call, Quantity argument, string expected) =>
        Fail(DiagnosticCode.DimensionMismatch,
            $"'{call.Name}' expects {expected}, but got {Describe(argument.Dimension)}.",
            call.Arguments[0].Span);

    // --- Operators --------------------------------------------------------------------

    // Left-associative chains such as 1+1+...+1 form trees as deep as they are long, so the
    // left spine is walked with a loop. Recursion only follows right operands, which can only
    // nest through parentheses, signs, powers and calls.
    private Value VisitBinaryChain(BinaryExpression root, IScope scope)
    {
        var spine = new Stack<BinaryExpression>();
        ExpressionNode leftmost = root;
        while (leftmost is BinaryExpression { Operator: not (BinaryOperator.And or BinaryOperator.Or) } binary)
        {
            spine.Push(binary);
            leftmost = binary.Left;
        }

        var errorsBefore = _diagnostics.Count;
        var accumulated = Visit(leftmost, scope);
        var failed = _diagnostics.Count > errorsBefore;

        while (spine.Count > 0 && _abort is null)
        {
            var node = spine.Pop();
            errorsBefore = _diagnostics.Count;
            var right = Visit(node.Right, scope);
            failed |= _diagnostics.Count > errorsBefore;
            if (!failed)
                accumulated = Apply(node, accumulated, right, ref failed);
        }

        return failed || _abort is not null ? Failed : accumulated;
    }

    private Value Apply(BinaryExpression node, Value left, Value right, ref bool failed)
    {
        // Complex operands, or a negative number to a fractional power: (−8)^(1/3), as Mathcad's principal root.
        if (IsComplexMatrixOperation(left, right))
            return ApplyComplexMatrix(node, left, right, ref failed);
        if (left is ComplexValue || right is ComplexValue
            || node.Operator == BinaryOperator.Power && left is ScalarValue { Quantity.Magnitude: < 0 }
               && right is ScalarValue { Quantity: { Dimension.IsDimensionless: true } exponent } && exponent.Magnitude != Math.Floor(exponent.Magnitude) && double.IsFinite(exponent.Magnitude))
            return ApplyComplex(node, left, right, ref failed);
        if (left is ScalarValue a && right is ScalarValue b)
            return ApplyScalars(node, a.Quantity, b.Quantity, ref failed);
        if (left is TextValue || right is TextValue)
            return ApplyText(node, left, right, ref failed);
        if (left is MatrixValue { HasTexts: true } || right is MatrixValue { HasTexts: true })
            return MatrixFail(ref failed, node, TextMatrixMessage);
        if (_elementWise > 0)
            return ApplyElementWise(node, left, right, ref failed);

        var leftMatrix = left as MatrixValue;
        var rightMatrix = right as MatrixValue;
        switch (node.Operator)
        {
            case BinaryOperator.Add or BinaryOperator.Subtract when leftMatrix is not null && rightMatrix is not null:
                if (leftMatrix.Rows != rightMatrix.Rows || leftMatrix.Columns != rightMatrix.Columns)
                    return MatrixFail(ref failed, node, $"Cannot {(node.Operator == BinaryOperator.Add ? "add" : "subtract")} a {Size(leftMatrix)} and a {Size(rightMatrix)} matrix: the sizes differ.");
                return ElementWise(node, leftMatrix, rightMatrix, ref failed);

            // As in Mathcad, a single value goes to every element.
            case BinaryOperator.Add or BinaryOperator.Subtract:
                return ApplyElementWise(node, left, right, ref failed);

            case BinaryOperator.Multiply when leftMatrix is null || rightMatrix is null:
            {
                var scale = (leftMatrix is null ? (ScalarValue)left : (ScalarValue)right).Quantity;
                var matrix = leftMatrix ?? rightMatrix!;
                return Map(matrix, q => new Quantity(q.Magnitude * scale.Magnitude, q.Dimension.Multiply(scale.Dimension)));
            }

            case BinaryOperator.Multiply:
                return Multiply(node, leftMatrix, rightMatrix, ref failed);

            case BinaryOperator.Divide when rightMatrix is null:
            {
                var divisor = ((ScalarValue)right).Quantity;
                if (divisor.Magnitude == 0)
                    return MatrixFail(ref failed, node, "Division by zero.", DiagnosticCode.DivisionByZero);
                return Map(leftMatrix!, q => new Quantity(q.Magnitude / divisor.Magnitude, q.Dimension.Divide(divisor.Dimension)));
            }

            // Matrices of the same size divide element by element, as in Mathcad.
            case BinaryOperator.Divide when leftMatrix is not null && rightMatrix is not null && leftMatrix.Rows == rightMatrix.Rows && leftMatrix.Columns == rightMatrix.Columns:
                return ElementWise(node, leftMatrix, rightMatrix, ref failed);

            case BinaryOperator.Divide:
                return MatrixFail(ref failed, node, "Cannot divide by a matrix (except element by element, by one of the same size).");

            case BinaryOperator.Power when leftMatrix is not null && right is ScalarValue power:
                return MatrixPower(node, leftMatrix, power.Quantity, ref failed);

            case BinaryOperator.Power:
                return MatrixFail(ref failed, node, "A matrix cannot be an exponent.");

            default:
                return MatrixFail(ref failed, node, "Comparisons need two single values, not matrices.");
        }
    }

    // Under vectorize: any operator element by element, a single value going with every element.
    private Value ApplyElementWise(BinaryExpression node, Value left, Value right, ref bool failed)
    {
        var size = (left as MatrixValue ?? (MatrixValue)right);
        if (left is MatrixValue l && right is MatrixValue r && (l.Rows != r.Rows || l.Columns != r.Columns))
            return MatrixFail(ref failed, node, $"Cannot combine a {Size(l)} and a {Size(r)} matrix element by element: the sizes differ.");
        MatrixValue Spread(Value value) => value as MatrixValue
            ?? new MatrixValue(size.Rows, size.Columns, Enumerable.Repeat(((ScalarValue)value).Quantity, size.Elements.Count));
        return ElementWise(node, Spread(left), Spread(right), ref failed);
    }

    private MatrixValue ElementWise(BinaryExpression node, MatrixValue left, MatrixValue right, ref bool failed)
    {
        var elements = new Quantity[left.Elements.Count];
        for (var i = 0; i < elements.Length && !failed; i++)
            elements[i] = ApplyScalars(node, left.Elements[i], right.Elements[i], ref failed);
        _steps += elements.Length;
        return new MatrixValue(left.Rows, left.Columns, elements);
    }

    // The matrix product, or the dot product of two vectors of the same length.
    private Value Multiply(BinaryExpression node, MatrixValue left, MatrixValue right, ref bool failed)
    {
        if (left.IsVector && right.IsVector && left.Elements.Count == right.Elements.Count && left.Columns != right.Rows)
            return DotProduct(node, left.Elements, right.Elements, ref failed);

        if (left.Columns != right.Rows)
            return MatrixFail(ref failed, node, $"Cannot multiply a {Size(left)} by a {Size(right)} matrix: the first needs as many columns as the second has rows.");

        if ((long)left.Rows * right.Columns * left.Columns + _steps > MaxSteps)
            return Abort(DiagnosticCode.EvaluationTooComplex, $"The calculation needs more than {MaxSteps:N0} steps and was stopped.");

        var elements = new Quantity[left.Rows * right.Columns];
        for (var r = 0; r < left.Rows && !failed; r++)
        {
            for (var c = 0; c < right.Columns && !failed; c++)
            {
                var row = Enumerable.Range(0, left.Columns).Select(k => left[r, k]).ToList();
                var column = Enumerable.Range(0, left.Columns).Select(k => right[k, c]).ToList();
                var product = DotProduct(node, row, column, ref failed);
                elements[r * right.Columns + c] = product is ScalarValue s ? s.Quantity : default;
            }
        }
        if (failed)
            return Failed;
        // A row times a column is a single value, as written on paper.
        return elements.Length == 1 ? elements[0] : new MatrixValue(left.Rows, right.Columns, elements);
    }

    private Value DotProduct(BinaryExpression node, IReadOnlyList<Quantity> left, IReadOnlyList<Quantity> right, ref bool failed)
    {
        _steps += left.Count;
        var sum = new Quantity(0, left[0].Dimension.Multiply(right[0].Dimension));
        for (var k = 0; k < left.Count; k++)
        {
            var term = new Quantity(left[k].Magnitude * right[k].Magnitude, left[k].Dimension.Multiply(right[k].Dimension));
            if (term.Dimension != sum.Dimension)
                return MatrixFail(ref failed, node, $"The products being added have different units ({Describe(sum.Dimension)} and {Describe(term.Dimension)}).", DiagnosticCode.DimensionMismatch);
            sum = sum with { Magnitude = sum.Magnitude + term.Magnitude };
        }
        return sum;
    }

    private Value MatrixFail(ref bool failed, BinaryExpression node, string message, DiagnosticCode code = DiagnosticCode.InvalidArgument)
    {
        failed = true;
        return Fail(code, message, node.Span);
    }

    private static string Size(MatrixValue matrix) => $"{matrix.Rows} × {matrix.Columns}";

    // As in Mathcad, a plain 0 goes with any unit: B·M + 0, or x > 0 for a length.
    private static (Quantity Left, Quantity Right) ZeroTakesUnit(Quantity left, Quantity right) =>
        left.Dimension == right.Dimension ? (left, right)
        : left is { Magnitude: 0, Dimension.IsDimensionless: true } ? (left with { Dimension = right.Dimension }, right)
        : right is { Magnitude: 0, Dimension.IsDimensionless: true } ? (left, right with { Dimension = left.Dimension })
        : (left, right);

    private Quantity ApplyScalars(BinaryExpression node, Quantity left, Quantity right, ref bool failed)
    {
        if (node.Operator is not (BinaryOperator.Multiply or BinaryOperator.Divide or BinaryOperator.Power))
            (left, right) = ZeroTakesUnit(left, right);
        try
        {
            switch (node.Operator)
            {
                case BinaryOperator.Add:
                case BinaryOperator.Subtract:
                    if (left.Dimension != right.Dimension)
                    {
                        // Covers both operands, as the operator alone is too small to notice.
                        var verb = node.Operator == BinaryOperator.Add ? "add" : "subtract";
                        failed = true;
                        return FailQuantity(DiagnosticCode.DimensionMismatch,
                            $"Cannot {verb} {Describe(left.Dimension)} and {Describe(right.Dimension)}: the units are not compatible.",
                            node.Span);
                    }
                    var sum = node.Operator == BinaryOperator.Add
                        ? left.Magnitude + right.Magnitude
                        : left.Magnitude - right.Magnitude;
                    return new Quantity(sum, left.Dimension);

                case BinaryOperator.Multiply:
                    return new Quantity(left.Magnitude * right.Magnitude, left.Dimension.Multiply(right.Dimension));

                case BinaryOperator.Divide:
                    if (right.Magnitude == 0)
                    {
                        failed = true;
                        return FailQuantity(DiagnosticCode.DivisionByZero, "Division by zero.", node.Right.Span);
                    }
                    return new Quantity(left.Magnitude / right.Magnitude, left.Dimension.Divide(right.Dimension));

                case BinaryOperator.Power:
                    return Power(node, left, right, ref failed);

                case BinaryOperator.Less or BinaryOperator.LessOrEqual or BinaryOperator.Greater
                    or BinaryOperator.GreaterOrEqual or BinaryOperator.Equal or BinaryOperator.NotEqual:
                    return Compare(node, left, right, ref failed);

                default:
                    throw new InvalidOperationException($"Unhandled binary operator {node.Operator}.");
            }
        }
        catch (OverflowException)
        {
            // Only reachable through absurd unit exponents such as ((m^1000)^1000)^1000.
            failed = true;
            return FailQuantity(DiagnosticCode.NonFiniteResult, "The unit exponents of the result are too large.", node.Span);
        }
    }

    // Texts compare with texts: exactly for == and !=, by character code for < and >.
    private Value ApplyText(BinaryExpression node, Value left, Value right, ref bool failed)
    {
        failed = true;
        if (node.Operator is BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply or BinaryOperator.Divide or BinaryOperator.Power)
            return Fail(DiagnosticCode.InvalidArgument, "A text takes no arithmetic; it can only be compared with another text.", node.Span);
        if (left is not TextValue { Text: var a } || right is not TextValue { Text: var b })
            return Fail(DiagnosticCode.DimensionMismatch, "Cannot compare a text with a number or a matrix.", node.Span);
        failed = false;
        var order = string.CompareOrdinal(a, b);
        var result = node.Operator switch
        {
            BinaryOperator.Less => order < 0,
            BinaryOperator.LessOrEqual => order <= 0,
            BinaryOperator.Greater => order > 0,
            BinaryOperator.GreaterOrEqual => order >= 0,
            BinaryOperator.Equal => order == 0,
            _ => order != 0,
        };
        return Quantity.Dimensionless(result ? 1 : 0);
    }

    private Quantity Compare(BinaryExpression node, Quantity left, Quantity right, ref bool failed)
    {
        if (left.Dimension != right.Dimension)
        {
            failed = true;
            return FailQuantity(DiagnosticCode.DimensionMismatch,
                $"Cannot compare {Describe(left.Dimension)} with {Describe(right.Dimension)}: the units are not compatible.",
                node.Span);
        }

        var (a, b) = (left.Magnitude, right.Magnitude);
        var equal = a == b || Math.Abs(a - b) <= EqualityTolerance * Math.Max(Math.Abs(a), Math.Abs(b));
        var result = node.Operator switch
        {
            BinaryOperator.Less => a < b && !equal,
            BinaryOperator.LessOrEqual => a < b || equal,
            BinaryOperator.Greater => a > b && !equal,
            BinaryOperator.GreaterOrEqual => a > b || equal,
            BinaryOperator.Equal => equal,
            _ => !equal,
        };
        return Quantity.Dimensionless(result ? 1 : 0);
    }

    private Quantity Power(BinaryExpression node, Quantity basis, Quantity exponent, ref bool failed)
    {
        if (!exponent.Dimension.IsDimensionless)
        {
            failed = true;
            return FailQuantity(DiagnosticCode.DimensionedExponent,
                $"An exponent must be dimensionless, but this one is in {Describe(exponent.Dimension)}.",
                node.Right.Span);
        }

        var magnitude = Math.Pow(basis.Magnitude, exponent.Magnitude);
        if (basis.Dimension.IsDimensionless)
            return Quantity.Dimensionless(magnitude);

        if (!Rational.TryFromDouble(exponent.Magnitude, Parser.MaxExponentDenominator, out var rational))
        {
            failed = true;
            return FailQuantity(DiagnosticCode.NonRationalExponent,
                $"A quantity in {Describe(basis.Dimension)} can only be raised to a simple fraction such as 2, -1 or 0.5.",
                node.Right.Span);
        }

        return new Quantity(magnitude, basis.Dimension.Pow(rational));
    }

    private Value Fail(DiagnosticCode code, string message, TextSpan span)
    {
        _diagnostics.Add(new Diagnostic(code, message, span));
        return Failed;
    }

    private Quantity FailQuantity(DiagnosticCode code, string message, TextSpan span)
    {
        Fail(code, message, span);
        return Failed.Quantity;
    }

    private Value Abort(DiagnosticCode code, string message)
    {
        _abort ??= new Diagnostic(code, message, default);
        return Failed;
    }

    private static string Count(int arguments) => arguments == 1 ? "1 argument" : $"{arguments} arguments";

    private static string Describe(Dimension dimension) =>
        dimension.IsDimensionless ? "a dimensionless value" : UnitFormatter.PreferredUnit(dimension).Symbol;
}
