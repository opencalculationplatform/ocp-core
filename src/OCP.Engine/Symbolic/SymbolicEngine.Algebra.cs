using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Solving;
using OCP.Engine.Syntax;

namespace OCP.Engine.Symbolic;

// solve(equation, x) →, factor(e) →, and definite integrals with →.
public static partial class SymbolicEngine
{
    // A whole line: solve and factor give their own forms; anything else is simplified.
    private static ExpressionNode Result(ExpressionNode expression, IScope scope) => expression switch
    {
        FunctionCall { Name: "solve", Arguments: [MatrixLiteral equations, MatrixLiteral unknowns] } when scope.Lookup("solve") is null
            => SolveSystem(equations, unknowns, scope),
        FunctionCall { Name: "solve", Arguments: [var equation, VariableReference variable] } when scope.Lookup("solve") is null
            => Solve(equation, variable.Name, scope),
        FunctionCall { Name: "solve" } when scope.Lookup("solve") is null
            => throw new SymbolicError("solve takes an equation and its unknown: solve(a·x + b = 0, x) →."),
        FunctionCall { Name: "series" or "collect" or "parfrac" or "assume" } keyword when scope.Lookup(keyword.Name) is null
            => Keyword(keyword, scope),
        FunctionCall { Name: "factor", Arguments: [var argument] } when scope.Lookup("factor") is null
            => FactorOut(new Converter(scope).From(argument, new HashSet<string>(StringComparer.Ordinal), expand: false)),
        _ => Simplify(expression, scope),
    };

    // The powers of x in a sum and what multiplies each (an expression without x); null when
    // x appears other than as a whole power (in a function, a denominator sum, …).
    private static SortedDictionary<int, Sum>? Polynomial(Sum sum, string x)
    {
        var powers = new SortedDictionary<int, Sum>();
        foreach (var term in sum.Terms)
        {
            var degree = 0;
            var rest = new SortedDictionary<string, Factor>(StringComparer.Ordinal);
            foreach (var (key, factor) in term.Factors)
            {
                if (factor.Base is VariableReference { Name: var name } && name == x)
                {
                    if (!factor.Exponent.IsInteger || factor.Exponent.Value < 0)
                        return null;
                    degree += (int)factor.Exponent.Value;
                }
                else if (SymbolicDerivative.Depends(factor.Base, x))
                    return null;
                else
                    rest[key] = factor;
            }
            if (!powers.TryGetValue(degree, out var coefficient))
                powers[degree] = coefficient = new Sum();
            coefficient.Add(new Term(term.Coefficient, rest));
        }
        return powers;
    }

    private static Sum Of(SortedDictionary<int, Sum> polynomial, int degree) =>
        polynomial.TryGetValue(degree, out var c) ? c : new Sum();

    // Roots of a polynomial of degree 1 or 2: one, or a column of two.
    private static ExpressionNode Solve(ExpressionNode equation, string x, IScope scope)
    {
        var converter = new Converter(scope);
        var symbols = new HashSet<string>(StringComparer.Ordinal) { x };
        var expression = equation is BinaryExpression { Operator: BinaryOperator.Equal } eq
            ? new BinaryExpression(BinaryOperator.Subtract, eq.Left, eq.Right, default, default)
            : equation;
        var sum = converter.From(expression, symbols, expand: true);
        var polynomial = Polynomial(sum, x)
            ?? throw new SymbolicError($"solve finds {x} in polynomial equations (up to x²); here {x} is inside a function or a denominator.");
        polynomial = new SortedDictionary<int, Sum>(polynomial.Where(p => p.Value.Terms.Count > 0).ToDictionary(p => p.Key, p => p.Value));
        var degree = polynomial.Count == 0 ? 0 : polynomial.Keys.Max();
        switch (degree)
        {
            case 0:
                throw new SymbolicError(sum.Terms.Count == 0 ? $"The equation holds for every {x}." : $"The equation has no {x} to solve for.");
            case 1:
                return Converter.Multiply(Of(polynomial, 0).Scaled(-Number.One), Converter.Inverse(Of(polynomial, 1)), expand: false).ToNode();
            case 2:
            {
                var (a, b, c) = (Of(polynomial, 2), Of(polynomial, 1), Of(polynomial, 0));
                var discriminant = b.Times(b).Plus(a.Times(c).Scaled(Number.Of(4.0)), negate: true);
                if (discriminant.Terms.Count == 0)   // a double root
                    return Converter.Multiply(b.Scaled(-Number.One), Converter.Inverse(a.Scaled(Number.Of(2.0))), expand: false).ToNode();
                if (discriminant.IsConstant(out var d) && d.Value < 0)
                    throw new SymbolicError($"The equation has no real {x}: its discriminant is negative.");
                var root = Converter.Power(discriminant, Number.Of(new Rational(1, 2)), expand: false);
                var twoA = Converter.Inverse(a.Scaled(Number.Of(2.0)));
                var minusB = b.Scaled(-Number.One);
                var plus = Converter.Multiply(minusB.Plus(root), twoA, expand: false);
                var minus = Converter.Multiply(minusB.Plus(root, negate: true), twoA, expand: false);
                if (discriminant.IsConstant(out var zero) && zero.IsZero)
                    return plus.ToNode();
                // Numbers in increasing order; else the − root first.
                var (first, second) = plus.IsConstant(out var p) && minus.IsConstant(out var m) && p.Value < m.Value ? (plus, minus) : (minus, plus);
                return new MatrixLiteral([[first.ToNode()], [second.ToNode()]], default);
            }
            case 3:
            {
                // A cubic with number coefficients: its real roots, exact where they are fractions.
                var coefficients = Enumerable.Range(0, 4).Select(k => Of(polynomial, k).Terms.Count == 0 ? Number.Zero
                    : Of(polynomial, k).IsConstant(out var n) ? n
                    : throw new SymbolicError($"solve finds the roots of a cubic in {x} when its coefficients are numbers.")).ToArray();
                var roots = RealRoots(coefficients, partial: true)!;
                return roots.Count == 1 ? roots[0].Root.ToNode()
                    : new MatrixLiteral(roots.Select(r => (IReadOnlyList<ExpressionNode>)[r.Root.ToNode()]).ToList(), default);
            }
            default:
                throw new SymbolicError($"solve handles equations up to {x}³ (this one has {x}^{degree}).");
        }
    }

    // A sum as a product: its common number and symbols taken out, and a quadratic in one
    // name with whole-number roots split into its two factors.
    private static ExpressionNode FactorOut(Sum sum)
    {
        if (sum.IsSingleTerm)
            return sum.ToNode();
        var terms = sum.Terms.ToList();

        // The common number: the coefficients' greatest common divisor (exact ones only), with
        // the sign of the first term as the result shows it.
        var common = Number.One;
        if (terms.All(t => t.Coefficient.Exact is not null))
        {
            var numerator = terms.Select(t => Math.Abs(t.Coefficient.Exact!.Value.Numerator)).Aggregate(Gcd);
            var denominator = terms.Select(t => t.Coefficient.Exact!.Value.Denominator).Aggregate(Lcm);
            common = Number.Of(new Rational(numerator, denominator));
            if (sum.ToNode() is UnaryExpression { Operator: UnaryOperator.Negate } or BinaryExpression { Left: UnaryExpression { Operator: UnaryOperator.Negate } })
                common = -common;
        }

        // The common symbols: each in every term, at its smallest (positive) power.
        var symbols = new SortedDictionary<string, Factor>(StringComparer.Ordinal);
        foreach (var (key, factor) in terms[0].Factors)
        {
            if (factor.Exponent.Value <= 0 || !terms.All(t => t.Factors.TryGetValue(key, out var f) && f.Exponent.Value > 0))
                continue;
            var least = terms.Select(t => t.Factors[key].Exponent).MinBy(e => e.Value);
            symbols[key] = factor with { Exponent = least };
        }

        var inner = new Sum();
        var divisor = new Term(common, new SortedDictionary<string, Factor>(symbols.ToDictionary(s => s.Key, s => s.Value with { Exponent = -s.Value.Exponent }), StringComparer.Ordinal));
        divisor.Coefficient = common.Inverse();
        foreach (var term in terms)
            inner.Add(term.Times(divisor));

        var parts = new List<ExpressionNode>();
        var outside = new Sum();
        outside.Add(new Term(common, symbols));
        if (!(common.IsOne && symbols.Count == 0))
            parts.Add(outside.ToNode());

        // a·x² + b·x + c with whole-number roots: a·(x − r₁)·(x − r₂).
        var names = inner.Terms.SelectMany(t => t.Factors.Values).Select(f => f.Base).OfType<VariableReference>().Select(v => v.Name).Distinct().ToList();
        if (names.Count == 1 && Polynomial(inner, names[0]) is { } polynomial && polynomial.Keys.Max() == 2
            && polynomial.Values.All(c => c.IsConstant(out var n) && n.IsInteger))
        {
            Of(polynomial, 2).IsConstant(out var a);
            Of(polynomial, 1).IsConstant(out var b);
            Of(polynomial, 0).IsConstant(out var c);
            var d = b.Value * b.Value - 4 * a.Value * c.Value;
            var root = Math.Sqrt(d);
            if (d >= 0 && root == Math.Floor(root))
            {
                var r1 = (-b.Value + root) / (2 * a.Value);
                var r2 = (-b.Value - root) / (2 * a.Value);
                if (r1 == Math.Floor(r1) && r2 == Math.Floor(r2))
                {
                    if (!a.IsOne)
                        parts = parts.Count == 0 ? [new NumberLiteral(a.Value, default)] : [Product([.. parts, new NumberLiteral(a.Value, default)])];
                    var x = new VariableReference(names[0], default);
                    ExpressionNode Less(double r) => r == 0 ? x : new BinaryExpression(r > 0 ? BinaryOperator.Subtract : BinaryOperator.Add, x, new NumberLiteral(Math.Abs(r), default), default, default);
                    parts.Add(Less(r2));
                    if (r1 == r2)
                        parts[^1] = new BinaryExpression(BinaryOperator.Power, parts[^1], new NumberLiteral(2, default), default, default);
                    else
                        parts.Add(Less(r1));
                    return Product(parts);
                }
            }
        }
        parts.Add(inner.ToNode());
        return Product(parts);

        static ExpressionNode Product(List<ExpressionNode> parts) =>
            parts.Skip(1).Aggregate(parts[0], (a, b) => new BinaryExpression(BinaryOperator.Multiply, a, b, default, default));
    }

    private static int Gcd(int a, int b) => b == 0 ? Math.Max(a, 1) : Gcd(b, a % b);

    private static int Lcm(int a, int b) => checked(a / Gcd(a, b) * b);

    private sealed partial class Converter
    {
        // ∫ from a to b of f dx, as F(b) − F(a) with F an antiderivative found term by term.
        private Sum Integral(IntegralExpression integral, HashSet<string> symbols, bool expand)
        {
            var x = integral.Variable;
            var withVariable = new HashSet<string>(symbols, StringComparer.Ordinal) { x };
            var antiderivative = new Sum();
            foreach (var term in From(integral.Integrand, withVariable, expand).Terms)
                antiderivative = antiderivative.Plus(Antiderivative(term, x, withVariable));
            var at = antiderivative.ToNode();
            ExpressionNode Value(ExpressionNode bound) => Substitute(at, new Dictionary<string, ExpressionNode>(StringComparer.Ordinal) { [x] = bound });
            return From(Value(integral.Upper), symbols, expand).Plus(From(Value(integral.Lower), symbols, expand), negate: true);
        }

        private Sum Antiderivative(Term term, string x, HashSet<string> symbols)
        {
            var depending = term.Factors.Where(f => SymbolicDerivative.Depends(f.Value.Base, x)).ToList();
            var rest = new Sum();
            rest.Add(new Term(term.Coefficient, new SortedDictionary<string, Factor>(term.Factors.Where(f => !SymbolicDerivative.Depends(f.Value.Base, x)).ToDictionary(f => f.Key, f => f.Value), StringComparer.Ordinal)));
            var variable = new VariableReference(x, default);
            if (depending.Count == 0)
                return Multiply(rest, Sum.Atom(variable, Number.One), expand: false);
            if (depending.Count > 1)
                throw new SymbolicError($"OCP cannot integrate this product symbolically; try expand(…) inside the integral, or = for its value.");

            var factor = depending[0].Value;
            var n = factor.Exponent;
            ExpressionNode result;
            if (factor.Base is VariableReference)
            {
                // ∫ xⁿ dx = xⁿ⁺¹/(n + 1); ∫ 1/x dx = ln x.
                result = n.Value == -1
                    ? new FunctionCall("ln", default, [variable], default)
                    : Divide(new BinaryExpression(BinaryOperator.Power, variable, (n + Number.One).ToNode(), default, default), (n + Number.One).ToNode());
            }
            else if (factor.Base is FunctionCall { Arguments: [var argument] } call && n.IsOne && Linear(argument, x, symbols) is { } a)
            {
                // sin, cos, exp, sinh, cosh of a·x + b.
                ExpressionNode Of(string name) => new FunctionCall(name, default, [argument], default);
                result = call.Name switch
                {
                    "sin" => new UnaryExpression(UnaryOperator.Negate, Of("cos"), default),
                    "cos" => Of("sin"),
                    "exp" => Of("exp"),
                    "sinh" => Of("cosh"),
                    "cosh" => Of("sinh"),
                    _ => throw new SymbolicError($"OCP cannot integrate {call.Name}(…) symbolically; use = for the integral's value."),
                };
                result = Divide(result, a.ToNode());
            }
            else if (Linear(factor.Base, x, symbols) is { } slope)
            {
                // (a·x + b)ⁿ: (a·x + b)ⁿ⁺¹/((n + 1)·a); n = −1: ln(a·x + b)/a.
                result = n.Value == -1
                    ? Divide(new FunctionCall("ln", default, [factor.Base], default), slope.ToNode())
                    : Divide(new BinaryExpression(BinaryOperator.Power, factor.Base, (n + Number.One).ToNode(), default, default), ((n + Number.One) * slope).ToNode());
            }
            else
                throw new SymbolicError("OCP cannot integrate this symbolically; use = for the integral's value.");
            return Multiply(rest, From(result, symbols, expand: false), expand: false);
        }

        private static ExpressionNode Divide(ExpressionNode a, ExpressionNode b) => new BinaryExpression(BinaryOperator.Divide, a, b, default, default);

        // a in a·x + b, when the expression is that (a a number); else null.
        private Number? Linear(ExpressionNode node, string x, HashSet<string> symbols)
        {
            if (Polynomial(From(node, symbols, expand: true), x) is not { } polynomial || polynomial.Keys.Any(k => k > 1) || !polynomial.ContainsKey(1))
                return null;
            return polynomial[1].IsConstant(out var a) && !a.IsZero ? a : null;
        }
    }

    private sealed partial class Converter
    {
        private const int MaxLHopital = 6;

        // lim x→a of f: f at a; 0/0 by L'Hôpital's rule; at ±∞, a ratio of polynomials by their
        // highest powers.
        private Sum Limit(string x, ExpressionNode target, ExpressionNode body, HashSet<string> symbols)
        {
            var withVariable = new HashSet<string>(symbols, StringComparer.Ordinal) { x };
            var direction = target switch
            {
                VariableReference { Name: "infinity" } => 1,
                UnaryExpression { Operator: UnaryOperator.Negate, Operand: VariableReference { Name: "infinity" } } => -1,
                _ => 0,
            };
            return direction == 0 ? Approach(body, x, target, symbols, 0) : AtInfinity(body, x, direction, withVariable);
        }

        private Sum At(ExpressionNode node, string x, ExpressionNode target, HashSet<string> symbols) =>
            From(Substitute(node, new Dictionary<string, ExpressionNode>(StringComparer.Ordinal) { [x] = target }), symbols, expand: false);

        private Sum Approach(ExpressionNode f, string x, ExpressionNode target, HashSet<string> symbols, int depth)
        {
            if (f is BinaryExpression { Operator: BinaryOperator.Divide } fraction)
            {
                var top = At(fraction.Left, x, target, symbols);
                var bottom = At(fraction.Right, x, target, symbols);
                if (bottom.IsConstant(out var b) && b.IsZero)
                {
                    if (!(top.IsConstant(out var t) && t.IsZero))
                        throw new SymbolicError($"The limit is infinite: the denominator goes to 0 as {x} goes there.");
                    if (depth >= MaxLHopital)
                        throw new SymbolicError("OCP cannot find this limit symbolically.");
                    var dTop = SymbolicDerivative.Differentiate(fraction.Left, x);
                    var dBottom = SymbolicDerivative.Differentiate(fraction.Right, x);
                    if (dTop is null || dBottom is null)
                        throw new SymbolicError("OCP cannot find this limit symbolically.");
                    return Approach(new BinaryExpression(BinaryOperator.Divide, dTop, dBottom, default, default), x, target, symbols, depth + 1);
                }
                return Multiply(top, Inverse(bottom), expand: false);
            }
            try
            {
                return At(f, x, target, symbols);
            }
            catch (SymbolicError)
            {
                // A sum or product with a 0/0 inside it: as one fraction.
                var simplified = From(f, new HashSet<string>(symbols, StringComparer.Ordinal) { x }, expand: true).ToNode();
                if (simplified is BinaryExpression { Operator: BinaryOperator.Divide } && depth < MaxLHopital && !ReferenceEquals(simplified, f))
                    return Approach(simplified, x, target, symbols, depth + 1);
                throw;
            }
        }

        private Sum AtInfinity(ExpressionNode f, string x, int direction, HashSet<string> withVariable)
        {
            var (top, bottom) = f is BinaryExpression { Operator: BinaryOperator.Divide } fraction ? (fraction.Left, fraction.Right) : (f, (ExpressionNode)new NumberLiteral(1, default));
            var p = Polynomial(From(top, withVariable, expand: true), x);
            var q = Polynomial(From(bottom, withVariable, expand: true), x);
            if (p is null || q is null)
                throw new SymbolicError($"OCP finds limits at ∞ of ratios of polynomials in {x}; this one is not.");
            p = new SortedDictionary<int, Sum>(p.Where(e => e.Value.Terms.Count > 0).ToDictionary(e => e.Key, e => e.Value));
            q = new SortedDictionary<int, Sum>(q.Where(e => e.Value.Terms.Count > 0).ToDictionary(e => e.Key, e => e.Value));
            if (q.Count == 0)
                throw new SymbolicError("Division by zero.");
            var (m, n) = (p.Count == 0 ? 0 : p.Keys.Max(), q.Keys.Max());
            if (p.Count == 0 || m < n)
                return new Sum();
            if (m > n)
                throw new SymbolicError($"The limit is infinite: the expression grows without bound as {x} goes to {(direction > 0 ? "∞" : "−∞")}.");
            return Multiply(p[m], Inverse(q[n]), expand: false);
        }
    }
}
