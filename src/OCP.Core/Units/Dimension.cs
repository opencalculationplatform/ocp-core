namespace OCP.Core.Units;

/// <summary>
/// The physical dimension of a quantity as exponents of the seven SI base dimensions, and
/// money (Mathcad's currency, ¤).
/// <c>default</c> is dimensionless. Combining dimensions uses checked arithmetic and throws
/// <see cref="OverflowException"/> for absurd exponents.
/// </summary>
public readonly record struct Dimension(
    Rational Length,
    Rational Mass,
    Rational Time,
    Rational Current,
    Rational Temperature,
    Rational Amount,
    Rational Luminosity,
    Rational Money = default)
{
    public bool IsDimensionless => this == default;

    public Dimension Multiply(Dimension other) => new(
        Length + other.Length,
        Mass + other.Mass,
        Time + other.Time,
        Current + other.Current,
        Temperature + other.Temperature,
        Amount + other.Amount,
        Luminosity + other.Luminosity,
        Money + other.Money);

    public Dimension Divide(Dimension other) => Multiply(other.Pow(-1));

    public Dimension Pow(Rational exponent) => new(
        Length * exponent,
        Mass * exponent,
        Time * exponent,
        Current * exponent,
        Temperature * exponent,
        Amount * exponent,
        Luminosity * exponent,
        Money * exponent);

    public override string ToString() => UnitFormatter.FormatBase(this);
}

/// <summary>Named dimensions used by the unit catalogue and the result formatter.</summary>
public static class Dimensions
{
    public static Dimension None => default;
    public static Dimension Length => default(Dimension) with { Length = 1 };
    public static Dimension Mass => default(Dimension) with { Mass = 1 };
    public static Dimension Time => default(Dimension) with { Time = 1 };
    public static Dimension Current => default(Dimension) with { Current = 1 };
    public static Dimension Temperature => default(Dimension) with { Temperature = 1 };
    public static Dimension Amount => default(Dimension) with { Amount = 1 };
    public static Dimension Luminosity => default(Dimension) with { Luminosity = 1 };
    public static Dimension Money => default(Dimension) with { Money = 1 };

    public static Dimension Area => Length.Pow(2);
    public static Dimension Force => Mass.Multiply(Length).Divide(Time.Pow(2));
    public static Dimension Pressure => Force.Divide(Area);
    public static Dimension Energy => Force.Multiply(Length);
    public static Dimension Power => Energy.Divide(Time);

    public static Dimension Volume => Length.Pow(3);
    public static Dimension Frequency => Time.Pow(-1);
    public static Dimension Velocity => Length.Divide(Time);
    public static Dimension Acceleration => Velocity.Divide(Time);
    public static Dimension ForcePerLength => Force.Divide(Length);
    public static Dimension ForceDensity => Force.Divide(Volume);
    public static Dimension FlowRate => Volume.Divide(Time);
    public static Dimension DynamicViscosity => Pressure.Multiply(Time);
    public static Dimension KinematicViscosity => Area.Divide(Time);
    public static Dimension Dose => Energy.Divide(Mass);
    public static Dimension CatalyticActivity => Amount.Divide(Time);
    public static Dimension Illuminance => Luminosity.Divide(Area);

    public static Dimension Charge => Current.Multiply(Time);
    public static Dimension Voltage => Power.Divide(Current);
    public static Dimension Capacitance => Charge.Divide(Voltage);
    public static Dimension Resistance => Voltage.Divide(Current);
    public static Dimension Conductance => Current.Divide(Voltage);
    public static Dimension MagneticFlux => Voltage.Multiply(Time);
    public static Dimension MagneticFluxDensity => MagneticFlux.Divide(Area);
    public static Dimension Inductance => MagneticFlux.Divide(Current);
    public static Dimension MagneticField => Current.Divide(Length);
    public static Dimension Permeability => Inductance.Divide(Length);
    public static Dimension Permittivity => Capacitance.Divide(Length);
}
