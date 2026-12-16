using OCP.Core.Diagnostics;
using OCP.Core.Units;

namespace OCP.Engine.Syntax;

/// <summary>The outcome of parsing: a tree on success, otherwise a diagnostic.</summary>
public sealed record ParseResult<T>(T? Node, Diagnostic? Error) where T : class
{
    public bool IsSuccess => Node is not null;
}

/// <summary>
/// Recursive-descent parser. Grammar, from lowest to highest precedence:
/// <code>
/// statement  := identifier ':=' expression
///             | '[' identifier ((',' | ';') identifier)* ']' ':=' expression ('=' unit?)?
///             | identifier '(' (identifier (',' identifier)*)? ')' ':=' expression
///             | expression ('=' unit?)?
/// expression := conjunction (('∨' | '||') conjunction)*
/// conjunction:= negation (('∧' | '&amp;&amp;') negation)*
/// negation   := ('¬' | '!') negation | comparison
/// comparison := sum (('&lt;' | '&lt;=' | '&gt;' | '&gt;=' | '==' | '!=') sum)*   a &lt; b &lt; c is (a &lt; b) ∧ (b &lt; c)
/// sum        := term (('+' | '-') term)*
/// term       := unary (('*' | '/') unary)*
/// unary      := ('+' | '-') unary | power
/// power      := postfix ('^' unary)?          right-associative, so 2^3^2 = 2^9
/// postfix    := primary ('[' expression (',' expression)? ']')*
/// primary    := number unit? | '"' text '"' | identifier ('(' arguments? ')')? | '(' expression ')'
///             | 'if' '(' expression ',' expression (',' expression ',' expression)* (',' expression)? ')'
///             | '[' expression (',' expression)* (';' expression (',' expression)*)* ']'
/// </code>
/// Units live in their own namespace and are only recognised in unit position (see
/// <see cref="ParseUnit"/>); everywhere else a name is a variable.
/// Unary minus binds looser than '^', so -2^2 = -4 as in written mathematics.
/// </summary>
public sealed class Parser
{
    /// <summary>Longest accepted input. Bounds the depth of left-associative operator chains.</summary>
    public const int MaxLength = 10_000;

    /// <summary>Deepest accepted nesting of parentheses, signs and powers.</summary>
    public const int MaxDepth = 200;

    /// <summary>Bounds on unit exponents: m^(1/100) is still accepted, m^1001 is not.</summary>
    public const int MaxExponentDenominator = 100;
    public const int MaxExponentNumerator = 1000;

    private readonly IReadOnlyList<Token> _tokens;
    private int _position;
    private int _depth;

    private Parser(IReadOnlyList<Token> tokens) => _tokens = tokens;

    public static ParseResult<ExpressionNode> ParseExpression(string text)
    {
        if (!TryPrepare(text, out var parser, out var error))
            return new(null, error);

        try
        {
            var expression = parser.ParseExpressionNode();
            parser.ExpectEnd();
            return new(expression, null);
        }
        catch (SyntaxError e)
        {
            return new(null, e.Diagnostic);
        }
    }

    public static ParseResult<Statement> ParseStatement(string text)
    {
        if (!TryPrepare(text, out var parser, out var error))
            return new(null, error);

        try
        {
            var statement = parser.ParseStatementNode();
            var marks = parser._tokens.Where(t => t.Kind == TokenKind.ColonEquals).ToList();
            if (marks.Any(t => t.Text == "≡"))
            {
                if (statement is not (Definition or FunctionDefinition or SeveralDefinition) || marks.Count != 1)
                    return new(null, new Diagnostic(DiagnosticCode.UnexpectedToken, "≡ defines a name for the whole worksheet, as in x ≡ 5; it is used once, in place of :=.", marks.First(t => t.Text == "≡").Span));
                statement = statement with { Global = true };
            }
            return new(statement, null);
        }
        catch (SyntaxError e)
        {
            return new(null, e.Diagnostic);
        }
    }

    private static bool TryPrepare(string text, out Parser parser, out Diagnostic? error)
    {
        parser = null!;

        if (text.Length > MaxLength)
        {
            error = new Diagnostic(
                DiagnosticCode.ExpressionTooLong,
                $"The expression is longer than {MaxLength} characters.",
                new TextSpan(MaxLength, text.Length - MaxLength));
            return false;
        }

        if (!Lexer.TryTokenize(text, out var tokens, out error))
            return false;

        if (tokens[0].Kind == TokenKind.EndOfInput)
        {
            error = new Diagnostic(DiagnosticCode.EmptyExpression, "The expression is empty.", new TextSpan(0, text.Length));
            return false;
        }

        parser = new Parser(tokens);
        return true;
    }

    private Token Current => _tokens[_position];

    private Token Peek(int offset) => _tokens[Math.Min(_position + offset, _tokens.Count - 1)];

    private Token Advance() => _tokens[_position++];

    private Statement ParseStatementNode()
    {
        if (Current.Kind == TokenKind.OpenBracket && IsSeveralHeader())
            return ParseSeveralDefinition();

        if (Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.OpenParen && IsFunctionHeader())
            return ParseFunctionDefinition();

        if (Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.OpenBracket && IsElementHeader())
            return ParseElementDefinition();

        if (Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.ColonEquals)
        {
            var name = Advance();
            Advance(); // :=
            if (Current.Kind == TokenKind.EndOfInput)
                throw Error(DiagnosticCode.EmptyExpression, $"The definition of '{name.Text}' has no expression after ':='.", Current.Span);

            var expression = ParseRangeOrExpression();
            if (Current.Kind == TokenKind.Arrow)
            {
                var arrow = Advance();
                ExpectEnd();
                return new Definition(name.Text, name.Span, expression, TextSpan.FromBounds(name.Span.Start, arrow.Span.End)) { Symbolic = true };
            }
            var (shows, unit, definitionEnd) = ParseResultRequest(expression.Span.End);
            ExpectEnd();
            return new Definition(name.Text, name.Span, expression, TextSpan.FromBounds(name.Span.Start, definitionEnd))
            {
                ShowsValue = shows,
                DisplayUnit = unit,
            };
        }

        var evaluated = ParseExpressionNode();
        if (Current.Kind == TokenKind.Arrow)
        {
            var arrow = Advance();
            ExpectEnd();
            return new EvaluationStatement(evaluated, null, TextSpan.FromBounds(evaluated.Span.Start, arrow.Span.End)) { Symbolic = true };
        }
        var (hasEquals, displayUnit, end) = ParseResultRequest(evaluated.Span.End);
        ExpectEnd();
        return new EvaluationStatement(evaluated, displayUnit, TextSpan.FromBounds(evaluated.Span.Start, end)) { HasEquals = hasEquals };
    }

    // An optional trailing '=' asking for the value, optionally followed by the unit to show it in.
    private (bool Shows, UnitAnnotation? Unit, int End) ParseResultRequest(int end)
    {
        if (Current.Kind != TokenKind.Equals)
            return (false, null, end);
        end = Advance().Span.End;
        if (Current.Kind == TokenKind.EndOfInput)
            return (true, null, end);
        // "= kip": one name that is not a unit is one the worksheet defines (kip := 1000 lbf).
        if (Current.Kind == TokenKind.Identifier && !UnitCatalog.Contains(Current.Text) && Peek(1).Kind == TokenKind.EndOfInput)
        {
            var own = Advance();
            return (true, UnitAnnotation.Own(own.Text, own.Span), own.Span.End);
        }
        var unit = ParseUnit();
        return (true, unit, unit.Span.End);
    }

    /// <summary>
    /// unit := factor (('*' | '/') factor)*   with no spaces around '*' and '/'
    /// factor := unitName ('^' ('+' | '-')* number)?
    /// A '*' or '/' continues the unit only when written tight against a known unit, so
    /// "3 kg*g" is kilogram-gram but "3 kg * g" multiplies by the variable g.
    /// </summary>
    private UnitAnnotation ParseUnit()
    {
        var start = Current.Span.Start;
        var unit = ParseUnitFactor();

        while (Current.Kind is TokenKind.Star or TokenKind.Slash
               && Peek(1).Kind == TokenKind.Identifier
               && UnitCatalog.Contains(Peek(1).Text)
               && AreAdjacent(_tokens[_position - 1], Current)
               && AreAdjacent(Current, Peek(1)))
        {
            var op = Advance();
            var next = ParseUnitFactor();
            if (unit.Offset != 0 || next.Offset != 0)
                throw AbsoluteTemperature(unit.Offset != 0 ? unit : next, TextSpan.FromBounds(start, _tokens[_position - 1].Span.End));
            unit = op.Kind == TokenKind.Star ? unit.Multiply(next) : unit.Divide(next);
        }

        return new UnitAnnotation(unit, TextSpan.FromBounds(start, _tokens[_position - 1].Span.End));
    }

    // 5 kip, 2 kip^2, 5 kip/ft: the number times the worksheet's names and OCP's units after it.
    private ExpressionNode ParseOwnUnit(Token number)
    {
        ExpressionNode Factor()
        {
            var name = Advance();
            ExpressionNode node = UnitCatalog.TryGet(name.Text, out var known) ? new QuantityLiteral(1, known, name.Span) : new VariableReference(name.Text, name.Span);
            if (Current.Kind != TokenKind.Caret || !AreAdjacent(name, Current))
                return node;
            var caret = Advance();
            var negative = false;
            while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
                negative ^= Advance().Kind == TokenKind.Minus;
            if (Current.Kind != TokenKind.Number)
                throw Error(DiagnosticCode.InvalidUnitExponent, "A unit exponent must be a number, e.g. kip^2.", TextSpan.FromBounds(caret.Span.Start, Current.Span.End));
            var power = Advance();
            return new BinaryExpression(BinaryOperator.Power, node, new NumberLiteral(negative ? -power.NumberValue : power.NumberValue, power.Span), caret.Span,
                TextSpan.FromBounds(name.Span.Start, power.Span.End));
        }

        var units = Factor();
        while (Current.Kind is TokenKind.Star or TokenKind.Slash
               && Peek(1).Kind == TokenKind.Identifier && Peek(2).Kind != TokenKind.OpenParen
               && AreAdjacent(_tokens[_position - 1], Current) && AreAdjacent(Current, Peek(1)))
        {
            var op = Advance();
            var next = Factor();
            units = new BinaryExpression(op.Kind == TokenKind.Star ? BinaryOperator.Multiply : BinaryOperator.Divide, units, next, op.Span,
                TextSpan.FromBounds(units.Span.Start, next.Span.End));
        }
        var span = TextSpan.FromBounds(number.Span.Start, _tokens[_position - 1].Span.End);
        return new BinaryExpression(BinaryOperator.Multiply, new NumberLiteral(number.NumberValue, number.Span), units, number.Span, span);
    }

    private Unit ParseUnitFactor()
    {
        var name = Current;
        if (name.Kind != TokenKind.Identifier)
            throw Unexpected(name, "a unit such as mm, kN or MPa");

        if (!UnitCatalog.TryGet(name.Text, out var unit))
        {
            throw Error(
                DiagnosticCode.UnknownUnit,
                $"'{name.Text}' is not a known unit. To multiply by a variable, write '*' between them.",
                name.Span);
        }
        Advance();

        if (Current.Kind != TokenKind.Caret)
            return unit;

        if (unit.Offset != 0)
            throw AbsoluteTemperature(unit, TextSpan.FromBounds(name.Span.Start, Current.Span.End));
        var caret = Advance();
        var negative = false;
        while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
            negative ^= Advance().Kind == TokenKind.Minus;

        if (Current.Kind != TokenKind.Number)
        {
            throw Error(
                DiagnosticCode.InvalidUnitExponent,
                "A unit exponent must be a number, e.g. m^2 or m^-1. To raise a quantity to a variable power, use parentheses: (2 m)^n.",
                TextSpan.FromBounds(caret.Span.Start, Current.Span.End));
        }

        var number = Advance();
        var value = negative ? -number.NumberValue : number.NumberValue;
        if (!Rational.TryFromDouble(value, MaxExponentDenominator, out var exponent) || Math.Abs(exponent.Numerator) > MaxExponentNumerator)
        {
            throw Error(
                DiagnosticCode.InvalidUnitExponent,
                $"The unit exponent '{number.Text}' must be a simple fraction such as 2, -1 or 0.5.",
                TextSpan.FromBounds(caret.Span.Start, number.Span.End));
        }

        return unit.Pow(exponent);
    }

    // °C and °F are temperatures on a scale, not amounts that combine: as in Mathcad, a
    // difference or a rate is in Δ°C (or K).
    private static SyntaxError AbsoluteTemperature(Unit unit, TextSpan span) =>
        Error(DiagnosticCode.InvalidUnitExponent, $"{unit.Symbol} stands alone after a number. For a difference of temperatures, or with other units, use Δ{unit.Symbol} or K.", span);

    private static bool AreAdjacent(Token left, Token right) => left.Span.End == right.Span.Start;

    // Looks ahead for "name ( [ident (, ident)*] ) :=" without consuming anything, so that
    // "f(x) := ..." is a definition while "f(x + 1) =" is an evaluated call.
    private bool IsFunctionHeader()
    {
        var offset = 2;
        if (Peek(offset).Kind == TokenKind.CloseParen)
            return Peek(offset + 1).Kind == TokenKind.ColonEquals;

        while (true)
        {
            if (Peek(offset).Kind != TokenKind.Identifier)
                return false;
            offset++;

            if (Peek(offset).Kind == TokenKind.Comma)
            {
                offset++;
                continue;
            }

            return Peek(offset).Kind == TokenKind.CloseParen && Peek(offset + 1).Kind == TokenKind.ColonEquals;
        }
    }

    // A definition's value: an expression, or a range "first..last" or "first, second..last".
    private ExpressionNode ParseRangeOrExpression()
    {
        var first = ParseExpressionNode();
        ExpressionNode? second = null;
        if (Current.Kind == TokenKind.Comma)
        {
            Advance();
            second = ParseExpressionNode();
            if (Current.Kind != TokenKind.DotDot)
                throw Error(DiagnosticCode.UnexpectedToken, "A range is written first, second..last, e.g. 1, 1.5..3.", Current.Span);
        }
        if (Current.Kind != TokenKind.DotDot)
            return first;
        Advance();
        if (Current.Kind == TokenKind.EndOfInput)
            throw Error(DiagnosticCode.EmptyExpression, "A range needs its last value after '..', e.g. 0..10.", Current.Span);
        var last = ParseExpressionNode();
        return new RangeLiteral(first, second, last, TextSpan.FromBounds(first.Span.Start, last.Span.End));
    }

    // Looks ahead for "ident [ ... ] :=" (brackets balanced) without consuming anything.
    private bool IsElementHeader()
    {
        var depth = 0;
        for (var offset = 1; ; offset++)
        {
            var kind = Peek(offset).Kind;
            if (kind == TokenKind.EndOfInput)
                return false;
            if (kind == TokenKind.OpenBracket)
                depth++;
            else if (kind == TokenKind.CloseBracket && --depth == 0)
                return Peek(offset + 1).Kind == TokenKind.ColonEquals;
        }
    }

    private ElementDefinition ParseElementDefinition()
    {
        var name = Advance();
        var open = Advance();   // [
        var indices = new List<ExpressionNode>();
        using (EnterNesting(open.Span))
        {
            indices.Add(ParseExpressionNode());
            while (Current.Kind == TokenKind.Comma)
            {
                Advance();
                indices.Add(ParseExpressionNode());
            }
        }
        if (indices.Count > 2)
            throw Error(DiagnosticCode.UnexpectedToken, $"An element has one index (v[i]) or two (M[i, j]), not {indices.Count}.", open.Span);
        if (Current.Kind != TokenKind.CloseBracket)
            throw Error(DiagnosticCode.UnexpectedToken, "Expected ']' after the index.", Current.Span);
        Advance();
        Advance();   // :=
        if (Current.Kind == TokenKind.EndOfInput)
            throw Error(DiagnosticCode.EmptyExpression, $"The definition of an element of '{name.Text}' has no expression after ':='.", Current.Span);
        var expression = ParseExpressionNode();
        ExpectEnd();
        return new ElementDefinition(name.Text, name.Span, indices, expression, TextSpan.FromBounds(name.Span.Start, expression.Span.End));
    }

    // Looks ahead for "[ident ((,|;) ident)*] :=" without consuming anything, so that
    // "[a, b] := ..." defines while "[a, b] =" shows a matrix.
    private bool IsSeveralHeader()
    {
        var offset = 1;
        while (true)
        {
            if (Peek(offset).Kind != TokenKind.Identifier)
                return false;
            offset++;
            if (Peek(offset).Kind is TokenKind.Comma or TokenKind.Semicolon)
            {
                offset++;
                continue;
            }
            return Peek(offset).Kind == TokenKind.CloseBracket && Peek(offset + 1).Kind == TokenKind.ColonEquals;
        }
    }

    private SeveralDefinition ParseSeveralDefinition()
    {
        var open = Advance();   // [
        var rows = new List<IReadOnlyList<Parameter>>();
        var row = new List<Parameter>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var name = Advance();
            if (!seen.Add(name.Text))
                throw Error(DiagnosticCode.DuplicateParameter, $"'{name.Text}' appears more than once.", name.Span);
            row.Add(new Parameter(name.Text, name.Span));
            var separator = Advance();
            if (separator.Kind == TokenKind.Comma)
                continue;
            if (rows.Count > 0 && row.Count != rows[0].Count)
                throw Error(DiagnosticCode.UnexpectedToken, $"Every row of names needs the same number of names; the first has {rows[0].Count}, this one {row.Count}.", separator.Span);
            rows.Add(row);
            row = [];
            if (separator.Kind == TokenKind.CloseBracket)
                break;
        }
        Advance(); // :=
        if (Current.Kind == TokenKind.EndOfInput)
            throw Error(DiagnosticCode.EmptyExpression, "The definition has no expression after ':='.", Current.Span);
        var expression = ParseExpressionNode();
        var (shows, unit, end) = ParseResultRequest(expression.Span.End);
        ExpectEnd();
        return new SeveralDefinition(rows, expression, TextSpan.FromBounds(open.Span.Start, end)) { ShowsValue = shows, DisplayUnit = unit };
    }

    private FunctionDefinition ParseFunctionDefinition()
    {
        var name = Advance();
        Advance(); // (

        var parameters = new List<Parameter>();
        while (Current.Kind == TokenKind.Identifier)
        {
            var parameter = Advance();
            if (parameters.Any(p => p.Name == parameter.Text))
                throw Error(DiagnosticCode.DuplicateParameter, $"The parameter '{parameter.Text}' appears more than once.", parameter.Span);
            parameters.Add(new Parameter(parameter.Text, parameter.Span));

            if (Current.Kind == TokenKind.Comma)
                Advance();
        }

        Advance(); // )
        Advance(); // :=
        if (Current.Kind == TokenKind.EndOfInput)
            throw Error(DiagnosticCode.EmptyExpression, $"The definition of '{name.Text}' has no expression after ':='.", Current.Span);

        var body = ParseExpressionNode();
        var symbolic = Current.Kind == TokenKind.Arrow;
        if (symbolic)
            Advance();
        ExpectEnd();
        return new FunctionDefinition(name.Text, name.Span, parameters, body, TextSpan.FromBounds(name.Span.Start, body.Span.End)) { Symbolic = symbolic };
    }

    private ExpressionNode ParseExpressionNode()
    {
        var left = ParseConjunction();
        while (Current.Kind == TokenKind.Or)
        {
            var op = Advance();
            left = MakeBinary(BinaryOperator.Or, left, ParseConjunction(), op);
        }
        return left;
    }

    private ExpressionNode ParseConjunction()
    {
        var left = ParseNegation();
        while (Current.Kind == TokenKind.And)
        {
            var op = Advance();
            left = MakeBinary(BinaryOperator.And, left, ParseNegation(), op);
        }
        return left;
    }

    // ¬ applies to a whole comparison, so ¬a < b is ¬(a < b).
    private ExpressionNode ParseNegation()
    {
        if (Current.Kind != TokenKind.Not)
            return ParseComparison();
        var op = Advance();
        using var _ = EnterNesting(op.Span);
        var operand = ParseNegation();
        return new UnaryExpression(UnaryOperator.Not, operand, TextSpan.FromBounds(op.Span.Start, operand.Span.End));
    }

    // a < b < c, as in Mathcad, is (a < b) ∧ (b < c): each comparison shares its left
    // operand with the one before.
    private ExpressionNode ParseComparison()
    {
        var left = ParseSum();
        if (ComparisonHere() is not { } comparison)
            return left;
        var op = Advance();
        var right = ParseSum();
        ExpressionNode result = MakeBinary(comparison, left, right, op);
        while (ComparisonHere() is { } next)
        {
            var nextOp = Advance();
            var nextRight = ParseSum();
            var link = MakeBinary(next, right, nextRight, nextOp);
            result = MakeBinary(BinaryOperator.And, result, link, nextOp) with { IsChain = true };
            right = nextRight;
        }
        return result;
    }

    // Inside a function's arguments a single = compares too: solve(a·x + b = 0, x). At the end of
    // a line it still asks for the value.
    private int _arguments;

    private BinaryOperator? ComparisonHere() =>
        Comparison(Current.Kind) ?? (Current.Kind == TokenKind.Equals && _arguments > 0 ? BinaryOperator.Equal : null);

    private ExpressionNode ParseArgument()
    {
        _arguments++;
        try
        {
            return ParseExpressionNode();
        }
        finally
        {
            _arguments--;
        }
    }

    private static BinaryOperator? Comparison(TokenKind kind) => kind switch
    {
        TokenKind.Less => BinaryOperator.Less,
        TokenKind.LessEqual => BinaryOperator.LessOrEqual,
        TokenKind.Greater => BinaryOperator.Greater,
        TokenKind.GreaterEqual => BinaryOperator.GreaterOrEqual,
        TokenKind.EqualEqual => BinaryOperator.Equal,
        TokenKind.NotEqual => BinaryOperator.NotEqual,
        _ => null,
    };

    private ExpressionNode ParseSum()
    {
        var left = ParseTerm();
        while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var op = Advance();
            var right = ParseTerm();
            left = MakeBinary(op.Kind == TokenKind.Plus ? BinaryOperator.Add : BinaryOperator.Subtract, left, right, op);
        }
        return left;
    }

    private ExpressionNode ParseTerm()
    {
        var left = ParseUnary();
        while (Current.Kind is TokenKind.Star or TokenKind.Slash)
        {
            var op = Advance();
            var right = ParseUnary();
            left = MakeBinary(op.Kind == TokenKind.Star ? BinaryOperator.Multiply : BinaryOperator.Divide, left, right, op);
        }
        return left;
    }

    private ExpressionNode ParseUnary()
    {
        if (Current.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var op = Advance();
            using var _ = EnterNesting(op.Span);
            var operand = ParseUnary();
            var span = TextSpan.FromBounds(op.Span.Start, operand.Span.End);
            // -40 °F is minus forty degrees on the scale, not minus (40 °F): the sign is the number's.
            if (operand is QuantityLiteral { Unit.Offset: not 0 } temperature)
                return temperature with { Number = op.Kind == TokenKind.Minus ? -temperature.Number : temperature.Number, Span = span };
            var unaryOperator = op.Kind == TokenKind.Plus ? UnaryOperator.Plus : UnaryOperator.Negate;
            return new UnaryExpression(unaryOperator, operand, span);
        }

        return ParsePower();
    }

    private ExpressionNode ParsePower()
    {
        var basis = ParsePostfix();
        if (Current.Kind != TokenKind.Caret)
            return basis;

        var op = Advance();
        using var _ = EnterNesting(op.Span);
        var exponent = ParseUnary();
        return MakeBinary(BinaryOperator.Power, basis, exponent, op);
    }

    /// <summary>Most elements a matrix literal may have.</summary>
    public const int MaxMatrixElements = 10_000;

    private ExpressionNode ParsePostfix()
    {
        var target = ParsePrimary();
        while (Current.Kind == TokenKind.OpenBracket)
        {
            var open = Advance();
            using var _ = EnterNesting(open.Span);
            var indices = new List<ExpressionNode> { ParseExpressionNode() };
            if (Current.Kind == TokenKind.Comma)
            {
                Advance();
                indices.Add(ParseExpressionNode());
            }
            if (Current.Kind != TokenKind.CloseBracket)
            {
                if (Current.Kind == TokenKind.EndOfInput)
                    throw Error(DiagnosticCode.MissingClosingParenthesis, "Missing ']' to close this '['.", open.Span);
                throw Unexpected(Current, "',' or ']'; an index is [row] or [row, column]");
            }
            var close = Advance();
            target = new IndexExpression(target, indices, TextSpan.FromBounds(target.Span.Start, close.Span.End));
        }
        // 10% is 0.1, as in Mathcad: it binds to what it follows, so 2/5% is 2/(5%).
        while (Current.Kind == TokenKind.Percent)
        {
            var percent = Advance();
            target = new BinaryExpression(BinaryOperator.Multiply, target, new NumberLiteral(0.01, percent.Span), percent.Span, TextSpan.FromBounds(target.Span.Start, percent.Span.End));
        }
        return target;
    }

    // sum(i, a, b, body) and integral(x, a, b, f): a name bound inside the last argument.
    private ExpressionNode ParseBoundForm()
    {
        var keyword = Advance();
        var open = Advance();
        using var _ = EnterNesting(open.Span);
        var variable = Advance();
        Advance(); // ,
        var parts = new List<ExpressionNode> { ParseExpressionNode() };
        while (Current.Kind == TokenKind.Comma && parts.Count < 3)
        {
            Advance();
            parts.Add(ParseExpressionNode());
        }
        if (parts.Count != 3 || Current.Kind != TokenKind.CloseParen)
        {
            var usage = keyword.Text == "sum" ? "sum(i, first, last, term)" : "integral(x, from, to, integrand)";
            if (Current.Kind == TokenKind.EndOfInput)
                throw Error(DiagnosticCode.MissingClosingParenthesis, $"Missing ')' to close this '('. Usage: {usage}.", open.Span);
            throw Error(DiagnosticCode.UnexpectedToken, $"'{keyword.Text}' takes a name and three expressions: {usage}.", Current.Span);
        }
        var close = Advance();
        var span = TextSpan.FromBounds(keyword.Span.Start, close.Span.End);
        return keyword.Text == "sum"
            ? new SumExpression(variable.Text, variable.Span, parts[0], parts[1], parts[2], span)
            : new IntegralExpression(variable.Text, variable.Span, parts[0], parts[1], parts[2], span);
    }

    // if(c1, v1, c2, v2, ..., otherwise): pairs of condition and value, then optionally the
    // value when no condition holds.
    private ConditionalExpression ParseConditional()
    {
        var keyword = Advance();
        var open = Advance();
        using var _ = EnterNesting(open.Span);
        var parts = new List<ExpressionNode> { ParseExpressionNode() };
        while (Current.Kind == TokenKind.Comma)
        {
            Advance();
            parts.Add(ParseExpressionNode());
        }
        if (Current.Kind != TokenKind.CloseParen)
        {
            if (Current.Kind == TokenKind.EndOfInput)
                throw Error(DiagnosticCode.MissingClosingParenthesis, "Missing ')' to close this '('.", open.Span);
            throw Unexpected(Current, "',' or ')'");
        }
        var close = Advance();
        var span = TextSpan.FromBounds(keyword.Span.Start, close.Span.End);
        if (parts.Count < 2)
            throw Error(DiagnosticCode.UnexpectedToken, "'if' needs a condition and a value: if(condition, value, otherwise).", span);

        var branches = new List<ConditionalBranch>();
        for (var i = 0; i + 1 < parts.Count; i += 2)
            branches.Add(new ConditionalBranch(parts[i], parts[i + 1]));
        var otherwise = parts.Count % 2 == 1 ? parts[^1] : null;
        return new ConditionalExpression(branches, otherwise, span);
    }

    private MatrixLiteral ParseMatrix()
    {
        var open = Advance();
        using var _ = EnterNesting(open.Span);
        var rows = new List<IReadOnlyList<ExpressionNode>>();
        var row = new List<ExpressionNode>();
        var count = 0;
        while (true)
        {
            row.Add(ParseExpressionNode());
            if (++count > MaxMatrixElements)
                throw Error(DiagnosticCode.ExpressionTooLong, $"A matrix may have at most {MaxMatrixElements} elements.", open.Span);

            if (Current.Kind == TokenKind.Comma)
            {
                Advance();
                continue;
            }
            if (Current.Kind is TokenKind.Semicolon or TokenKind.CloseBracket)
            {
                if (rows.Count > 0 && row.Count != rows[0].Count)
                    throw Error(DiagnosticCode.UnexpectedToken, $"Every row of a matrix needs the same number of elements; the first has {rows[0].Count}, this one {row.Count}.", Current.Span);
                rows.Add(row);
                row = [];
                if (Advance().Kind == TokenKind.CloseBracket)
                    break;
                continue;
            }
            if (Current.Kind == TokenKind.EndOfInput)
                throw Error(DiagnosticCode.MissingClosingParenthesis, "Missing ']' to close this matrix.", open.Span);
            throw Unexpected(Current, "',' (next element), ';' (next row) or ']'");
        }
        return new MatrixLiteral(rows, TextSpan.FromBounds(open.Span.Start, _tokens[_position - 1].Span.End));
    }

    private ExpressionNode ParsePrimary()
    {
        var token = Current;
        switch (token.Kind)
        {
            case TokenKind.Number:
                Advance();
                if (Current.Kind != TokenKind.Identifier)
                    return new NumberLiteral(token.NumberValue, token.Span);

                // 4i or 4j straight after the number: imaginary, as in Mathcad (i alone is a name).
                if (Current.Text is "i" or "j" && Current.Span.Start == token.Span.End)
                {
                    var imaginary = Advance();
                    return new ImaginaryLiteral(token.NumberValue, TextSpan.FromBounds(token.Span.Start, imaginary.Span.End));
                }

                // A name that is not a unit, nor a function: one the worksheet defines as its own
                // unit (kip := 1000 lbf), so 5 kip is 5·kip, and 5 kip/ft is (5·kip)/ft.
                // ('1e' tight after a number is an exponent missing its digits, not 1·e.)
                if (!UnitCatalog.Contains(Current.Text) && Peek(1).Kind != TokenKind.OpenParen
                    && !(Current.Text.StartsWith('e') && Current.Span.Start == token.Span.End && Current.Text.Length <= 2))
                    return ParseOwnUnit(token);

                // A name straight after a number is its unit: 300 mm, 5 kN/m^2.
                var unit = ParseUnit();
                return new QuantityLiteral(token.NumberValue, unit.Unit, TextSpan.FromBounds(token.Span.Start, unit.Span.End));

            case TokenKind.Text:
                Advance();
                return new TextLiteral(token.Text, token.Span);

            case TokenKind.Identifier when token.Text == "if" && Peek(1).Kind == TokenKind.OpenParen:
                return ParseConditional();

            case TokenKind.Identifier when token.Text is "sum" or "integral"
                                            && Peek(1).Kind == TokenKind.OpenParen
                                            && Peek(2).Kind == TokenKind.Identifier
                                            && Peek(3).Kind == TokenKind.Comma:
                return ParseBoundForm();

            case TokenKind.Identifier:
            {
                Advance();
                if (Current.Kind != TokenKind.OpenParen)
                    return new VariableReference(token.Text, token.Span);

                var open = Advance();
                using var _ = EnterNesting(open.Span);
                var arguments = new List<ExpressionNode>();
                if (Current.Kind != TokenKind.CloseParen)
                {
                    arguments.Add(ParseArgument());
                    while (Current.Kind == TokenKind.Comma)
                    {
                        Advance();
                        arguments.Add(ParseArgument());
                    }
                }

                if (Current.Kind != TokenKind.CloseParen)
                {
                    if (Current.Kind == TokenKind.EndOfInput)
                        throw Error(DiagnosticCode.MissingClosingParenthesis, "Missing ')' to close this '('.", open.Span);
                    throw Unexpected(Current, "',' or ')'");
                }

                var close = Advance();
                return new FunctionCall(token.Text, token.Span, arguments, TextSpan.FromBounds(token.Span.Start, close.Span.End));
            }

            case TokenKind.OpenParen:
            {
                Advance();
                using var _ = EnterNesting(token.Span);
                var inner = ParseExpressionNode();
                if (Current.Kind != TokenKind.CloseParen)
                {
                    if (Current.Kind == TokenKind.EndOfInput)
                        throw Error(DiagnosticCode.MissingClosingParenthesis, "Missing ')' to close this '('.", token.Span);
                    throw Unexpected(Current, "')'");
                }

                // Parentheses only group; the inner node keeps its own kind with a widened span.
                var close = Advance();
                return inner with { Span = TextSpan.FromBounds(token.Span.Start, close.Span.End) };
            }

            case TokenKind.OpenBracket:
                return ParseMatrix();

            case TokenKind.EndOfInput:
                throw Error(DiagnosticCode.UnexpectedToken, "The expression ends where a value was expected.", token.Span);

            default:
                throw Unexpected(token, "a number, a variable or '('");
        }
    }

    private void ExpectEnd()
    {
        if (Current.Kind == TokenKind.EndOfInput)
            return;

        if (Current.Kind == TokenKind.CloseParen)
            throw Error(DiagnosticCode.UnexpectedToken, "This ')' has no matching '('.", Current.Span);

        throw Unexpected(Current, "an operator or the end of the expression");
    }

    private static BinaryExpression MakeBinary(BinaryOperator op, ExpressionNode left, ExpressionNode right, Token opToken) =>
        new(op, left, right, opToken.Span, TextSpan.FromBounds(left.Span.Start, right.Span.End));

    private NestingScope EnterNesting(TextSpan at)
    {
        if (++_depth > MaxDepth)
            throw Error(DiagnosticCode.ExpressionTooDeep, $"The expression is nested more than {MaxDepth} levels deep.", at);
        return new NestingScope(this);
    }

    private static SyntaxError Unexpected(Token token, string expected) =>
        Error(DiagnosticCode.UnexpectedToken, $"Unexpected '{token.Text}'; expected {expected}.", token.Span);

    private static SyntaxError Error(DiagnosticCode code, string message, TextSpan span) =>
        new(new Diagnostic(code, message, span));

    private readonly struct NestingScope(Parser parser) : IDisposable
    {
        public void Dispose() => parser._depth--;
    }

    /// <summary>Internal control flow for unwinding the recursive descent; never escapes the parser.</summary>
    private sealed class SyntaxError(Diagnostic diagnostic) : Exception(diagnostic.Message)
    {
        public Diagnostic Diagnostic { get; } = diagnostic;
    }
}
