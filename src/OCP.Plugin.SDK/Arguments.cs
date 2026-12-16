using OCP.Core.Units;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.SDK;

/// <summary>A kind of quantity a function argument must be, with how it is described to users.</summary>
/// <param name="Dimension">Its dimension.</param>
/// <param name="Description">E.g. "a length (e.g. mm)".</param>
public sealed record ArgumentKind(Dimension Dimension, string Description)
{
    /// <summary>A length, e.g. mm.</summary>
    public static ArgumentKind Length { get; } = new(Dimensions.Length, "a length (e.g. mm)");

    /// <summary>An area, e.g. mm².</summary>
    public static ArgumentKind Area { get; } = new(Dimensions.Area, "an area (e.g. mm^2)");

    /// <summary>A force, e.g. kN.</summary>
    public static ArgumentKind Force { get; } = new(Dimensions.Force, "a force (e.g. kN)");

    /// <summary>A moment, e.g. kN·m.</summary>
    public static ArgumentKind Moment { get; } = new(Dimensions.Force.Multiply(Dimensions.Length), "a moment (e.g. kN*m)");

    /// <summary>A load per length, e.g. kN/m.</summary>
    public static ArgumentKind LineLoad { get; } = new(Dimensions.ForcePerLength, "a load per length (e.g. kN/m)");

    /// <summary>A stress or modulus, e.g. MPa.</summary>
    public static ArgumentKind Stress { get; } = new(Dimensions.Pressure, "a stress (e.g. MPa)");

    /// <summary>A modulus of elasticity, e.g. GPa.</summary>
    public static ArgumentKind Modulus { get; } = new(Dimensions.Pressure, "a modulus of elasticity (e.g. GPa)");

    /// <summary>A second moment of area, e.g. mm⁴.</summary>
    public static ArgumentKind SecondMoment { get; } = new(Dimensions.Length.Pow(4), "a second moment of area (e.g. mm^4)");

    /// <summary>A plain number.</summary>
    public static ArgumentKind Number { get; } = new(Dimensions.None, "a plain number");

    /// <summary>A whole number, e.g. a count or an index.</summary>
    public static ArgumentKind Count { get; } = new(Dimensions.None, "a whole number");
}

/// <summary>
/// Checks a function's arguments and reads them in SI units. The first problem found is kept
/// and every later read returns NaN, so a function reads all its arguments, then returns
/// <see cref="Result"/>: nothing is computed from a value of the wrong kind.
/// </summary>
/// <example>
/// <code>
/// args =>
/// {
///     var a = new Arguments(args);
///     var b = a.Positive(0, "b", ArgumentKind.Length);
///     var h = a.Positive(1, "h", ArgumentKind.Length);
///     return a.Result(b * h, Dimensions.Area);
/// }
/// </code>
/// </example>
public sealed class Arguments(IReadOnlyList<Quantity> values)
{
    /// <summary>The first problem found; null while all is well.</summary>
    public FunctionResult? Error { get; private set; }

    /// <summary>How many arguments were given.</summary>
    public int Count => values.Count;

    /// <summary>Argument <paramref name="index"/> in SI units, which must be of <paramref name="kind"/>.</summary>
    public double Of(int index, string name, ArgumentKind kind)
    {
        if (Error is not null)
            return double.NaN;
        if (index >= values.Count)
        {
            Error = FunctionResult.Fail($"{name} is missing.");
            return double.NaN;
        }
        var value = values[index];
        if (value.Dimension != kind.Dimension)
        {
            var actual = value.Dimension.IsDimensionless ? "a plain number" : $"in {UnitFormatter.PreferredUnit(value.Dimension).Symbol}";
            Error = FunctionResult.Fail($"{name} must be {kind.Description}, but is {actual}.", index, FunctionErrorKind.DimensionMismatch);
            return double.NaN;
        }
        return value.Magnitude;
    }

    /// <summary>Argument <paramref name="index"/>, of <paramref name="kind"/> and greater than zero.</summary>
    public double Positive(int index, string name, ArgumentKind kind)
    {
        var value = Of(index, name, kind);
        if (Error is null && !(value > 0))
            Error = FunctionResult.Fail($"{name} must be greater than zero.", index);
        return value;
    }

    /// <summary>Argument <paramref name="index"/>, of <paramref name="kind"/> and zero or more.</summary>
    public double NonNegative(int index, string name, ArgumentKind kind)
    {
        var value = Of(index, name, kind);
        if (Error is null && !(value >= 0))
            Error = FunctionResult.Fail($"{name} must not be negative.", index);
        return value;
    }

    /// <summary>A whole number in [<paramref name="min"/>, <paramref name="max"/>], such as an index.</summary>
    public int Index(int index, string name, int min, int max)
    {
        var value = Of(index, name, ArgumentKind.Count);
        if (Error is not null)
            return min;
        if (value != Math.Floor(value) || value < min || value > max)
        {
            Error = FunctionResult.Fail($"{name} must be a whole number from {min} to {max}.", index);
            return min;
        }
        return (int)value;
    }

    /// <summary>Records a problem found after reading, e.g. a load outside the span. The first problem is kept.</summary>
    public void Fail(int? index, string message) => Error ??= FunctionResult.Fail(message, index);

    /// <summary>The result: the first problem, or the value.</summary>
    public FunctionResult Result(double magnitude, Dimension dimension) =>
        Error ?? (double.IsFinite(magnitude) ? FunctionResult.Ok(new Quantity(magnitude, dimension)) : FunctionResult.Fail("The result is not a finite number."));
}

/// <summary>Shorter ways to make <see cref="CalculationFunction"/>s.</summary>
public static class Functions
{
    /// <summary>A function with a fixed number of arguments.</summary>
    /// <param name="name">Its name, e.g. <c>A_rect</c>.</param>
    /// <param name="parameters">Its parameters as written in the signature, e.g. <c>"b, h"</c>.</param>
    /// <param name="description">What it returns, its formula and source.</param>
    /// <param name="category">Its heading.</param>
    /// <param name="body">The calculation.</param>
    public static CalculationFunction Create(string name, string parameters, string description, string category, Func<Arguments, FunctionResult> body)
    {
        var count = parameters.Trim().Length == 0 ? 0 : parameters.Split(',').Length;
        return new CalculationFunction(name, count, count, $"{name}({parameters})", description, category, values => body(new Arguments(values)));
    }
}
