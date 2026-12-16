using OCP.Core.Units;
using OCP.Plugin.Abstractions;
using OCP.Plugin.SDK;

namespace MyCompany.MyPlugin;

/// <summary>The plugin's entry point, named in plugin.json.</summary>
public sealed class MyPlugin : OcpPlugin
{
    /// <inheritdoc />
    protected override void OnInitialize(IPluginContext context)
    {
        context.Register(new MySettings());
        context.Register(new MyFunctions());
        context.Register(new MyComponents());
    }
}

/// <summary>A setting the user changes in OCP's Plugin Manager.</summary>
public sealed class MySettings : IPluginSettingsProvider
{
    /// <summary>The safety factor's key.</summary>
    public const string Factor = "factor";

    /// <inheritdoc />
    public IReadOnlyList<PluginSettingDefinition> GetSettings() =>
    [
        new(Factor, "Safety factor", "Applied to the resistance of the component.", SettingKind.Number, "1.5") { Minimum = 1, Maximum = 5 },
    ];
}

/// <summary>A function worksheets can call: the area of a rectangle.</summary>
public sealed class MyFunctions : ICalculationFunctionProvider
{
    /// <inheritdoc />
    public IEnumerable<CalculationFunction> GetFunctions()
    {
        yield return Functions.Create("A_box", "b, h", "Area of a b × h rectangle: b·h.", "My plugin", args =>
        {
            var b = args.Positive(0, "b", ArgumentKind.Length);
            var h = args.Positive(1, "h", ArgumentKind.Length);
            return args.Result(b * h, Dimensions.Area);
        });
    }
}

/// <summary>The plugin's worksheet components.</summary>
public sealed class MyComponents : IWorksheetComponentProvider
{
    /// <inheritdoc />
    public IEnumerable<IWorksheetComponent> GetComponents() => [new StressCheck()];
}

/// <summary>A stress check: force over area against a strength divided by the safety factor.</summary>
public sealed class StressCheck : IWorksheetComponent
{
    /// <inheritdoc />
    public ComponentDescriptor Descriptor { get; } = new("stress-check", 1, "Stress check", "σ = N/A against f/γ.", "My plugin",
    [
        Parameters.Force("n", "Axial force", "Loads", "100 kN", "N"),
        Parameters.Quantity("a", "Area", "Section", Dimensions.Area, "1000 mm^2", "A"),
        Parameters.Stress("f", "Strength", "Material", "235 MPa", "f"),
    ])
    {
        DefaultName = "U_stress",
    };

    /// <inheritdoc />
    public ComponentResult Calculate(ComponentInput input, CancellationToken cancellationToken)
    {
        var area = input.Si("a");
        if (!(area > 0))
            return ComponentResult.Failure(Descriptor.DisplayName, "The area must be greater than zero.");
        var gamma = input.Settings.GetNumber(MySettings.Factor);
        var stress = new Quantity(Math.Abs(input.Si("n")) / area, Dimensions.Pressure);
        var limit = new Quantity(input.Si("f") / gamma, Dimensions.Pressure);
        return new ReportWriter("Stress check")
            .Section("Check")
            .Number("Safety factor", "γ", gamma, "plugin settings")
            .Step("Stress", "σ", "N/A", stress, "MPa")
            .Check("Stress", "σ ≤ f/γ", stress, limit, "MPa", ("σ", "f/γ"))
            .Result();
    }
}
