using System.Globalization;
using System.Text;
using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Syntax;

namespace OCP.Engine.Evaluation;

// Mathcad's text functions (positions in a text count from 0, as in Mathcad, whatever ORIGIN
// is), error(S) for a message of the worksheet's own, and the lookups in tables of values.
public sealed partial class Evaluator
{
    /// <summary>Most characters a text made by a function may have.</summary>
    public const int MaxTextLength = 100_000;

    private Value CallTextFunction(FunctionCall call, Value[] arguments, IScope scope)
    {
        switch (call.Name)
        {
            case "concat":
            {
                if (!Count(call, arguments, 1, int.MaxValue))
                    return Failed;
                var text = new StringBuilder();
                for (var i = 0; i < arguments.Length; i++)
                {
                    if (TextArgument(call, arguments, i) is not { } part)
                        return Failed;
                    text.Append(part);
                    if (text.Length > MaxTextLength)
                        return Fail(DiagnosticCode.InvalidArgument, $"A text may have at most {MaxTextLength:N0} characters.", call.Span);
                }
                return new TextValue(text.ToString());
            }
            case "strlen":
                return Count(call, arguments, 1, 1) && TextArgument(call, arguments, 0) is { } measured ? Quantity.Dimensionless(measured.Length) : Failed;
            case "substr":
            {
                if (!Count(call, arguments, 3, 3) || TextArgument(call, arguments, 0) is not { } text)
                    return Failed;
                var errorsBefore = _diagnostics.Count;
                var start = WholeNumber(arguments[1], call.Arguments[1], "The first position");
                var length = WholeNumber(arguments[2], call.Arguments[2], "The number of characters");
                if (_diagnostics.Count > errorsBefore)
                    return Failed;
                if (start < 0 || length < 0)
                    return Fail(DiagnosticCode.InvalidArgument, "'substr' takes a position from 0 and a number of characters, neither below 0.", call.Span);
                // As in Mathcad: past the end gives what there is, or an empty text.
                var from = (int)Math.Min(start, text.Length);
                return new TextValue(text.Substring(from, (int)Math.Min(length, text.Length - from)));
            }
            case "search":
            {
                if (!Count(call, arguments, 3, 3) || TextArgument(call, arguments, 0) is not { } text || TextArgument(call, arguments, 1) is not { } part)
                    return Failed;
                var errorsBefore = _diagnostics.Count;
                var start = WholeNumber(arguments[2], call.Arguments[2], "The position to search from");
                if (_diagnostics.Count > errorsBefore)
                    return Failed;
                if (start < 0)
                    return Fail(DiagnosticCode.InvalidArgument, "'search' starts from a position of 0 or more.", call.Arguments[2].Span);
                // The position of the first match from there, or −1 when there is none.
                return Quantity.Dimensionless(start > text.Length ? -1 : text.IndexOf(part, (int)start, StringComparison.Ordinal));
            }
            case "num2str":
            {
                if (!Count(call, arguments, 1, 1))
                    return Failed;
                if (arguments[0] is not ScalarValue { Quantity: var q })
                    return Fail(DiagnosticCode.InvalidArgument, "'num2str' takes a single value.", call.Arguments[0].Span);
                if (!q.Dimension.IsDimensionless)
                    return Fail(DiagnosticCode.DimensionMismatch, "'num2str' takes a plain number: divide a value by its unit first, e.g. num2str(L/mm).", call.Arguments[0].Span);
                return new TextValue(q.Magnitude.ToString("G15", CultureInfo.InvariantCulture));
            }
            case "str2num":
            {
                if (!Count(call, arguments, 1, 1) || TextArgument(call, arguments, 0) is not { } text)
                    return Failed;
                var trimmed = text.Trim();
                // A decimal comma is read too, since a text may come from a French or Persian sheet.
                return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    || double.TryParse(trimmed.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                    ? Quantity.Dimensionless(number)
                    : Fail(DiagnosticCode.InvalidArgument, $"'str2num' found no number in the text \"{Shorten(text)}\".", call.Arguments[0].Span);
            }
            case "str2vec":
            {
                if (!Count(call, arguments, 1, 1) || TextArgument(call, arguments, 0) is not { } text)
                    return Failed;
                var codes = EnumerateCodes(text).ToList();
                if (codes.Count == 0)
                    return Fail(DiagnosticCode.InvalidArgument, "'str2vec' needs a text of at least one character.", call.Arguments[0].Span);
                if (codes.Count > MatrixValue.MaxElements)
                    return Fail(DiagnosticCode.InvalidArgument, $"A matrix may hold at most {MatrixValue.MaxElements:N0} elements.", call.Span);
                return new MatrixValue(codes.Count, 1, codes.Select(c => Quantity.Dimensionless(c)));
            }
            case "vec2str":
            {
                if (!Count(call, arguments, 1, 1))
                    return Failed;
                if (AsMatrix(arguments[0]) is not { IsVector: true } codes)
                    return Fail(DiagnosticCode.InvalidArgument, "'vec2str' takes a vector of character codes.", call.Arguments[0].Span);
                var text = new StringBuilder();
                foreach (var code in codes.Elements)
                {
                    var c = code.Magnitude;
                    if (!code.Dimension.IsDimensionless || c != Math.Floor(c) || c < 0 || c > 0x10FFFF || c is >= 0xD800 and <= 0xDFFF)
                        return Fail(DiagnosticCode.InvalidArgument, "'vec2str' takes whole character codes from 0 to 1114111 (Unicode).", call.Arguments[0].Span);
                    text.Append(char.ConvertFromUtf32((int)c));
                }
                return new TextValue(text.ToString());
            }
            case "IsString":
                return Count(call, arguments, 1, 1) ? Quantity.Dimensionless(arguments[0] is TextValue ? 1 : 0) : Failed;
            case "error":
                // The worksheet's own message, shown as this formula's error (e.g. in an if).
                return Count(call, arguments, 1, 1) && TextArgument(call, arguments, 0) is { } message
                    ? Fail(DiagnosticCode.InvalidArgument, message.Length == 0 ? "Error." : message, call.Span)
                    : Failed;
            default:
                return Lookup(call, arguments, scope);
        }
    }

    private string? TextArgument(FunctionCall call, Value[] arguments, int i)
    {
        if (arguments[i] is TextValue { Text: var text })
            return text;
        Fail(DiagnosticCode.InvalidArgument, $"'{call.Name}' takes a text here, written in quotes, e.g. \"S355\".", call.Arguments[i].Span);
        return null;
    }

    private static IEnumerable<int> EnumerateCodes(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            // A character outside the basic plane is one code; a lone surrogate keeps its own.
            if (char.IsSurrogatePair(text, i))
            {
                yield return char.ConvertToUtf32(text[i], text[i + 1]);
                i++;
            }
            else
                yield return text[i];
        }
    }

    private static string Shorten(string text) => text.Length <= 40 ? text : text[..40] + "…";

    // match(z, A): where z is in A (indices from ORIGIN: a vector of them, or rows of [row, column]
    // for a matrix); lookup(z, A, B): what B holds where A holds z; vlookup(z, A, c): column c of
    // the rows whose first column holds z; hlookup(z, A, r): row r of the columns whose first row
    // holds z. Values match within a relative 1e-9, in compatible units; texts match exactly.
    private Value Lookup(FunctionCall call, Value[] arguments, IScope scope)
    {
        var name = call.Name;
        if (!Count(call, arguments, name == "match" ? 2 : 3, name == "match" ? 2 : 3))
            return Failed;
        if (arguments[0] is not (ScalarValue or TextValue))
            return Fail(DiagnosticCode.InvalidArgument, $"'{name}' looks up a single value or a text.", call.Arguments[0].Span);
        var sought = arguments[0] as TextValue;
        var z = (arguments[0] as ScalarValue)?.Quantity ?? default;
        if (AsMatrix(arguments[1]) is not { } a)
            return Fail(DiagnosticCode.InvalidArgument, $"'{name}' looks in a vector or a matrix.", call.Arguments[1].Span);
        _steps += a.Elements.Count;
        var origin = Origin(scope);

        bool Holds(int i)
        {
            if (sought is not null || a.TextAt(i) is not null)
                return sought is not null && string.Equals(a.TextAt(i), sought.Text, StringComparison.Ordinal);
            var value = a.Elements[i];
            return (value.Dimension == z.Dimension || (value.Magnitude == 0 && z.Magnitude == 0))
                && Math.Abs(value.Magnitude - z.Magnitude) <= 1e-9 * Math.Max(Math.Abs(value.Magnitude), Math.Abs(z.Magnitude));
        }
        Value NotFound() => Fail(DiagnosticCode.InvalidArgument, $"'{name}' did not find the value it looks up.", call.Arguments[0].Span);

        switch (name)
        {
            case "match":
            {
                var found = Enumerable.Range(0, a.Elements.Count).Where(Holds).ToList();
                if (found.Count == 0)
                    return NotFound();
                return a.IsVector
                    ? new MatrixValue(found.Count, 1, found.Select(i => Quantity.Dimensionless(i + origin)))
                    : new MatrixValue(found.Count, 2, found.SelectMany(i => new[] { Quantity.Dimensionless(i / a.Columns + origin), Quantity.Dimensionless(i % a.Columns + origin) }));
            }
            case "lookup":
            {
                if (AsMatrix(arguments[2]) is not { } b || b.Rows != a.Rows || b.Columns != a.Columns)
                    return Fail(DiagnosticCode.InvalidArgument, "'lookup' takes two matrices of the same size: where to look, and what to give.", call.Arguments[2].Span);
                var found = Enumerable.Range(0, a.Elements.Count).Where(Holds).ToList();
                return found.Count == 0 ? NotFound() : b.Pick(found.Count, 1, found);
            }
            default:
            {
                var vertical = name == "vlookup";
                var errorsBefore = _diagnostics.Count;
                var k = WholeNumber(arguments[2], call.Arguments[2], vertical ? "The column number" : "The row number") - origin;
                if (_diagnostics.Count > errorsBefore)
                    return Failed;
                var count = vertical ? a.Columns : a.Rows;
                if (k < 0 || k >= count)
                    return Fail(DiagnosticCode.InvalidArgument, $"The table has {count} {(vertical ? "column" : "row")}(s), numbered from {origin}.", call.Arguments[2].Span);
                var found = vertical
                    ? Enumerable.Range(0, a.Rows).Where(r => Holds(r * a.Columns)).Select(r => r * a.Columns + (int)k).ToList()
                    : Enumerable.Range(0, a.Columns).Where(Holds).Select(c => (int)k * a.Columns + c).ToList();
                return found.Count == 0 ? NotFound() : vertical ? a.Pick(found.Count, 1, found) : a.Pick(1, found.Count, found);
            }
        }
    }
}
