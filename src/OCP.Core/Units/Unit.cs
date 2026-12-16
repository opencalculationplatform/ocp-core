namespace OCP.Core.Units;

/// <summary>
/// A unit of measurement: its symbol, the factor that converts one of it to SI base
/// units, and its dimension. For example mm is ("mm", 0.001, Length).
/// </summary>
public sealed record Unit(string Symbol, double Scale, Dimension Dimension)
{
    /// <summary>
    /// What 0 of this unit is in SI: 273.15 K for °C. Such a unit (an absolute temperature)
    /// stands on its own after a number; combined with others it would mean nothing.
    /// </summary>
    public double Offset { get; init; }

    public Unit Multiply(Unit other) =>
        new($"{Symbol}*{other.Symbol}", Scale * other.Scale, Dimension.Multiply(other.Dimension));

    public Unit Divide(Unit other) =>
        new($"{Symbol}/{other.Symbol}", Scale / other.Scale, Dimension.Divide(other.Dimension));

    public Unit Pow(Rational exponent) =>
        new($"{Symbol}^{UnitFormatter.FormatExponent(exponent)}", Math.Pow(Scale, exponent.ToDouble()), Dimension.Pow(exponent));

    public override string ToString() => Symbol;
}

/// <summary>A magnitude in SI base units together with its dimension.</summary>
public readonly record struct Quantity(double Magnitude, Dimension Dimension)
{
    public static Quantity Dimensionless(double magnitude) => new(magnitude, default);

    public static Quantity Of(double value, Unit unit) => new(value * unit.Scale + unit.Offset, unit.Dimension);

    /// <summary>The magnitude expressed in <paramref name="unit"/>, which must have the same dimension.</summary>
    public double In(Unit unit)
    {
        if (unit.Dimension != Dimension)
            throw new ArgumentException($"Cannot express {Dimension} in {unit.Symbol} ({unit.Dimension}).", nameof(unit));
        return (Magnitude - unit.Offset) / unit.Scale;
    }

    public override string ToString() => Dimension.IsDimensionless ? $"{Magnitude}" : $"{Magnitude} {Dimension}";
}
