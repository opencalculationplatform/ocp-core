using OCP.Core.Units;
using OCP.Plugin.Abstractions;
using OCP.Plugin.SDK;
using OCP.Plugin.SDK.Testing;

namespace OCP.Example.Geometry.Tests;

public class GeometryPluginTests
{
    [Theory]
    [InlineData(3, 1.0, 0.43301270189221935)]   // √3/4
    [InlineData(4, 2.0, 4.0)]                   // a square
    [InlineData(6, 1.0, 2.598076211353316)]     // 3√3/2
    public void Polygon_area_matches_closed_forms(int n, double a, double expected) =>
        Assert.Equal(expected, Polygon.Area(n, a), 12);

    [Fact]
    public void The_function_checks_its_arguments()
    {
        var area = new PolygonFunctions().GetFunctions().Single(f => f.Name == "A_poly");

        var ok = area.Invoke([Quantity.Dimensionless(4), Si.Of(2, "m")]);
        var wrongKind = area.Invoke([Quantity.Dimensionless(4), Si.Of(2, "kN")]);
        var tooFew = area.Invoke([Quantity.Dimensionless(2), Si.Of(2, "m")]);

        Assert.Equal(4.0, ok.Value!.Value.Magnitude, 12);
        Assert.Equal(1, wrongKind.ArgumentIndex);
        Assert.Contains("from 3 to 1000", tooFew.Error);
    }

    [Fact]
    public void The_component_reports_its_steps_and_draws_the_polygon()
    {
        var component = new PolygonComponent();
        var input = TestInput.For(component.Descriptor, new GeometrySettings(), ("sides", Quantity.Dimensionless(6)), ("side", Si.Of(100, "mm")));

        var result = component.Calculate(input, CancellationToken.None);

        Assert.Equal(ComponentStatus.Calculated, result.Status);
        Assert.Equal("A = 25980 mm²", result.Summary);
        Assert.Contains(result.Report.Sections.SelectMany(s => s.Items).OfType<ReportStep>(), s => s.Symbol == "R");
        Assert.StartsWith("<svg", result.Visuals.Single().Svg);
    }

    [Fact]
    public void The_component_refuses_a_fractional_number_of_sides()
    {
        var component = new PolygonComponent();
        var input = TestInput.For(component.Descriptor, new GeometrySettings(), ("sides", Quantity.Dimensionless(5.5)), ("side", Si.Of(1, "m")));

        Assert.Equal(ComponentStatus.Error, component.Calculate(input, CancellationToken.None).Status);
    }
}
