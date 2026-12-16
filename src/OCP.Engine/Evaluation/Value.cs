using OCP.Core.Units;

namespace OCP.Engine.Evaluation;

/// <summary>What an expression evaluates to: a quantity, a matrix of quantities, or a text.</summary>
public abstract record Value
{
    public static implicit operator Value(Quantity quantity) => new ScalarValue(quantity);
}

public sealed record ScalarValue(Quantity Quantity) : Value;

/// <summary>A text, such as Mathcad's "OK" or a soil type "II". It compares, but takes no arithmetic.</summary>
public sealed record TextValue(string Text) : Value;

/// <summary>A range variable's values, as Mathcad's 0..10: a worksheet line using it is calculated for each.</summary>
public sealed record RangeValue(MatrixValue Values) : Value;

/// <summary>
/// A complex number with a unit, as Mathcad's: 3 + 4i, written 3+4i (or with j). Arithmetic
/// that gives an imaginary part of exactly 0 gives a <see cref="ScalarValue"/> instead.
/// </summary>
public sealed record ComplexValue(double Re, double Im, Dimension Dimension) : Value
{
    public System.Numerics.Complex Number => new(Re, Im);
}

/// <summary>
/// A workbook, as an Excel component's formulas see it: <c>excel["Results!B7"]</c> reads a cell
/// or range. It is no value in itself, and takes no arithmetic.
/// </summary>
public sealed record WorkbookValue(Func<string, Value> Read) : Value;

/// <summary>A workbook could not give what was asked of it.</summary>
public sealed class WorkbookReadException(string message) : Exception(message);

/// <summary>
/// A matrix (a vector is a matrix with one column or one row). Each element is a quantity
/// with its own unit, as in a column of loads in kN next to lever arms in m, or a text, as in
/// a table of section names beside their sizes. Elements are stored row by row and never
/// change once created. A text element holds <see cref="TextElement"/> among the quantities,
/// so arithmetic must not reach a matrix with <see cref="HasTexts"/>; the evaluator refuses it.
/// </summary>
public sealed record MatrixValue : Value
{
    /// <summary>Largest matrix a calculation may create.</summary>
    public const int MaxElements = 10_000;

    /// <summary>What <see cref="Elements"/> holds where the element is a text.</summary>
    public static readonly Quantity TextElement = Quantity.Dimensionless(double.NaN);

    private readonly Quantity[] _elements;
    private readonly string?[]? _texts;   // null when no element is a text
    private readonly double[]? _imaginary;   // null when no element is complex; a complex element's real part is in _elements

    public MatrixValue(int rows, int columns, IEnumerable<Quantity> elements)
        : this(rows, columns, elements.ToArray(), null, null)
    {
    }

    private MatrixValue(int rows, int columns, Quantity[] elements, string?[]? texts, double[]? imaginary)
    {
        _imaginary = imaginary is not null && Array.Exists(imaginary, v => v != 0) ? imaginary : null;
        _elements = elements;
        if (rows < 1 || columns < 1 || rows * (long)columns != _elements.Length)
            throw new ArgumentException($"A {rows} × {columns} matrix needs {rows * columns} elements, not {_elements.Length}.");
        if (_elements.Length > MaxElements)
            throw new ArgumentException($"A matrix may have at most {MaxElements} elements.");
        _texts = texts is not null && Array.Exists(texts, t => t is not null) ? texts : null;
        Rows = rows;
        Columns = columns;
    }

    /// <summary>A matrix of single values and texts, row by row.</summary>
    public static MatrixValue FromCells(int rows, int columns, IEnumerable<Value> cells)
    {
        var list = cells.ToList();
        var elements = new Quantity[list.Count];
        var texts = new string?[list.Count];
        var imaginary = new double[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            switch (list[i])
            {
                case ScalarValue scalar:
                    elements[i] = scalar.Quantity;
                    break;
                case TextValue text:
                    elements[i] = TextElement;
                    texts[i] = text.Text;
                    break;
                case ComplexValue complex:
                    elements[i] = new Quantity(complex.Re, complex.Dimension);
                    imaginary[i] = complex.Im;
                    break;
                default:
                    throw new ArgumentException("A matrix element is a single value or a text.");
            }
        }
        return new MatrixValue(rows, columns, elements, texts, imaginary);
    }

    public int Rows { get; }

    public int Columns { get; }

    /// <summary>The elements as quantities; a text element is <see cref="TextElement"/>.</summary>
    public IReadOnlyList<Quantity> Elements => _elements;

    /// <summary>True when some element is a text.</summary>
    public bool HasTexts => _texts is not null;

    /// <summary>True when some element is a complex number (its real part is in <see cref="Elements"/>).</summary>
    public bool HasComplex => _imaginary is not null;

    /// <summary>The imaginary part at a position (row by row): 0 for a real value.</summary>
    public double Imaginary(int index) => _imaginary?[index] ?? 0;

    public bool IsVector => Rows == 1 || Columns == 1;

    public Quantity this[int row, int column] => _elements[row * Columns + column];

    /// <summary>The text at a position (row by row), or null when the element there is a value.</summary>
    public string? TextAt(int index) => _texts?[index];

    /// <summary>The element at a position (row by row): a single value or a text.</summary>
    public Value Cell(int index) =>
        _texts?[index] is { } text ? new TextValue(text)
        : _imaginary?[index] is { } im and not 0 ? new ComplexValue(_elements[index].Magnitude, im, _elements[index].Dimension)
        : new ScalarValue(_elements[index]);

    public Value Cell(int row, int column) => Cell(row * Columns + column);

    /// <summary>A new matrix of this one's elements at the given positions (row by row), texts kept.</summary>
    public MatrixValue Pick(int rows, int columns, IEnumerable<int> positions)
    {
        var at = positions.ToArray();
        return new MatrixValue(rows, columns, Array.ConvertAll(at, i => _elements[i]), _texts is null ? null : Array.ConvertAll(at, i => _texts[i]),
            _imaginary is null ? null : Array.ConvertAll(at, i => _imaginary[i]));
    }

    public bool Equals(MatrixValue? other) =>
        other is not null && Rows == other.Rows && Columns == other.Columns && _elements.AsSpan().SequenceEqual(other._elements)
        && (_texts ?? []).AsSpan().SequenceEqual(other._texts ?? [])
        && (_imaginary ?? []).AsSpan().SequenceEqual(other._imaginary ?? []);

    public override int GetHashCode() => HashCode.Combine(Rows, Columns, _elements.Length > 0 ? _elements[0] : default);
}
