using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Solving;
using OCP.Engine.Syntax;

namespace OCP.Engine.Symbolic;

// Mathcad's symbolic keywords after →: series (a Taylor series), collect (a polynomial in one
// name), parfrac (partial fractions) and assume (the sign of names); and the real roots of a
// polynomial with number coefficients up to x³, which parfrac and solve share.
public static partial class SymbolicEngine
{
    /// <summary>The keywords a line may end with before →; each stands on its own (series(…) →).</summary>
    public static IReadOnlySet<string> Keywords { get; } = new HashSet<string>(StringComparer.Ordinal) { "series", "collect", "parfrac", "assume" };

    private static ExpressionNode Keyword(FunctionCall call, IScope scope) => call switch
    {
        { Name: "series" } => Series(call, scope),
        { Name: "collect", Arguments: [var e, VariableReference x] } => Collect(e, x.Name, scope),
        { Name: "collect" } => throw new SymbolicError("collect takes the expression and the name to gather powers of: collect(a·x + b·x², x) →."),
        { Name: "parfrac", Arguments: [var e, VariableReference x] } => PartialFractions(e, x.Name, scope),
        { Name: "parfrac" } => throw new SymbolicError("parfrac takes a fraction and its variable: parfrac(1/(x² − 1), x) →."),
        { Name: "assume" } => Assume(call, scope),
        _ => throw new SymbolicError($"Symbolic evaluation does not know '{call.Name}'."),
    };

    // --- series: f(a) + f'(a)·(x − a) + f''(a)/2!·(x − a)² + … up to the order's power less one, as Mathcad's.

    private static ExpressionNode Series(FunctionCall call, IScope scope)
    {
        ExpressionNode zero = new NumberLiteral(0, default);
        var (body, x, point, order) = call.Arguments switch
        {
            [var e, VariableReference v] => (e, v.Name, zero, 6),
            [var e, VariableReference v, NumberLiteral n] => (e, v.Name, zero, (int)n.Value),
            [var e, BinaryExpression { Operator: BinaryOperator.Equal, Left: VariableReference v, Right: var a }] => (e, v.Name, a, 6),
            [var e, BinaryExpression { Operator: BinaryOperator.Equal, Left: VariableReference v, Right: var a }, NumberLiteral n] => (e, v.Name, a, (int)n.Value),
            _ => throw new SymbolicError("series takes the expression, the variable (or x = a) and the order: series(sin(x), x, 6) →."),
        };
        if (order is < 1 or > 20)
            throw new SymbolicError("The order of a series is from 1 to 20 (the number of terms it may have).");

        var symbols = new HashSet<string>(StringComparer.Ordinal) { x };
        var converter = new Converter(scope);
        var current = converter.From(body, symbols, expand: false).ToNode();
        var distance = converter.From(new BinaryExpression(BinaryOperator.Subtract, new VariableReference(x, default), point, default, default), symbols, expand: false);
        var result = new Sum();
        var factorial = Number.One;
        for (var k = 0; k < order; k++)
        {
            if (k > 0)
                factorial *= Number.Of((double)k);
            var at = converter.From(Substitute(current, new Dictionary<string, ExpressionNode>(StringComparer.Ordinal) { [x] = point }), symbols, expand: true);
            if (at.IsConstant(out var value) && !double.IsFinite(value.Value))
                throw new SymbolicError($"series: the expression has no value at {x} = {ExpressionText.Write(point)}.");
            if (at.Terms.Count > 0)
            {
                var power = k == 0 ? Sum.Constant(Number.One) : Converter.Power(distance, Number.Of((double)k), expand: false);
                result = result.Plus(Converter.Multiply(at.Scaled(factorial.Inverse()), power, expand: false));
            }
            if (k + 1 < order)
            {
                current = SymbolicDerivative.Differentiate(current, x)
                    ?? throw new SymbolicError($"series: OCP cannot differentiate this with respect to {x}.");
                current = converter.From(current, symbols, expand: false).ToNode();
            }
        }
        return result.ToNode();
    }

    // --- collect: the powers of x gathered, highest first: (a + b)·x² + c·x + d.

    private static ExpressionNode Collect(ExpressionNode e, string x, IScope scope)
    {
        var symbols = new HashSet<string>(StringComparer.Ordinal) { x };
        var sum = new Converter(scope).From(e, symbols, expand: true);
        var polynomial = Polynomial(sum, x)
            ?? throw new SymbolicError($"collect gathers powers of {x}; here {x} is inside a function or a denominator.");
        ExpressionNode? result = null;
        var name = new VariableReference(x, default);
        foreach (var (degree, coefficient) in polynomial.Reverse())
        {
            if (coefficient.Terms.Count == 0)
                continue;
            ExpressionNode? power = degree switch
            {
                0 => null,
                1 => name,
                _ => new BinaryExpression(BinaryOperator.Power, name, new NumberLiteral(degree, default), default, default),
            };
            ExpressionNode term;
            var negative = false;
            var c = coefficient;
            if (result is not null && (c.IsConstant(out var n) && n.Value < 0 || c.IsSingleTerm && c.Terms.Single().Coefficient.Value < 0))
            {
                negative = true;
                c = c.Scaled(-Number.One);
            }
            if (power is null)
                term = c.ToNode();
            else if (c.IsConstant(out var one) && one.IsOne)
                term = power;
            else if (c.IsConstant(out var minusOne) && minusOne.Value == -1)
                term = new UnaryExpression(UnaryOperator.Negate, power, default);
            else
                term = new BinaryExpression(BinaryOperator.Multiply, c.ToNode(), power, default, default);
            result = result is null
                ? negative ? new UnaryExpression(UnaryOperator.Negate, term, default) : term
                : new BinaryExpression(negative ? BinaryOperator.Subtract : BinaryOperator.Add, result, term, default, default);
        }
        return result ?? new NumberLiteral(0, default);
    }

    // --- parfrac: P/Q as a polynomial plus A/(x − r)^j for each real root r of Q (up to x³).

    private static ExpressionNode PartialFractions(ExpressionNode e, string x, IScope scope)
    {
        var symbols = new HashSet<string>(StringComparer.Ordinal) { x };
        var converter = new Converter(scope);
        var opened = e is BinaryExpression { Operator: BinaryOperator.Divide } ? e : converter.From(e, symbols, expand: false).ToNode();
        if (opened is not BinaryExpression { Operator: BinaryOperator.Divide } fraction)
            throw new SymbolicError("parfrac takes a fraction P/Q of polynomials in its variable.");
        var p = Coefficients(converter.From(fraction.Left, symbols, expand: true), x, "The numerator");
        var q = Coefficients(converter.From(fraction.Right, symbols, expand: true), x, "The denominator");
        if (q.Length < 2)
            throw new SymbolicError($"The denominator has no {x}: there is nothing to split.");
        if (q.Length > 4)
            throw new SymbolicError($"parfrac splits denominators up to {x}³.");

        var (quotient, remainder) = Divide(p, q);
        var roots = RealRoots(q) ?? throw new SymbolicError("The denominator has complex roots: parfrac splits denominators whose roots are all real.");
        var lead = q[^1];
        var parts = new List<ExpressionNode>();
        if (quotient.Any(c => !c.IsZero))
            parts.Add(PolynomialNode(quotient, x));
        var name = new VariableReference(x, default);
        foreach (var (root, multiplicity) in roots)
        {
            // Q = lead·(x − r)^m·T: the coefficients come from the Taylor series of R / (lead·T) at r.
            var t = q;
            for (var i = 0; i < multiplicity; i++)
                t = Divide(t, [-root, Number.One]).Quotient;
            var rAt = Shift(remainder, root);
            var tAt = Shift(t, root).Select(c => c * lead).ToArray();
            var g = SeriesQuotient(rAt, tAt, multiplicity);
            for (var j = multiplicity; j >= 1; j--)
            {
                var a = g[multiplicity - j];
                if (a.IsZero)
                    continue;
                ExpressionNode factor = root.IsZero ? name
                    : new BinaryExpression(root.Value > 0 ? BinaryOperator.Subtract : BinaryOperator.Add, name, (root.Value > 0 ? root : -root).ToNode(), default, default);
                if (j > 1)
                    factor = new BinaryExpression(BinaryOperator.Power, factor, new NumberLiteral(j, default), default, default);
                var magnitude = a.Value < 0 ? -a : a;
                ExpressionNode part = magnitude.Exact is { Denominator: not 1 } r && !Number.PowerOfTen(r.Denominator)
                    ? new BinaryExpression(BinaryOperator.Divide, new NumberLiteral(r.Numerator, default),
                        new BinaryExpression(BinaryOperator.Multiply, new NumberLiteral(r.Denominator, default), factor, default, default), default, default)
                    : new BinaryExpression(BinaryOperator.Divide, magnitude.ToNode(), factor, default, default);
                parts.Add(a.Value < 0 ? new UnaryExpression(UnaryOperator.Negate, part, default) : part);
            }
        }
        if (parts.Count == 0)
            return new NumberLiteral(0, default);
        return parts.Skip(1).Aggregate(parts[0], (sum, part) => part is UnaryExpression { Operator: UnaryOperator.Negate } negative
            ? new BinaryExpression(BinaryOperator.Subtract, sum, negative.Operand, default, default)
            : new BinaryExpression(BinaryOperator.Add, sum, part, default, default));
    }

    // A polynomial's number coefficients, lowest power first.
    private static Number[] Coefficients(Sum sum, string x, string what)
    {
        var polynomial = Polynomial(sum, x) ?? throw new SymbolicError($"{what} is not a polynomial in {x}.");
        var degree = polynomial.Count == 0 ? 0 : polynomial.Keys.Where(k => polynomial[k].Terms.Count > 0).DefaultIfEmpty(0).Max();
        var result = new Number[degree + 1];
        for (var k = 0; k <= degree; k++)
        {
            var c = Of(polynomial, k);
            if (c.Terms.Count == 0)
                result[k] = Number.Zero;
            else if (c.IsConstant(out var n))
                result[k] = n;
            else
                throw new SymbolicError($"{what} has letters besides {x} in its coefficients; parfrac works with number coefficients.");
        }
        return result;
    }

    private static (Number[] Quotient, Number[] Remainder) Divide(Number[] p, Number[] q)
    {
        var remainder = p.ToArray();
        var quotient = new Number[Math.Max(1, p.Length - q.Length + 1)];
        Array.Fill(quotient, Number.Zero);
        var lead = q[^1].Inverse();
        for (var k = p.Length - q.Length; k >= 0; k--)
        {
            var c = remainder[k + q.Length - 1] * lead;
            quotient[k] = c;
            for (var i = 0; i < q.Length; i++)
                remainder[k + i] += -(c * q[i]);
        }
        return (quotient, remainder.Take(Math.Max(1, q.Length - 1)).ToArray());
    }

    // The coefficients of p(r + h) in powers of h.
    private static Number[] Shift(Number[] p, Number r)
    {
        var result = new Number[p.Length];
        Array.Fill(result, Number.Zero);
        for (var k = 0; k < p.Length; k++)
        {
            // p_k·(r + h)^k = Σ C(k, i)·r^(k−i)·h^i
            var binomial = Number.One;
            for (var i = 0; i <= k; i++)
            {
                if (i > 0)
                    binomial = binomial * Number.Of((double)(k - i + 1)) * Number.Of((double)i).Inverse();
                result[i] += p[k] * binomial * Power(r, k - i);
            }
        }
        return result;
    }

    private static Number Power(Number r, int n) => n == 0 ? Number.One : r.Power(n);

    // The first n coefficients of the series a(h) / b(h), b(0) ≠ 0.
    private static Number[] SeriesQuotient(Number[] a, Number[] b, int n)
    {
        var result = new Number[n];
        var b0 = b[0].Inverse();
        for (var k = 0; k < n; k++)
        {
            var c = k < a.Length ? a[k] : Number.Zero;
            for (var i = 1; i <= k; i++)
                c += -((i < b.Length ? b[i] : Number.Zero) * result[k - i]);
            result[k] = c * b0;
        }
        return result;
    }

    private static ExpressionNode PolynomialNode(Number[] coefficients, string x)
    {
        var sum = new Sum();
        for (var k = 0; k < coefficients.Length; k++)
        {
            if (coefficients[k].IsZero)
                continue;
            var term = k == 0 ? Sum.Constant(coefficients[k])
                : Sum.Atom(new VariableReference(x, default), Number.Of((double)k)).Scaled(coefficients[k]);
            sum = sum.Plus(term);
        }
        return sum.ToNode();
    }

    /// <summary>
    /// The real roots of a polynomial of degree 1 to 3 (number coefficients, lowest first),
    /// each with its multiplicity, in increasing order; null when some roots are complex.
    /// Exact where the roots are rational (as most textbook cubics), else to double precision.
    /// </summary>
    /// <param name="partial">The real roots alone when some are complex (solve), rather than null (parfrac).</param>
    private static List<(Number Root, int Multiplicity)>? RealRoots(Number[] c, bool partial = false)
    {
        var degree = c.Length - 1;
        while (degree > 0 && c[degree].IsZero)
            degree--;
        var roots = new List<Number>();
        switch (degree)
        {
            case 1:
                roots.Add(-(c[0] * c[1].Inverse()));
                break;
            case 2:
            {
                var (a, b, k) = (c[2], c[1], c[0]);
                var d = b * b + -(Number.Of(4.0) * a * k);
                if (d.Value < 0)
                    return partial ? [] : null;
                var root = SquareRoot(d);
                var twoA = (Number.Of(2.0) * a).Inverse();
                roots.Add((-b + -root) * twoA);
                roots.Add((-b + root) * twoA);
                break;
            }
            case 3:
            {
                // A rational root first (p/q with p dividing the constant and q the leading
                // coefficient), then the quadratic left; else Cardano's or the trigonometric form.
                if (RationalRoot(c) is { } r)
                {
                    var rest = Divide(c[..4], [-r, Number.One]).Quotient;
                    var others = RealRoots(rest, partial);
                    if (others is null)
                        return null;
                    roots.Add(r);
                    roots.AddRange(others.SelectMany(o => Enumerable.Repeat(o.Root, o.Multiplicity)));
                    break;
                }
                var (a3, b3, c3, d3) = (c[3].Value, c[2].Value, c[1].Value, c[0].Value);
                var (pp, qq) = ((3 * a3 * c3 - b3 * b3) / (3 * a3 * a3), (2 * b3 * b3 * b3 - 9 * a3 * b3 * c3 + 27 * a3 * a3 * d3) / (27 * a3 * a3 * a3));
                var shift = -b3 / (3 * a3);
                var discriminant = -(4 * pp * pp * pp + 27 * qq * qq);
                if (discriminant < -1e-12 * Math.Max(1, Math.Abs(pp * pp * pp)))
                {
                    // One real root and two complex ones: Cardano's formula for the real one.
                    if (!partial)
                        return null;
                    var s = Math.Sqrt(qq * qq / 4 + pp * pp * pp / 27);
                    roots.Add(Number.Of(Math.Cbrt(-qq / 2 + s) + Math.Cbrt(-qq / 2 - s) + shift));
                    break;
                }
                if (Math.Abs(pp) < 1e-15)
                {
                    roots.AddRange(Enumerable.Repeat(Number.Of(Math.Cbrt(-qq) + shift), 3));
                    break;
                }
                var m = 2 * Math.Sqrt(-pp / 3);
                var theta = Math.Acos(Math.Clamp(3 * qq / (pp * m), -1, 1)) / 3;
                for (var k = 0; k < 3; k++)
                    roots.Add(Number.Of(m * Math.Cos(theta - 2 * Math.PI * k / 3) + shift));
                break;
            }
            default:
                return null;
        }
        // Equal roots counted once with their multiplicity.
        var result = new List<(Number Root, int Multiplicity)>();
        foreach (var root in roots.OrderBy(r => r.Value))
        {
            if (result.Count > 0 && Math.Abs(result[^1].Root.Value - root.Value) <= 1e-9 * Math.Max(1, Math.Abs(root.Value)))
                result[^1] = (result[^1].Root, result[^1].Multiplicity + 1);
            else
                result.Add((root, 1));
        }
        return result;
    }

    // √d, exact when d is the square of a fraction.
    private static Number SquareRoot(Number d)
    {
        if (d.Exact is { } r && r.Numerator >= 0)
        {
            var (n, m) = ((long)Math.Round(Math.Sqrt(r.Numerator)), (long)Math.Round(Math.Sqrt(r.Denominator)));
            if (n * n == r.Numerator && m * m == r.Denominator)
                return Number.Of(new Rational((int)n, (int)m));
        }
        return Number.Of(Math.Sqrt(d.Value));
    }

    private static Number? RationalRoot(Number[] c)
    {
        if (c.Any(k => k.Exact is null))
            return null;
        // Whole-number coefficients: multiplied by the denominators' least common multiple.
        var scale = c.Select(k => (long)k.Exact!.Value.Denominator).Aggregate(1L, (a, b) => a / Gcd(a, b) * b);
        var whole = c.Select(k => (long)k.Exact!.Value.Numerator * (scale / k.Exact!.Value.Denominator)).ToArray();
        if (whole[0] == 0)
            return Number.Zero;
        foreach (var p in Divisors(Math.Abs(whole[0])))
        {
            foreach (var q in Divisors(Math.Abs(whole[^1])))
            {
                foreach (var sign in new[] { 1, -1 })
                {
                    if (p > int.MaxValue || q > int.MaxValue)
                        continue;
                    var candidate = Number.Of(new Rational(sign * (int)p, (int)q));
                    var value = Number.Zero;
                    for (var k = c.Length - 1; k >= 0; k--)
                        value = value * candidate + c[k];
                    if (value.IsZero)
                        return candidate;
                }
            }
        }
        return null;
    }

    private static IEnumerable<long> Divisors(long n)
    {
        for (long d = 1; d <= n && d <= 100_000; d++)
            if (n % d == 0)
                yield return d;
    }

    private static long Gcd(long a, long b) => b == 0 ? Math.Abs(a) : Gcd(b, a % b);

    // --- assume: assume(e, x > 0, y < 0, …). Names are taken as positive already; a negative
    // one is worked as −t with t positive (so √(x²) → −x), and |x| opens by the sign given.

    private static ExpressionNode Assume(FunctionCall call, IScope scope)
    {
        if (call.Arguments.Count < 2)
            throw new SymbolicError("assume takes the expression, then what is assumed: assume(√(x²), x < 0) →.");
        var positive = new HashSet<string>(StringComparer.Ordinal);
        var negative = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assumption in call.Arguments.Skip(1))
        {
            if (assumption is VariableReference { Name: "real" or "integer" })
                continue;   // OCP's names are real already
            // x > 0 (or 0 < x): positive; x < 0 (or 0 > x): negative.
            var (name, greater) = assumption switch
            {
                BinaryExpression { Operator: BinaryOperator.Greater or BinaryOperator.GreaterOrEqual, Left: VariableReference v, Right: NumberLiteral { Value: 0 } } => (v.Name, true),
                BinaryExpression { Operator: BinaryOperator.Less or BinaryOperator.LessOrEqual, Left: NumberLiteral { Value: 0 }, Right: VariableReference v } => (v.Name, true),
                BinaryExpression { Operator: BinaryOperator.Less or BinaryOperator.LessOrEqual, Left: VariableReference v, Right: NumberLiteral { Value: 0 } } => (v.Name, false),
                BinaryExpression { Operator: BinaryOperator.Greater or BinaryOperator.GreaterOrEqual, Left: NumberLiteral { Value: 0 }, Right: VariableReference v } => (v.Name, false),
                _ => throw new SymbolicError("assume takes signs of names: x > 0, x ≥ 0, x < 0 or x ≤ 0."),
            };
            (greater ? positive : negative).Add(name);
        }

        var stand = negative.ToDictionary(n => n, n => n + "_neg", StringComparer.Ordinal);
        var expression = Substitute(call.Arguments[0], stand.ToDictionary(s => s.Key,
            s => (ExpressionNode)new UnaryExpression(UnaryOperator.Negate, new VariableReference(s.Value, default), default), StringComparer.Ordinal));
        expression = OpenAbs(expression, [.. positive, .. stand.Values]);
        var converter = new Converter(scope);
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        var simplified = converter.From(expression, symbols, expand: false).ToNode();
        if (stand.Count == 0)
            return simplified;
        var back = Substitute(simplified, stand.ToDictionary(s => s.Value,
            s => (ExpressionNode)new UnaryExpression(UnaryOperator.Negate, new VariableReference(s.Key, default), default), StringComparer.Ordinal));
        return converter.From(back, symbols, expand: false).ToNode();
    }

    // |v| → v for a name known to be positive (and |−v| → v).
    private static ExpressionNode OpenAbs(ExpressionNode node, HashSet<string> positive) => node switch
    {
        FunctionCall { Name: "abs", Arguments: [VariableReference v] } when positive.Contains(v.Name) => v,
        FunctionCall { Name: "abs", Arguments: [UnaryExpression { Operator: UnaryOperator.Negate, Operand: VariableReference v }] } when positive.Contains(v.Name) => v,
        UnaryExpression u => u with { Operand = OpenAbs(u.Operand, positive) },
        BinaryExpression b => b with { Left = OpenAbs(b.Left, positive), Right = OpenAbs(b.Right, positive) },
        FunctionCall c => c with { Arguments = c.Arguments.Select(a => OpenAbs(a, positive)).ToList() },
        _ => node,
    };
}
