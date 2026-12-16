using System.Globalization;
using System.Text;

namespace OCP.Engine.Syntax;

/// <summary>
/// A formula as one line of readable text, as it reads on the worksheet: 2·x², √16, d/dt t³,
/// [1, 2; 3, 4]. Used where LaTeX cannot be shown (the ribbon's tool tips).
/// </summary>
public static class ExpressionText
{
    private static readonly string Superscripts = "⁰¹²³⁴⁵⁶⁷⁸⁹";

    /// <summary>A statement as written: a := 2, f(x) := 2·x, 2 + 3 =, t + t →; null for other kinds.</summary>
    public static string? Write(Statement statement) => statement switch
    {
        Definition d => $"{Name(d.Name)} {(d.Global ? "≡" : ":=")} {Write(d.Expression)}{(d.Symbolic ? " →" : "")}",
        FunctionDefinition f => $"{Name(f.Name)}({string.Join(", ", f.Parameters.Select(p => Name(p.Name)))}) := {Write(f.Body)}{(f.Symbolic ? " →" : "")}",
        EvaluationStatement e => $"{Write(e.Expression)} {(e.Symbolic ? "→" : "=")}",
        _ => null,
    };

    public static string Write(ExpressionNode node) => Write(node, 0, inArgument: false);

    private static int Precedence(ExpressionNode node) => node switch
    {
        BinaryExpression { Operator: BinaryOperator.Or } => 1,
        BinaryExpression { Operator: BinaryOperator.And } => 2,
        BinaryExpression { Operator: >= BinaryOperator.Less and <= BinaryOperator.NotEqual } => 3,
        BinaryExpression { Operator: BinaryOperator.Add or BinaryOperator.Subtract } => 4,
        BinaryExpression { Operator: BinaryOperator.Multiply or BinaryOperator.Divide } => 5,
        UnaryExpression => 6,
        NumberLiteral { Value: < 0 } => 6,
        BinaryExpression { Operator: BinaryOperator.Power } => 7,
        _ => 8,
    };

    private static string Write(ExpressionNode node, int context, bool inArgument)
    {
        string W(ExpressionNode n, int c) => Write(n, c, inArgument);
        string Arg(ExpressionNode n) => Write(n, 0, inArgument: true);
        string Args(IEnumerable<ExpressionNode> list) => string.Join(", ", list.Select(Arg));

        var text = node switch
        {
            NumberLiteral n => Number(n.Value),
            ImaginaryLiteral i => (i.Value == 1 ? "" : Number(i.Value)) + "i",
            TextLiteral t => $"\"{t.Text}\"",
            QuantityLiteral { Number: 1 } q => Unit(q.Unit.Symbol),
            QuantityLiteral q => $"{Number(q.Number)} {Unit(q.Unit.Symbol)}",
            VariableReference v => v.Name == "infinity" ? "∞" : Name(v.Name),
            UnaryExpression { Operator: UnaryOperator.Negate } u => "−" + W(u.Operand, 6),
            UnaryExpression { Operator: UnaryOperator.Not } u => "¬" + W(u.Operand, 6),
            UnaryExpression u => W(u.Operand, context),
            BinaryExpression { Operator: BinaryOperator.Power } b => Power(W(b.Left, 8), b.Right, inArgument),
            BinaryExpression b => $"{W(b.Left, Precedence(b))} {Operator(b.Operator, inArgument)} {W(b.Right, Precedence(b) + 1)}",
            RangeLiteral r => r.Second is null ? $"{W(r.First, 5)}..{W(r.Last, 5)}" : $"{W(r.First, 5)}, {W(r.Second, 5)}..{W(r.Last, 5)}",
            MatrixLiteral m => $"[{string.Join("; ", m.Rows.Select(row => Args(row)))}]",
            IndexExpression x => $"{W(x.Target, 8)}[{Args(x.Indices)}]",
            ConditionalExpression c => $"if({string.Join(", ", c.Branches.SelectMany(b => new[] { Arg(b.Condition), Arg(b.Value) }).Concat(c.Otherwise is null ? [] : [Arg(c.Otherwise)]))})",
            SumExpression s => $"Σ({Name(s.Index)} = {Arg(s.Lower)}..{Arg(s.Upper)}) {W(s.Body, 5)}",
            IntegralExpression i => $"∫[{Arg(i.Lower)}, {Arg(i.Upper)}] {W(i.Integrand, 5)} d{Name(i.Variable)}",
            FunctionCall c => Call(c, W, Arg, Args),
            _ => "…",
        };
        return Precedence(node) < context ? $"({text})" : text;
    }

    private static string Call(FunctionCall c, Func<ExpressionNode, int, string> w, Func<ExpressionNode, string> arg, Func<IEnumerable<ExpressionNode>, string> args) => c switch
    {
        { Name: "sqrt", Arguments: [var x] } => "√" + w(x, 8),
        { Name: "abs", Arguments: [var x] } => $"|{arg(x)}|",
        { Name: "transpose", Arguments: [var x] } => w(x, 8) + "ᵀ",
        { Name: "derivative", Arguments: [VariableReference v, var body] } => $"d/d{Name(v.Name)} {w(body, 5)}",
        { Name: "limit", Arguments: [VariableReference v, var target, var body] } => $"lim {Name(v.Name)}→{w(target, 8)} {w(body, 5)}",
        { Name: "antiderivative", Arguments: [VariableReference v, var body] } => $"∫ {w(body, 5)} d{Name(v.Name)}",
        { Name: "integral", Arguments: [VariableReference v, var lower, var upper, var body] } => $"∫[{arg(lower)}, {arg(upper)}] {w(body, 5)} d{Name(v.Name)}",
        { Name: "sum", Arguments: [VariableReference v, var lower, var upper, var body] } => $"Σ({Name(v.Name)} = {arg(lower)}..{arg(upper)}) {w(body, 5)}",
        _ => $"{Name(c.Name)}({args(c.Arguments)})",
    };

    // x², x⁻¹ for whole powers; x^(1/3) otherwise.
    private static string Power(string basis, ExpressionNode exponent, bool inArgument)
    {
        var value = exponent switch
        {
            NumberLiteral n => (double?)n.Value,
            UnaryExpression { Operator: UnaryOperator.Negate, Operand: NumberLiteral n } => -n.Value,
            _ => null,
        };
        if (value is { } v && v == Math.Floor(v) && Math.Abs(v) < 1000)
        {
            var digits = ((int)Math.Abs(v)).ToString(CultureInfo.InvariantCulture).Select(d => Superscripts[d - '0']);
            return basis + (v < 0 ? "⁻" : "") + string.Concat(digits);
        }
        return $"{basis}^{Write(exponent, 8, inArgument)}";
    }

    private static string Operator(BinaryOperator op, bool inArgument) => op switch
    {
        BinaryOperator.Add => "+",
        BinaryOperator.Subtract => "−",
        BinaryOperator.Multiply => "·",
        BinaryOperator.Divide => "/",
        BinaryOperator.Less => "<",
        BinaryOperator.LessOrEqual => "≤",
        BinaryOperator.Greater => ">",
        BinaryOperator.GreaterOrEqual => "≥",
        BinaryOperator.Equal => inArgument ? "=" : "==",   // an equation in solve(…), a test elsewhere
        BinaryOperator.NotEqual => "≠",
        BinaryOperator.And => "∧",
        BinaryOperator.Or => "∨",
        _ => "?",
    };

    /// <summary>A unit symbol with its powers raised: m/s^2 → m/s².</summary>
    public static string Unit(string symbol) =>
        System.Text.RegularExpressions.Regex.Replace(symbol, @"\^(-?)(\d+)", m =>
            (m.Groups[1].Length > 0 ? "⁻" : "") + string.Concat(m.Groups[2].Value.Select(d => Superscripts[d - '0'])));

    private static string Number(double value)
    {
        var text = value.ToString("G6", CultureInfo.InvariantCulture);
        return text.StartsWith('-') ? "−" + text[1..] : text;
    }

    // x_1 → x₁ when every character has a subscript form; else as written.
    private static string Name(string name)
    {
        var bar = name.IndexOf('_');
        if (bar <= 0 || bar == name.Length - 1)
            return name == "pi" ? "π" : name;
        const string plain = "0123456789aehijklmnoprstuvx", lowered = "₀₁₂₃₄₅₆₇₈₉ₐₑₕᵢⱼₖₗₘₙₒₚᵣₛₜᵤᵥₓ";
        var sub = new StringBuilder(name[..bar]);
        foreach (var ch in name[(bar + 1)..])
        {
            var at = plain.IndexOf(ch);
            if (at < 0)
                return name;
            sub.Append(lowered[at]);
        }
        return sub.ToString();
    }
}
