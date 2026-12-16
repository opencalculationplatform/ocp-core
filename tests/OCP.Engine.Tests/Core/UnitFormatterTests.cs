using OCP.Core.Units;

namespace OCP.Tests.Core;

public class UnitFormatterTests
{
    [Fact]
    public void Writes_base_units_in_conventional_order()
    {
        Assert.Equal("kg*m/s^2", UnitFormatter.FormatBase(Dimensions.Force));
        Assert.Equal("m/s^2", UnitFormatter.FormatBase(Dimensions.Length.Divide(Dimensions.Time.Pow(2))));
        Assert.Equal("1/s", UnitFormatter.FormatBase(Dimensions.Time.Pow(-1)));
        Assert.Equal("m^(1/2)", UnitFormatter.FormatBase(Dimensions.Length.Pow(new Rational(1, 2))));
        Assert.Equal("", UnitFormatter.FormatBase(Dimensions.None));
    }

    [Fact]
    public void Groups_several_denominator_units_in_parentheses()
    {
        var voltage = Dimensions.Power.Divide(Dimensions.Current);

        Assert.Equal("kg*m^2/(s^3*A)", UnitFormatter.FormatBase(voltage));
    }

    [Fact]
    public void Prefers_named_units_and_shows_moments_as_newton_metres()
    {
        Assert.Equal("N", UnitFormatter.PreferredUnit(Dimensions.Force).Symbol);
        Assert.Equal("N/m", UnitFormatter.PreferredUnit(Dimensions.Force.Divide(Dimensions.Length)).Symbol);
        Assert.Equal("Pa", UnitFormatter.PreferredUnit(Dimensions.Pressure).Symbol);
        Assert.Equal("N*m", UnitFormatter.PreferredUnit(Dimensions.Energy).Symbol);
        Assert.Equal("W", UnitFormatter.PreferredUnit(Dimensions.Power).Symbol);
        Assert.Equal("m^4", UnitFormatter.PreferredUnit(Dimensions.Length.Pow(4)).Symbol);
    }

    [Fact]
    public void Every_catalogue_unit_has_a_positive_finite_scale()
    {
        Assert.All(UnitCatalog.All, unit => Assert.True(double.IsFinite(unit.Scale) && unit.Scale > 0, unit.Symbol));
    }
}
