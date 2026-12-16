using System.Globalization;
using System.Text;
using OCP.Core.Formatting;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Engine.Solving;
using OCP.Engine.Syntax;

namespace OCP.Engine.Symbolic;

/// <summary>Why an expression cannot be evaluated symbolically; the message says so in words.</summary>
public sealed class SymbolicError(string message) : Exception(message);

/// <summary>
/// Symbolic evaluation, as Mathcad's →: an expression simplified as written, with names that
/// have plain (dimensionless) values above put in, and every other name kept as a symbol.
/// Like terms are collected (x + x → 2·x, x·x → x²), constants folded with exact fractions
/// (x/3 + x/6 → x/2), d/dx differentiated, and expand(…) multiplies out products and whole
/// powers of sums. Units, matrices, sums and integrals are beyond it and say so.
/// </summary>
public static partial class SymbolicEngine
{
    private const int MaxExpandedTerms = 2000;

    /// <summary>The simplified expression, as LaTeX for the page.</summary>
    public static string Evaluate(ExpressionNode expression, IScope scope)
    {
        // float(e, n) →: e simplified, then every part without symbols as an n-digit number.
        if (expression is FunctionCall { Name: "float" } call && scope.Lookup("float") is null)
        {
            var digits = call.Arguments switch
            {
                [_] => 15,
                [_, NumberLiteral { Value: >= 1 and <= 15 } n] when n.Value == Math.Floor(n.Value) => (int)n.Value,
                _ => throw new SymbolicError("float takes what to work out and, if wanted, its digits (1 to 15): float(π, 4) →."),
            };
            return ExpressionLatex.Write(Float(Result(call.Arguments[0], scope), scope, digits),
                NumberFormat.Default with { SignificantDigits = digits, ScientificAbove = 1e15 });
        }
        return ExpressionLatex.Write(Result(expression, scope));
    }

    // Each largest part with no symbols left (√2, π/3, a unit-free product), as a number.
    private static ExpressionNode Float(ExpressionNode node, IScope scope, int digits)
    {
        if (node is not NumberLiteral && Evaluator.Evaluate(node, scope).Result is ScalarValue { Quantity: { Dimension.IsDimensionless: true } quantity })
            return new NumberLiteral(double.Parse(quantity.Magnitude.ToString("G" + digits, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), default);
        return node switch
        {
            UnaryExpression u => u with { Operand = Float(u.Operand, scope, digits) },
            BinaryExpression b => b with { Left = Float(b.Left, scope, digits), Right = Float(b.Right, scope, digits) },
            FunctionCall c => c with { Arguments = c.Arguments.Select(a => Float(a, scope, digits)).ToList() },
            _ => node,
        };
    }

    /// <summary>A function's body simplified, its parameters kept as symbols whatever they are defined as above.</summary>
    public static string Evaluate(ExpressionNode body, IScope scope, IEnumerable<string> parameters) =>
        ExpressionLatex.Write(new Converter(scope).From(body, new HashSet<string>(parameters, StringComparer.Ordinal), expand: false).ToNode());

    /// <summary>The simplified expression, the given names kept as symbols (and a worksheet's functions opened up).</summary>
    public static ExpressionNode Simplify(ExpressionNode expression, IScope scope, IEnumerable<string> symbols) =>
        new Converter(scope).From(expression, new HashSet<string>(symbols, StringComparer.Ordinal), expand: false).ToNode();

    /// <summary>The simplified expression.</summary>
    public static ExpressionNode Simplify(ExpressionNode expression, IScope scope) =>
        new Converter(scope).From(expression, new HashSet<string>(StringComparer.Ordinal), expand: false).ToNode();

    // --- Numbers: exact fractions while they fit, else doubles -----------------------------

    internal readonly record struct Number(Rational? Exact, double Value)
    {
        public static Number Of(double value) =>
            value == Math.Floor(value) && Math.Abs(value) < int.MaxValue ? new(new Rational((int)value), value)
            : Rational.TryFromDouble(value, 10_000, out var r) && Math.Abs((double)r.Numerator / r.Denominator - value) <= 1e-15 * Math.Abs(value) ? new(r, value)
            : new(null, value);

        public static Number Of(Rational r) => new(r, (double)r.Numerator / r.Denominator);

        public static readonly Number Zero = Of(0.0), One = Of(1.0);

        public bool IsZero => Value == 0;

        public bool IsOne => Value == 1;

        public bool IsInteger => Exact is { Denominator: 1 };

        public static Number operator +(Number a, Number b) => Combine(a, b, (x, y) => x + y, (x, y) => x + y);

        public static Number operator *(Number a, Number b) => Combine(a, b, (x, y) => x * y, (x, y) => x * y);

        public static Number operator -(Number a) => a.Exact is { } r ? Of(-r) : new(null, -a.Value);

        public Number Inverse() =>
            Exact is { Numerator: not 0 } r ? Of(new Rational(r.Denominator * Math.Sign(r.Numerator), Math.Abs(r.Numerator))) : new(null, 1 / Value);

        public Number Power(int n)
        {
            var result = One;
            var basis = n < 0 ? Inverse() : this;
            for (var k = 0; k < Math.Abs(n); k++)
                result *= basis;
            return result;
        }

        private static Number Combine(Number a, Number b, Func<Rational, Rational, Rational> exact, Func<double, double, double> approximate)
        {
            if (a.Exact is { } x && b.Exact is { } y)
            {
                try
                {
                    return Of(exact(x, y));
                }
                catch (OverflowException)
                {
                }
            }
            return new(null, approximate(a.Value, b.Value));
        }

        // 10, 100, 1000…: a fraction that came from decimals (0.031), shown as one; 1/120 stays a fraction.
        internal static bool PowerOfTen(int n)
        {
            while (n % 10 == 0)
                n /= 10;
            return n == 1;
        }

        public ExpressionNode ToNode() =>
            Exact is { Denominator: not 1 } r && !PowerOfTen(r.Denominator)
                ? new BinaryExpression(BinaryOperator.Divide, new NumberLiteral(r.Numerator, default), new NumberLiteral(r.Denominator, default), default, default)
                : new NumberLiteral(Value, default);
    }

    // --- A sum of terms, each a coefficient times factors (a base to an exponent) ------------

    private sealed record Factor(string Key, ExpressionNode Base, Number Exponent);

    private sealed class Term(Number coefficient, SortedDictionary<string, Factor> factors)
    {
        public Number Coefficient { get; set; } = coefficient;

        public SortedDictionary<string, Factor> Factors { get; } = factors;

        public string Key => string.Join("·", Factors.Values.Select(f => $"{f.Key}^{f.Exponent.Value.ToString("R", CultureInfo.InvariantCulture)}"));

        public double Degree => Factors.Values.Sum(f => f.Exponent.Value);

        public Term Times(Term other)
        {
            var factors = new SortedDictionary<string, Factor>(Factors, StringComparer.Ordinal);
            foreach (var (key, factor) in other.Factors)
            {
                if (factors.TryGetValue(key, out var mine))
                {
                    var exponent = mine.Exponent + factor.Exponent;
                    if (exponent.IsZero)
                        factors.Remove(key);
                    else
                        factors[key] = mine with { Exponent = exponent };
                }
                else
                    factors[key] = factor;
            }
            return new Term(Coefficient * other.Coefficient, factors);
        }
    }

    private sealed class Sum
    {
        private readonly Dictionary<string, Term> _terms = new(StringComparer.Ordinal);

        public IReadOnlyCollection<Term> Terms => _terms.Values;

        public static Sum Constant(Number value)
        {
            var sum = new Sum();
            sum.Add(new Term(value, new SortedDictionary<string, Factor>(StringComparer.Ordinal)));
            return sum;
        }

        public static Sum Atom(ExpressionNode node, Number exponent)
        {
            var sum = new Sum();
            var key = ExpressionLatex.Write(node);
            sum.Add(new Term(Number.One, new SortedDictionary<string, Factor>(StringComparer.Ordinal) { [key] = new Factor(key, node, exponent) }));
            return sum;
        }

        public void Add(Term term)
        {
            if (term.Coefficient.IsZero)
                return;
            var key = term.Key;
            if (_terms.TryGetValue(key, out var same))
            {
                same.Coefficient += term.Coefficient;
                if (same.Coefficient.IsZero)
                    _terms.Remove(key);
            }
            else
                _terms[key] = new Term(term.Coefficient, new SortedDictionary<string, Factor>(term.Factors, StringComparer.Ordinal));
        }

        public Sum Plus(Sum other, bool negate = false)
        {
            var sum = new Sum();
            foreach (var term in Terms)
                sum.Add(term);
            foreach (var term in other.Terms)
                sum.Add(negate ? new Term(-term.Coefficient, term.Factors) : term);
            return sum;
        }

        public Sum Scaled(Number by)
        {
            var sum = new Sum();
            foreach (var term in Terms)
                sum.Add(new Term(term.Coefficient * by, term.Factors));
            return sum;
        }

        public Sum Times(Sum other)
        {
            if (Terms.Count * other.Terms.Count > MaxExpandedTerms)
                throw new SymbolicError("The product has too many terms to multiply out.");
            var sum = new Sum();
            foreach (var a in Terms)
                foreach (var b in other.Terms)
                    sum.Add(a.Times(b));
            return sum;
        }

        public bool IsConstant(out Number value)
        {
            var constant = Terms.Count == 0 || Terms.Count == 1 && Terms.Single().Factors.Count == 0;
            value = constant && Terms.Count == 1 ? Terms.Single().Coefficient : Number.Zero;
            return constant;
        }

        public bool IsSingleTerm => Terms.Count <= 1;

        public ExpressionNode ToNode()
        {
            if (Terms.Count == 0)
                return new NumberLiteral(0, default);
            // Highest powers first, then by name; constants last.
            var ordered = Terms.OrderBy(t => t.Factors.Count == 0 ? 1 : 0).ThenByDescending(t => t.Degree).ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
            ExpressionNode? result = null;
            foreach (var term in ordered)
            {
                var negative = term.Coefficient.Value < 0;
                var node = TermNode(negative ? new Term(-term.Coefficient, term.Factors) : term);
                result = result is null
                    ? negative ? new UnaryExpression(UnaryOperator.Negate, node, default) : node
                    : new BinaryExpression(negative ? BinaryOperator.Subtract : BinaryOperator.Add, result, node, default, default);
            }
            return result!;
        }

        // coefficient · factors with positive powers, over the negative ones: (2/3)·x²/y → \frac{2x^2}{3y}.
        private static ExpressionNode TermNode(Term term)
        {
            term = WithNamedUnit(term);
            var top = new List<ExpressionNode>();
            var bottom = new List<ExpressionNode>();
            var c = term.Coefficient;
            // A fraction over 10, 100, 1000… came from decimals: shown as one (0.031, not 31/1000).
            if (c.Exact is { } r && !Number.PowerOfTen(r.Denominator))
            {
                if (r.Numerator != 1 || term.Factors.Count == 0)
                    top.Add(new NumberLiteral(r.Numerator, default));
                if (r.Denominator != 1)
                    bottom.Add(new NumberLiteral(r.Denominator, default));
            }
            else if (!c.IsOne || term.Factors.Count == 0)
                top.Add(new NumberLiteral(c.Value, default));
            foreach (var factor in term.Factors.Values.OrderBy(f => f.Base is QuantityLiteral ? 1 : 0))
            {
                if (factor.Exponent.Value > 0)
                    top.Add(Power(factor.Base, factor.Exponent));
                else
                    bottom.Add(Power(factor.Base, -factor.Exponent));
            }
            ExpressionNode Product(List<ExpressionNode> parts) =>
                parts.Count == 0 ? new NumberLiteral(1, default) : parts.Skip(1).Aggregate(parts[0], (a, b) => new BinaryExpression(BinaryOperator.Multiply, a, b, default, default));
            return bottom.Count == 0 ? Product(top) : new BinaryExpression(BinaryOperator.Divide, Product(top), Product(bottom), default, default);
        }

        private static ExpressionNode Power(ExpressionNode basis, Number exponent) =>
            exponent.IsOne ? basis
            : exponent.Exact is { Numerator: 1, Denominator: 2 } ? new FunctionCall("sqrt", default, [basis], default)
            : new BinaryExpression(BinaryOperator.Power, basis, exponent.ToNode(), default, default);
    }

    // --- From the syntax tree ----------------------------------------------------------------

    private sealed partial class Converter(IScope scope)
    {
        private int _depth;

        // `symbols`: names kept as symbols whatever they are defined as (a function's own
        // parameters, the variable of d/dx).
        public Sum From(ExpressionNode node, HashSet<string> symbols, bool expand)
        {
            if (++_depth > 200)
                throw new SymbolicError("The expression is nested too deeply.");
            try
            {
                return Convert(node, symbols, expand);
            }
            finally
            {
                _depth--;
            }
        }

        private Sum Convert(ExpressionNode node, HashSet<string> symbols, bool expand)
        {
            switch (node)
            {
                case NumberLiteral n:
                    return Sum.Constant(Number.Of(n.Value));
                case QuantityLiteral quantity:
                    return QuantityInBaseUnits(quantity);
                case ImaginaryLiteral:
                    throw new SymbolicError("Symbolic evaluation works with real numbers; complex ones give their value with =.");
                case TextLiteral:
                    throw new SymbolicError("A text has no symbolic value.");
                case VariableReference v:
                    if (!symbols.Contains(v.Name) && scope.Lookup(v.Name) is VariableBinding { Value: ScalarValue { Quantity: { Dimension.IsDimensionless: true } q } })
                        return Sum.Constant(Number.Of(q.Magnitude));
                    return Sum.Atom(new VariableReference(v.Name == "pi" && scope.Lookup("pi") is null ? "π" : v.Name, default), Number.One);
                case UnaryExpression { Operator: UnaryOperator.Negate } u:
                    return From(u.Operand, symbols, expand).Scaled(-Number.One);
                case UnaryExpression { Operator: UnaryOperator.Plus } u:
                    return From(u.Operand, symbols, expand);
                case BinaryExpression b:
                    return Binary(b, symbols, expand);
                case FunctionCall call:
                    return Call(call, symbols, expand);
                case IntegralExpression integral:
                    return Integral(integral, symbols, expand);
                default:
                    throw new SymbolicError($"Symbolic evaluation does not handle {Describe(node)} yet.");
            }
        }

        private Sum Binary(BinaryExpression b, HashSet<string> symbols, bool expand)
        {
            var left = From(b.Left, symbols, expand);
            switch (b.Operator)
            {
                case BinaryOperator.Add:
                    return left.Plus(From(b.Right, symbols, expand));
                case BinaryOperator.Subtract:
                    return left.Plus(From(b.Right, symbols, expand), negate: true);
                case BinaryOperator.Multiply:
                    return Multiply(left, From(b.Right, symbols, expand), expand);
                case BinaryOperator.Divide:
                {
                    var right = From(b.Right, symbols, expand);
                    if (right.IsConstant(out var divisor))
                        return divisor.IsZero ? throw new SymbolicError("Division by zero.") : left.Scaled(divisor.Inverse());
                    return Multiply(left, Inverse(right), expand);
                }
                case BinaryOperator.Power:
                {
                    var exponent = From(b.Right, symbols, expand);
                    if (!exponent.IsConstant(out var n))
                        return Sum.Atom(new BinaryExpression(BinaryOperator.Power, left.ToNode(), exponent.ToNode(), default, default), Number.One);
                    return Power(left, n, expand);
                }
                default:
                    throw new SymbolicError("Symbolic evaluation does not handle comparisons.");
            }
        }

        // A product: a single term multiplies through (2·(x + 1) → 2·x + 2); two sums stay a
        // product unless expanded.
        internal static Sum Multiply(Sum a, Sum b, bool expand) =>
            expand || a.IsSingleTerm || b.IsSingleTerm ? a.Times(b) : a.Times(AsFactor(b));

        // A sum kept whole, as one factor.
        private static Sum AsFactor(Sum sum, Number? exponent = null) =>
            sum.IsSingleTerm ? sum : Sum.Atom(sum.ToNode(), exponent ?? Number.One);

        internal static Sum Inverse(Sum sum)
        {
            if (sum.IsSingleTerm)
            {
                var term = sum.Terms.Single();
                var inverse = new Sum();
                inverse.Add(new Term(term.Coefficient.Inverse(), new SortedDictionary<string, Factor>(
                    term.Factors.ToDictionary(f => f.Key, f => f.Value with { Exponent = -f.Value.Exponent }), StringComparer.Ordinal)));
                return inverse;
            }
            return Sum.Atom(sum.ToNode(), -Number.One);
        }

        internal static Sum Power(Sum basis, Number n, bool expand)
        {
            if (n.IsZero)
                return Sum.Constant(Number.One);
            if (basis.Terms.Count == 0)
                return n.Value > 0 ? new Sum() : throw new SymbolicError("Division by zero.");
            if (basis.IsConstant(out var whole) && whole.IsInteger && whole.Value > 1 && n.Exact is { Numerator: 1, Denominator: 2 })
            {
                var (outside, inside) = (1L, (long)whole.Value);
                for (long k = 2; k * k <= inside; k++)
                    while (inside % (k * k) == 0)
                    {
                        inside /= k * k;
                        outside *= k;
                    }
                return inside == 1 ? Sum.Constant(Number.Of((double)outside))
                    : Sum.Atom(new NumberLiteral(inside, default), n).Scaled(Number.Of((double)outside));
            }
            if (basis.IsConstant(out var c) && n.IsInteger)
                return Sum.Constant(c.Power(n.Exact!.Value.Numerator));
            if (basis.IsSingleTerm)
            {
                // (a·x²)^n: each power multiplied; the coefficient raised when that stays exact.
                var term = basis.Terms.Single();
                var raised = new Sum();
                var coefficient = n.IsInteger ? term.Coefficient.Power(n.Exact!.Value.Numerator) : term.Coefficient.IsOne ? Number.One : (Number?)null;
                if (coefficient is null)
                    return Sum.Atom(basis.ToNode(), n);
                raised.Add(new Term(coefficient.Value, new SortedDictionary<string, Factor>(
                    term.Factors.ToDictionary(f => f.Key, f => f.Value with { Exponent = f.Value.Exponent * n }), StringComparer.Ordinal)));
                return raised;
            }
            if (expand && n.IsInteger && n.Value is > 0 and <= 12)
            {
                var result = Sum.Constant(Number.One);
                for (var k = 0; k < (int)n.Value; k++)
                    result = result.Times(basis);
                return result;
            }
            return Sum.Atom(basis.ToNode(), n);
        }

        private Sum Call(FunctionCall call, HashSet<string> symbols, bool expand)
        {
            switch (call.Name)
            {
                case "expand" when call.Arguments.Count == 1:
                    return From(call.Arguments[0], symbols, expand: true);
                case "factor" when call.Arguments.Count == 1:
                    return From(call.Arguments[0], symbols, expand);   // factored only as the whole line
                case "solve":
                    throw new SymbolicError("solve(…) stands on its own before →: solve(a·x + b = 0, x) →.");
                case "float":
                    throw new SymbolicError("float(…) stands on its own before →: float(π/3, 4) →.");
                case "series" or "collect" or "parfrac" or "assume":
                    throw new SymbolicError($"{call.Name}(…) stands on its own before →: {call.Name}(…, x) →.");
                case "substitute" when call.Arguments.Count >= 2:
                {
                    // substitute(e, x = v, …): v put in for x, then simplified.
                    var values = new Dictionary<string, ExpressionNode>(StringComparer.Ordinal);
                    foreach (var argument in call.Arguments.Skip(1))
                    {
                        if (argument is not BinaryExpression { Operator: BinaryOperator.Equal, Left: VariableReference name } equation)
                            throw new SymbolicError("substitute takes the expression, then name = value for each: substitute(a·x², x = 2) →.");
                        values[name.Name] = equation.Right;
                    }
                    return From(Substitute(call.Arguments[0], values), symbols, expand);
                }
                case "antiderivative" when call.Arguments is [VariableReference variable, var body]:
                {
                    // ∫ f dx with no limits: an antiderivative (without its constant).
                    var withVariable = new HashSet<string>(symbols, StringComparer.Ordinal) { variable.Name };
                    var result = new Sum();
                    foreach (var term in From(body, withVariable, expand).Terms)
                        result = result.Plus(Antiderivative(term, variable.Name, withVariable));
                    return result;
                }
                case "limit" when call.Arguments is [VariableReference variable, var target, var body]:
                    return Limit(variable.Name, target, body, symbols);
                case "derivative" when call.Arguments is [VariableReference variable, var body]:
                {
                    // Differentiated as written, with its variable kept a symbol; then simplified.
                    var withVariable = new HashSet<string>(symbols, StringComparer.Ordinal) { variable.Name };
                    var simplified = From(body, withVariable, expand).ToNode();
                    var derivative = SymbolicDerivative.Differentiate(simplified, variable.Name)
                        ?? throw new SymbolicError($"OCP cannot differentiate this symbolically with respect to {variable.Name}.");
                    // Its variable stays a symbol in the result too: → shows the derivative as a formula.
                    return From(derivative, withVariable, expand);
                }
            }

            // A worksheet's own function: its body, with the arguments put in for its parameters.
            if (scope.Lookup(call.Name) is FunctionBinding { Function: var function })
            {
                if (function.Parameters.Count != call.Arguments.Count)
                    throw new SymbolicError($"'{call.Name}' takes {function.Parameters.Count} argument(s).");
                var arguments = function.Parameters.Zip(call.Arguments).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
                return From(Substitute(function.Body, arguments), symbols, expand);
            }
            if (!BuiltIns.Functions.ContainsKey(call.Name) && !BuiltIns.ComplexParts.Contains(call.Name))
                throw new SymbolicError($"Symbolic evaluation does not know the function '{call.Name}'.");

            var args = call.Arguments.Select(a => From(a, symbols, expand)).ToList();
            if (args.Count == 1 && args[0].IsConstant(out var x))
            {
                // Exact values only: sin 0 = 0, √9 = 3; √2 stays √2.
                double? exact = call.Name switch
                {
                    "sin" or "tan" or "asin" or "atan" or "sinh" or "tanh" when x.IsZero => 0,
                    "cos" or "cosh" or "exp" when x.IsZero => 1,
                    "ln" or "log" when x.IsOne => 0,
                    "abs" => Math.Abs(x.Value),
                    "sqrt" when x.Value >= 0 && Math.Sqrt(x.Value) is var root && root == Math.Floor(root) => root,
                    _ => null,
                };
                if (exact is { } value)
                    return Sum.Constant(Number.Of(value));
            }
            if (args.Count == 1 && call.Name is "sin" or "cos" or "tan" && args[0].Terms.Count == 1
                && args[0].Terms.Single() is { Factors.Count: 1 } t && t.Factors.Values.Single() is { Base: VariableReference { Name: "π" }, Exponent.IsOne: true }
                && t.Coefficient.Exact is { } k && (k.Denominator is 1 or 2))
            {
                // k·π with 2k whole: sin is 0 or ±1, cos ±1 or 0, tan 0 (or undefined).
                var half = k.Denominator == 2;
                var turns = (int)Math.Floor((double)k.Numerator / k.Denominator);
                var value = call.Name switch
                {
                    "sin" => half ? (((turns % 2) + 2) % 2 == 0 ? 1 : -1) : 0,
                    "cos" => half ? 0 : (((turns % 2) + 2) % 2 == 0 ? 1 : -1),
                    _ => half ? throw new SymbolicError("tan of an odd multiple of π/2 is not defined.") : 0,
                };
                return Sum.Constant(Number.Of((double)value));
            }
            if (call.Name == "sqrt" && args.Count == 1)
                return Power(args[0], Number.Of(new Rational(1, 2)), expand);
            return Sum.Atom(new FunctionCall(call.Name, default, args.Select(a => a.ToNode()).ToList(), default), Number.One);
        }

        private static string Describe(ExpressionNode node) => node switch
        {
            MatrixLiteral => "matrices",
            SumExpression => "sums",
            IntegralExpression => "integrals",
            ConditionalExpression => "conditions",
            IndexExpression => "indices",
            _ => "this expression",
        };
    }

    // The tree with names replaced by expressions (a function's arguments for its parameters).
    private static ExpressionNode Substitute(ExpressionNode node, IReadOnlyDictionary<string, ExpressionNode> values) => node switch
    {
        VariableReference v when values.TryGetValue(v.Name, out var value) => value,
        UnaryExpression u => u with { Operand = Substitute(u.Operand, values) },
        BinaryExpression b => b with { Left = Substitute(b.Left, values), Right = Substitute(b.Right, values) },
        FunctionCall c => c with { Arguments = c.Arguments.Select(a => Substitute(a, values)).ToList() },
        _ => node,
    };
}

/// <summary>An expression tree as LaTeX, with the parentheses its precedence needs.</summary>
public static class ExpressionLatex
{
    private static readonly Dictionary<string, string> Operators = new(StringComparer.Ordinal)
    {
        ["sin"] = @"\sin", ["cos"] = @"\cos", ["tan"] = @"\tan", ["cot"] = @"\cot", ["sec"] = @"\sec", ["csc"] = @"\csc",
        ["asin"] = @"\arcsin", ["acos"] = @"\arccos", ["atan"] = @"\arctan", ["sinh"] = @"\sinh", ["cosh"] = @"\cosh", ["tanh"] = @"\tanh",
        ["ln"] = @"\ln", ["log"] = @"\log", ["exp"] = @"\exp", ["min"] = @"\min", ["max"] = @"\max",
    };

    public static string Write(ExpressionNode node) => Write(node, 0, null);

    /// <summary>The tree as LaTeX, its numbers written in the given format (float, n: n digits).</summary>
    public static string Write(ExpressionNode node, NumberFormat format) => Write(node, 0, format);

    private static int Precedence(ExpressionNode node) => node switch
    {
        BinaryExpression { Operator: BinaryOperator.Add or BinaryOperator.Subtract } => 1,
        BinaryExpression { Operator: BinaryOperator.Multiply } => 2,
        BinaryExpression { Operator: BinaryOperator.Divide } => 4,   // a fraction bar groups both parts
        UnaryExpression => 3,
        BinaryExpression { Operator: BinaryOperator.Power } => 5,
        NumberLiteral { Value: < 0 } => 2,          // 2·(−3)
        QuantityLiteral { Number: not 1 } => 1,     // (2 m)·(3 m), (2 m)²
        _ => 6,
    };

    private static string Write(ExpressionNode node, int context, NumberFormat? format)
    {
        var text = node switch
        {
            NumberLiteral n => LatexFormatter.Number(n.Value, format),
            VariableReference v => v.Name == "infinity" ? @"\infty" : Names.Latex(v.Name),
            QuantityLiteral { Number: 1 } q => LatexFormatter.Unit(q.Unit.Symbol),
            QuantityLiteral q => $@"{LatexFormatter.Number(q.Number, format)}\,{LatexFormatter.Unit(q.Unit.Symbol)}",
            UnaryExpression { Operator: UnaryOperator.Negate } u => "-" + Write(u.Operand, 3, format),
            UnaryExpression u => Write(u.Operand, context, format),
            BinaryExpression { Operator: BinaryOperator.Add } b => $"{Write(b.Left, 1, format)}+{Write(b.Right, 1, format)}",
            BinaryExpression { Operator: BinaryOperator.Subtract } b => $"{Write(b.Left, 1, format)}-{Write(b.Right, 2, format)}",
            BinaryExpression { Operator: BinaryOperator.Multiply, Right: QuantityLiteral { Number: 1 } or BinaryExpression { Operator: BinaryOperator.Power, Left: QuantityLiteral { Number: 1 } } } b => $@"{Write(b.Left, 2, format)}\,{Write(b.Right, 3, format)}",
            BinaryExpression { Operator: BinaryOperator.Multiply } b => $@"{Write(b.Left, 2, format)}\cdot {Write(b.Right, 3, format)}",
            BinaryExpression { Operator: BinaryOperator.Divide } b => $@"\frac{{{Write(b.Left, 0, format)}}}{{{Write(b.Right, 0, format)}}}",
            BinaryExpression { Operator: BinaryOperator.Power } b => $"{Write(b.Left, 6, format)}^{{{Write(b.Right, 0, format)}}}",
            MatrixLiteral m => $@"\begin{{bmatrix}}{string.Join(@"\\", m.Rows.Select(row => string.Join("&", row.Select(e => Write(e, 0, format)))))}\end{{bmatrix}}",
            FunctionCall { Name: "sqrt", Arguments: [var radicand] } => $@"\sqrt{{{Write(radicand, 0, format)}}}",
            FunctionCall c => $@"{(Operators.TryGetValue(c.Name, out var op) ? op : BuiltIns.IsBuiltIn(c.Name) ? $@"\operatorname{{{c.Name}}}" : Names.Latex(c.Name))}\left({string.Join(",", c.Arguments.Select(a => Write(a, 0, format)))}\right)",
            _ => throw new SymbolicError("This expression cannot be shown."),
        };
        return Precedence(node) < context ? $@"\left({text}\right)" : text;
    }
}
