using OCP.Core.Formatting;
using System.Globalization;
using System.Text;

namespace OCP.Engine.Interop.Mathcad;

/// <summary>A formula that cannot be calculated here, e.g. one using a function EngCal lacks.</summary>
internal sealed class ExcelUnsupportedException(string what) : Exception(what);

/// <summary>An Excel error value such as #N/A, travelling up a formula until IFERROR or the cell.</summary>
internal sealed class ExcelFaultException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>A cell holding an error.</summary>
internal sealed record ExcelError(string Code);

/// <summary>A block of cells on a sheet, 1-based; whole columns run to the sheet's last row.</summary>
internal sealed record ExcelRange(string Sheet, int FirstColumn, int FirstRow, int LastColumn, int LastRow)
{
    public int Columns => LastColumn - FirstColumn + 1;

    public int Rows => LastRow - FirstRow + 1;
}

internal abstract record ExcelNode;

internal sealed record ExcelValueNode(object? Value) : ExcelNode;

/// <summary>A1, $A$1 or A:A. A row of 0 means a whole column, a column of 0 a whole row.</summary>
internal sealed record ExcelReferenceNode(string? Sheet, int Column, int Row, bool FixedColumn, bool FixedRow, int ToColumn, int ToRow, bool FixedToColumn, bool FixedToRow, bool IsRange) : ExcelNode;

internal sealed record ExcelNameNode(string Name) : ExcelNode;

internal sealed record ExcelUnaryNode(char Operator, ExcelNode Operand) : ExcelNode;

internal sealed record ExcelBinaryNode(string Operator, ExcelNode Left, ExcelNode Right) : ExcelNode;

internal sealed record ExcelCallNode(string Function, IReadOnlyList<ExcelNode> Arguments) : ExcelNode;

/// <summary>Reads the text of an Excel formula.</summary>
internal sealed class ExcelFormulaParser
{
    private const int MaxDepth = 200;

    private readonly string _text;
    private int _at;
    private int _depth;

    private ExcelFormulaParser(string text) => _text = text;

    /// <exception cref="ExcelUnsupportedException">The text is not a formula this reader knows.</exception>
    public static ExcelNode Parse(string text)
    {
        var parser = new ExcelFormulaParser(text);
        var node = parser.Comparison();
        parser.SkipSpace();
        return parser._at == text.Length ? node : throw new ExcelUnsupportedException($"the formula \"{text}\"");
    }

    public static (int Column, int Row)? CellOf(string name)
    {
        var at = 0;
        var column = 0;
        while (at < name.Length && char.IsAsciiLetter(name[at]) && at < 3)
            column = column * 26 + (char.ToUpperInvariant(name[at++]) - 'A' + 1);
        var row = 0;
        var digits = at;
        while (at < name.Length && char.IsAsciiDigit(name[at]) && at - digits < 7)
            row = row * 10 + (name[at++] - '0');
        return at == name.Length && column > 0 && row > 0 ? (column, row) : null;
    }

    private void SkipSpace()
    {
        while (_at < _text.Length && char.IsWhiteSpace(_text[_at]))
            _at++;
    }

    private bool Take(string text)
    {
        SkipSpace();
        if (string.CompareOrdinal(_text, _at, text, 0, text.Length) != 0)
            return false;
        _at += text.Length;
        return true;
    }

    private ExcelNode Comparison()
    {
        var left = Concatenation();
        while (true)
        {
            var op = new[] { "<=", ">=", "<>", "=", "<", ">" }.FirstOrDefault(Take);
            if (op is null)
                return left;
            left = new ExcelBinaryNode(op, left, Concatenation());
        }
    }

    private ExcelNode Concatenation()
    {
        var left = Sum();
        while (Take("&"))
            left = new ExcelBinaryNode("&", left, Sum());
        return left;
    }

    private ExcelNode Sum()
    {
        var left = Product();
        while (true)
        {
            var op = new[] { "+", "-" }.FirstOrDefault(Take);
            if (op is null)
                return left;
            left = new ExcelBinaryNode(op, left, Product());
        }
    }

    private ExcelNode Product()
    {
        var left = Power();
        while (true)
        {
            var op = new[] { "*", "/" }.FirstOrDefault(Take);
            if (op is null)
                return left;
            left = new ExcelBinaryNode(op, left, Power());
        }
    }

    // Excel reads -2^2 as (-2)^2, and a^b^c from the left.
    private ExcelNode Power()
    {
        var left = Unary();
        while (Take("^"))
            left = new ExcelBinaryNode("^", left, Unary());
        return left;
    }

    private ExcelNode Unary()
    {
        if (++_depth > MaxDepth)
            throw new ExcelUnsupportedException("a formula nested too deeply");
        try
        {
            if (Take("-"))
                return new ExcelUnaryNode('-', Unary());
            if (Take("+"))
                return Unary();
            var node = Primary();
            while (Take("%"))
                node = new ExcelUnaryNode('%', node);
            return node;
        }
        finally
        {
            _depth--;
        }
    }

    private ExcelNode Primary()
    {
        SkipSpace();
        if (_at >= _text.Length)
            throw new ExcelUnsupportedException($"the formula \"{_text}\"");
        var c = _text[_at];
        if (Take("("))
        {
            var inner = Comparison();
            return Take(")") ? inner : throw new ExcelUnsupportedException($"the formula \"{_text}\"");
        }
        if (c == '"')
            return new ExcelValueNode(Text());
        if (char.IsAsciiDigit(c) || c == '.')
            return Number();
        if (c == '\'')
            return Quoted();
        if (char.IsLetter(c) || c == '_' || c == '$')
            return Word();
        throw new ExcelUnsupportedException($"the formula \"{_text}\"");
    }

    private string Text()
    {
        var text = new StringBuilder();
        for (_at++; _at < _text.Length; _at++)
        {
            if (_text[_at] != '"')
                text.Append(_text[_at]);
            else if (_at + 1 < _text.Length && _text[_at + 1] == '"')
                text.Append(_text[++_at]);
            else
            {
                _at++;
                return text.ToString();
            }
        }
        throw new ExcelUnsupportedException($"the formula \"{_text}\"");
    }

    private ExcelNode Number()
    {
        var start = _at;
        while (_at < _text.Length && (char.IsAsciiDigit(_text[_at]) || _text[_at] == '.'))
            _at++;
        if (_at < _text.Length && _text[_at] is 'e' or 'E')
        {
            var after = _at + 1;
            if (after < _text.Length && _text[after] is '+' or '-')
                after++;
            if (after < _text.Length && char.IsAsciiDigit(_text[after]))
            {
                _at = after;
                while (_at < _text.Length && char.IsAsciiDigit(_text[_at]))
                    _at++;
            }
        }
        return double.TryParse(_text.AsSpan(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? new ExcelValueNode(value)
            : throw new ExcelUnsupportedException($"the formula \"{_text}\"");
    }

    private ExcelNode Quoted()
    {
        var sheet = new StringBuilder();
        for (_at++; _at < _text.Length; _at++)
        {
            if (_text[_at] != '\'')
                sheet.Append(_text[_at]);
            else if (_at + 1 < _text.Length && _text[_at + 1] == '\'')
                sheet.Append(_text[++_at]);
            else
                break;
        }
        _at++;
        return Take("!") ? Reference(sheet.ToString()) : throw new ExcelUnsupportedException($"the formula \"{_text}\"");
    }

    private string Letters()
    {
        var start = _at;
        while (_at < _text.Length && (char.IsLetterOrDigit(_text[_at]) || _text[_at] is '_' or '.' or '$'))
            _at++;
        return _text[start.._at];
    }

    private ExcelNode Word()
    {
        var start = _at;
        var word = Letters();
        if (_at < _text.Length && _text[_at] == '!')
        {
            _at++;
            return Reference(word);
        }
        SkipSpace();
        if (_at < _text.Length && _text[_at] == '(')
        {
            _at++;
            return new ExcelCallNode(word.ToUpperInvariant().Replace("_XLFN.", ""), Arguments());
        }
        if (Corner(word) is { Column: > 0, Row: > 0 } || (_at < _text.Length && _text[_at] == ':'))
        {
            _at = start;
            return Reference(null);
        }
        return word.ToUpperInvariant() switch
        {
            "TRUE" => new ExcelValueNode(true),
            "FALSE" => new ExcelValueNode(false),
            _ => new ExcelNameNode(word),
        };
    }

    private List<ExcelNode> Arguments()
    {
        var arguments = new List<ExcelNode>();
        if (Take(")"))
            return arguments;
        do
        {
            SkipSpace();
            // An empty argument, as in IF(a,,b), counts as blank.
            arguments.Add(_at < _text.Length && _text[_at] is ',' or ')' ? new ExcelValueNode(null) : Comparison());
        }
        while (Take(","));
        return Take(")") ? arguments : throw new ExcelUnsupportedException($"the formula \"{_text}\"");
    }

    private ExcelNode Reference(string? sheet)
    {
        SkipSpace();
        var first = Corner(Letters()) ?? throw new ExcelUnsupportedException($"the formula \"{_text}\"");
        if (_at < _text.Length && _text[_at] == ':')
        {
            _at++;
            var last = Corner(Letters()) ?? throw new ExcelUnsupportedException($"the formula \"{_text}\"");
            return new ExcelReferenceNode(sheet, first.Column, first.Row, first.FixedColumn, first.FixedRow, last.Column, last.Row, last.FixedColumn, last.FixedRow, true);
        }
        if (first.Column == 0 || first.Row == 0)
            throw new ExcelUnsupportedException($"the formula \"{_text}\"");
        return new ExcelReferenceNode(sheet, first.Column, first.Row, first.FixedColumn, first.FixedRow, first.Column, first.Row, first.FixedColumn, first.FixedRow, false);
    }

    // $A$1, A1, A or 1; null for anything else. A column has at most three letters.
    private static (int Column, int Row, bool FixedColumn, bool FixedRow)? Corner(string text)
    {
        var at = 0;
        var fixedColumn = at < text.Length && text[at] == '$';
        if (fixedColumn)
            at++;
        var column = 0;
        var letters = 0;
        while (at < text.Length && char.IsAsciiLetter(text[at]))
        {
            column = column * 26 + (char.ToUpperInvariant(text[at++]) - 'A' + 1);
            letters++;
        }
        var fixedRow = at < text.Length && text[at] == '$';
        if (fixedRow)
            at++;
        var row = 0;
        var digits = 0;
        while (at < text.Length && char.IsAsciiDigit(text[at]) && digits < 7)
        {
            row = row * 10 + (text[at++] - '0');
            digits++;
        }
        return at == text.Length && letters <= 3 && (letters > 0 || digits > 0) ? (column, row, fixedColumn, fixedRow) : null;
    }
}

/// <summary>
/// One calculation of a workbook: the cells given as inputs replace what the workbook holds,
/// and every formula is worked out from them when asked for. Excel's own rules are followed
/// where they differ from arithmetic: a blank is 0 or "", text compares without regard to
/// case, and an error travels up until IFERROR takes it.
/// </summary>
internal sealed class ExcelCalculation(ExcelWorkbook book, IReadOnlyDictionary<(string Sheet, int Column, int Row), object?> inputs)
{
    private const int MaxDepth = 3000;

    private static readonly object InProgress = new();
    private readonly Dictionary<(string, int, int), object?> _done = new();
    private int _depth;

    /// <summary>A cell's value: a double, string or bool, an <see cref="ExcelError"/>, or null when blank.</summary>
    /// <exception cref="ExcelUnsupportedException">A formula it depends on cannot be calculated here.</exception>
    public object? Value(string sheet, int column, int row)
    {
        var key = (sheet, column, row);
        if (inputs.TryGetValue(key, out var given))
            return given;
        if (_done.TryGetValue(key, out var known))
            return ReferenceEquals(known, InProgress) ? throw new ExcelUnsupportedException("a formula that refers to itself") : known;
        if (book.Formula(sheet, column, row) is not { } formula)
            return book.Stored(sheet, column, row);

        if (++_depth > MaxDepth)
            throw new ExcelUnsupportedException("formulas that depend on each other too deeply");
        _done[key] = InProgress;
        object? value;
        try
        {
            value = Single(Evaluate(formula.Node, new Place(sheet, formula.ColumnShift, formula.RowShift))) ?? 0.0;   // a blank result shows as 0
        }
        catch (ExcelFaultException fault)
        {
            value = new ExcelError(fault.Code);
        }
        finally
        {
            _depth--;
        }
        _done[key] = value;
        return value;
    }

    // Where a formula stands: a shared formula is one text, moved to each of its cells.
    private readonly record struct Place(string Sheet, int ColumnShift, int RowShift);

    private object? Evaluate(ExcelNode node, Place place) => node switch
    {
        ExcelValueNode value => value.Value,
        ExcelReferenceNode reference => Resolve(reference, place),
        ExcelNameNode name => Evaluate(book.Name(name.Name) ?? throw new ExcelFaultException("#NAME?"), place),
        ExcelUnaryNode { Operator: '-' } unary => -Number(Single(Evaluate(unary.Operand, place))),
        ExcelUnaryNode unary => Number(Single(Evaluate(unary.Operand, place))) / 100,
        ExcelBinaryNode binary => Binary(binary, place),
        ExcelCallNode call => Call(call, place),
        _ => throw new ExcelUnsupportedException("an unknown part of a formula"),
    };

    private ExcelRange Resolve(ExcelReferenceNode r, Place place)
    {
        var sheet = r.Sheet is { } named ? book.SheetName(named) ?? throw new ExcelFaultException("#REF!") : place.Sheet;
        int Moved(int value, bool isFixed, int shift) => value == 0 || isFixed ? value : value + shift;
        var (column, row) = (Moved(r.Column, r.FixedColumn, place.ColumnShift), Moved(r.Row, r.FixedRow, place.RowShift));
        var (toColumn, toRow) = (Moved(r.ToColumn, r.FixedToColumn, place.ColumnShift), Moved(r.ToRow, r.FixedToRow, place.RowShift));
        if ((r.Column != 0 && column < 1) || (r.Row != 0 && row < 1))
            throw new ExcelFaultException("#REF!");
        var (lastColumn, lastRow) = book.Extent(sheet);
        return new ExcelRange(sheet, column == 0 ? 1 : column, row == 0 ? 1 : row, toColumn == 0 ? lastColumn : toColumn, toRow == 0 ? lastRow : toRow);
    }

    // What a value is when one value is wanted: a range of one cell is that cell. An error in a
    // cell goes on as an error.
    private object? Single(object? value)
    {
        if (value is ExcelRange range)
        {
            if (range is not { Rows: 1, Columns: 1 })
                throw new ExcelFaultException("#VALUE!");
            value = Value(range.Sheet, range.FirstColumn, range.FirstRow);
        }
        return value is ExcelError error ? throw new ExcelFaultException(error.Code) : value;
    }

    private static double Number(object? value) => value switch
    {
        null => 0,
        double number => number,
        bool flag => flag ? 1 : 0,
        string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => throw new ExcelFaultException("#VALUE!"),
    };

    private static bool Truth(object? value) => value switch
    {
        null => false,
        bool flag => flag,
        double number => number != 0,
        _ => throw new ExcelFaultException("#VALUE!"),
    };

    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        string text => text,
        bool flag => flag ? "TRUE" : "FALSE",
        double number => number.ToString("G15", CultureInfo.InvariantCulture),
        _ => string.Empty,
    };

    private object? Binary(ExcelBinaryNode node, Place place)
    {
        var left = Single(Evaluate(node.Left, place));
        var right = Single(Evaluate(node.Right, place));
        switch (node.Operator)
        {
            case "&": return Text(left) + Text(right);
            case "=": return Compare(left, right) == 0;
            case "<>": return Compare(left, right) != 0;
            case "<": return Compare(left, right) < 0;
            case ">": return Compare(left, right) > 0;
            case "<=": return Compare(left, right) <= 0;
            case ">=": return Compare(left, right) >= 0;
        }

        var (a, b) = (Number(left), Number(right));
        var result = node.Operator switch
        {
            "+" => a + b,
            "-" => a - b,
            "*" => a * b,
            "/" => b == 0 ? throw new ExcelFaultException("#DIV/0!") : a / b,
            _ => Math.Pow(a, b),
        };
        return double.IsFinite(result) ? result : throw new ExcelFaultException("#NUM!");
    }

    // A blank takes the other side's type. Numbers come before text, and text before TRUE/FALSE.
    private static int Compare(object? left, object? right)
    {
        static int Rank(object? value) => value switch { double => 0, string => 1, _ => 2 };
        left ??= right switch { string => string.Empty, bool => false, _ => 0.0 };
        right ??= left switch { string => string.Empty, bool => false, _ => 0.0 };
        return (left, right) switch
        {
            (double a, double b) => a.CompareTo(b),
            (string a, string b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase),
            (bool a, bool b) => a.CompareTo(b),
            _ => Rank(left).CompareTo(Rank(right)),
        };
    }

    private object? Call(ExcelCallNode call, Place place)
    {
        var a = call.Arguments;
        object? Argument(int i) => Single(Evaluate(a[i], place));
        double Numeric(int i) => Number(Argument(i));
        void Need(int least, int most)
        {
            if (a.Count < least || a.Count > most)
                throw new ExcelUnsupportedException($"{call.Function} with {a.Count} arguments");
        }

        switch (call.Function)
        {
            case "IF":
                Need(2, 3);
                return Truth(Argument(0)) ? Argument(1) : a.Count > 2 ? Argument(2) : false;
            case "IFERROR":
                Need(2, 2);
                try
                {
                    return Argument(0);
                }
                catch (ExcelFaultException)
                {
                    return Argument(1);
                }
            case "AND":
                return Conditions(a, place).ToList().All(c => c);
            case "OR":
                return Conditions(a, place).ToList().Any(c => c);
            case "NOT":
                Need(1, 1);
                return !Truth(Argument(0));
            case "MIN":
                return Numbers(a, place).DefaultIfEmpty(0).Min();
            case "MAX":
                return Numbers(a, place).DefaultIfEmpty(0).Max();
            case "SUM":
                return Numbers(a, place).Sum();
            case "AVERAGE":
            {
                var numbers = Numbers(a, place).ToList();
                return numbers.Count > 0 ? numbers.Average() : throw new ExcelFaultException("#DIV/0!");
            }
            case "COUNT":
                return (double)Numbers(a, place).Count();
            case "ABS":
                Need(1, 1);
                return Math.Abs(Numeric(0));
            case "SQRT":
                Need(1, 1);
                return Numeric(0) is >= 0 and var root ? Math.Sqrt(root) : throw new ExcelFaultException("#NUM!");
            case "INT":
                Need(1, 1);
                return Math.Floor(Numeric(0));
            case "PI":
                Need(0, 0);
                return Math.PI;
            case "ROUND":
                Need(2, 2);
                return Round(Numeric(0), Numeric(1), MidpointRounding.AwayFromZero);
            case "ROUNDDOWN":
                Need(2, 2);
                return Round(Numeric(0), Numeric(1), MidpointRounding.ToZero);
            case "ROUNDUP":
            {
                Need(2, 2);
                var (x, digits) = (Numeric(0), Numeric(1));
                var cut = Round(x, digits, MidpointRounding.ToZero);
                return cut == x ? x : cut + Math.Sign(x) * Math.Pow(10, -digits);
            }
            case "VLOOKUP":
                Need(3, 4);
                return Lookup(Argument(0), Block(a[1], place), Numeric(2), a.Count < 4 || Truth(Argument(3)), vertical: true);
            case "HLOOKUP":
                Need(3, 4);
                return Lookup(Argument(0), Block(a[1], place), Numeric(2), a.Count < 4 || Truth(Argument(3)), vertical: false);
            case "INDEX":
            {
                Need(2, 3);
                var table = Block(a[0], place);
                var (first, second) = ((int)Numeric(1), a.Count > 2 ? (int)Numeric(2) : 0);
                // INDEX(row, n) counts along a single row.
                var (row, column) = a.Count == 2 && table.Rows == 1 ? (1, first) : (first, second == 0 ? 1 : second);
                if (row < 1 || column < 1 || row > table.Rows || column > table.Columns)
                    throw new ExcelFaultException("#REF!");
                return Single(new ExcelRange(table.Sheet, table.FirstColumn + column - 1, table.FirstRow + row - 1, table.FirstColumn + column - 1, table.FirstRow + row - 1));
            }
            case "MATCH":
            {
                Need(2, 3);
                var table = Block(a[1], place);
                if (table.Rows > 1 && table.Columns > 1)
                    throw new ExcelFaultException("#N/A");
                var kind = a.Count > 2 ? Numeric(2) : 1;
                if (kind < 0)
                    throw new ExcelUnsupportedException("MATCH on a list sorted downwards");
                return Lookup(Argument(0), table, 0, kind > 0, table.Columns == 1);
            }
            case "FORECAST":
            case "FORECAST.LINEAR":
                Need(3, 3);
                return Forecast(Numeric(0), Block(a[1], place), Block(a[2], place));
            default:
                throw new ExcelUnsupportedException($"the Excel function {call.Function}");
        }
    }

    private ExcelRange Block(ExcelNode node, Place place) =>
        Evaluate(node, place) as ExcelRange ?? throw new ExcelFaultException("#VALUE!");

    private IEnumerable<object?> Cells(ExcelRange range)
    {
        for (var row = range.FirstRow; row <= range.LastRow; row++)
        {
            for (var column = range.FirstColumn; column <= range.LastColumn; column++)
                yield return Value(range.Sheet, column, row);
        }
    }

    // Numbers typed as arguments count; in a range, only cells that hold numbers. An error
    // anywhere is the result.
    private IEnumerable<double> Numbers(IReadOnlyList<ExcelNode> arguments, Place place)
    {
        foreach (var argument in arguments)
        {
            if (Evaluate(argument, place) is ExcelRange range)
            {
                foreach (var cell in Cells(range))
                {
                    if (cell is ExcelError error)
                        throw new ExcelFaultException(error.Code);
                    if (cell is double number)
                        yield return number;
                }
            }
            else
            {
                yield return Number(Single(Evaluate(argument, place)));
            }
        }
    }

    private IEnumerable<bool> Conditions(IReadOnlyList<ExcelNode> arguments, Place place)
    {
        foreach (var argument in arguments)
        {
            if (Evaluate(argument, place) is ExcelRange range)
            {
                foreach (var cell in Cells(range))
                {
                    if (cell is ExcelError error)
                        throw new ExcelFaultException(error.Code);
                    if (cell is double or bool)
                        yield return Truth(cell);
                }
            }
            else
            {
                yield return Truth(Single(Evaluate(argument, place)));
            }
        }
    }

    // Excel rounds what it would show, 15 digits, not the binary fraction: ROUND(2.675, 2) is 2.68.
    private static double Round(double value, double digits, MidpointRounding mode)
    {
        var places = (int)Math.Truncate(digits);
        if (Math.Abs(value) >= 1e15 || Math.Abs(places) > 15)
            return value;
        return DecimalRounding.Round(value, places, mode);
    }

    private object? Lookup(object? key, ExcelRange table, double index, bool nearest, bool vertical)
    {
        var position = (int)Math.Truncate(index);   // 0: where it was found, for MATCH
        var (length, width) = vertical ? (table.Rows, table.Columns) : (table.Columns, table.Rows);
        if (position < 0 || (position == 0 && index != 0))
            throw new ExcelFaultException("#VALUE!");
        if (position > width)
            throw new ExcelFaultException("#REF!");
        object? Entry(int along, int across) => vertical
            ? Value(table.Sheet, table.FirstColumn + across, table.FirstRow + along)
            : Value(table.Sheet, table.FirstColumn + along, table.FirstRow + across);
        static bool SameKind(object? a, object? b) => (a, b) is (double, double) or (string, string) or (bool, bool);

        var found = -1;
        for (var i = 0; i < length; i++)
        {
            var entry = Entry(i, 0);
            if (!SameKind(entry, key))
                continue;
            var order = Compare(entry, key);
            if (order == 0 && !nearest)
            {
                found = i;
                break;
            }
            if (nearest && order <= 0)
                found = i;
            else if (nearest)
                break;   // the table is sorted: nothing further can fit
        }
        if (found < 0)
            throw new ExcelFaultException("#N/A");
        if (position == 0)
            return found + 1.0;
        var value = Entry(found, position - 1);
        return value is ExcelError error ? throw new ExcelFaultException(error.Code) : value;
    }

    private double Forecast(double x, ExcelRange ys, ExcelRange xs)
    {
        if (ys.Rows * ys.Columns != xs.Rows * xs.Columns)
            throw new ExcelFaultException("#N/A");
        var pairs = Cells(ys).Zip(Cells(xs)).Where(p => p is { First: double, Second: double }).Select(p => (Y: (double)p.First!, X: (double)p.Second!)).ToList();
        if (pairs.Count == 0)
            throw new ExcelFaultException("#N/A");
        var (meanX, meanY) = (pairs.Average(p => p.X), pairs.Average(p => p.Y));
        var spread = pairs.Sum(p => (p.X - meanX) * (p.X - meanX));
        if (spread == 0)
            throw new ExcelFaultException("#DIV/0!");
        var slope = pairs.Sum(p => (p.X - meanX) * (p.Y - meanY)) / spread;
        return meanY + slope * (x - meanX);
    }
}
