using System.Globalization;
using OCP.Core.Units;
using OCP.Plugin.Abstractions;
using OCP.Plugin.SDK;

namespace OCP.Example.Geometry;

/// <summary>
/// The example plugin's entry point (named in plugin.json): registers everything it offers.
/// Each contribution is a small class, so each can be read and tested on its own.
/// </summary>
public sealed class GeometryPlugin : OcpPlugin
{
    /// <inheritdoc />
    protected override void OnInitialize(IPluginContext context)
    {
        // Settings first: the components read them.
        context.Register(new GeometrySettings());
        context.Register(new PolygonFunctions());
        context.Register(new PolygonComponents());
        context.Register(new SurveyUnits());
        context.Register(new GeometryCommands());
        context.Register(new GeometryTemplates());
        context.Logger.Information("Regular polygons ready (precision {Digits} digits)", context.Settings.Get(GeometrySettings.Digits));
    }
}

/// <summary>The plugin's one setting: how many digits the component's summary shows.</summary>
public sealed class GeometrySettings : IPluginSettingsProvider
{
    /// <summary>The key of the digits setting.</summary>
    public const string Digits = "digits";

    /// <inheritdoc />
    public IReadOnlyList<PluginSettingDefinition> GetSettings() =>
    [
        new(Digits, "Digits in the summary", "How many significant digits the polygon component shows in its one-line summary.", SettingKind.Number, "4")
        {
            Minimum = 2,
            Maximum = 10,
        },
    ];
}

/// <summary>
/// Two old units of length, to show how a plugin adds units. Values: the international fathom
/// (6 ft) and Gunter's chain (66 ft), with 1 ft = 0.3048 m exactly (international yard and pound
/// agreement, 1959).
/// </summary>
public sealed class SurveyUnits : IUnitProvider
{
    /// <inheritdoc />
    public IEnumerable<UnitDefinition> GetUnits() =>
    [
        new("fathom", 6 * 0.3048, Dimensions.Length, "Fathom: 6 ft = 1.8288 m"),
        new("chain", 66 * 0.3048, Dimensions.Length, "Gunter's chain: 66 ft = 20.1168 m"),
    ];
}

/// <summary>Functions of a regular polygon with n sides of length a.</summary>
public sealed class PolygonFunctions : ICalculationFunctionProvider
{
    private const string Category = "Regular polygons";

    /// <inheritdoc />
    public IEnumerable<CalculationFunction> GetFunctions()
    {
        yield return Functions.Create("A_poly", "n, a", "Area of a regular polygon with n sides of length a: n·a²/(4·tan(π/n)).", Category, args =>
        {
            var (n, a) = Read(args);
            return args.Result(Polygon.Area(n, a), Dimensions.Area);
        });
        yield return Functions.Create("R_poly", "n, a", "Circumradius of a regular polygon with n sides of length a: a/(2·sin(π/n)).", Category, args =>
        {
            var (n, a) = Read(args);
            return args.Result(Polygon.Circumradius(n, a), Dimensions.Length);
        });
        yield return Functions.Create("r_poly", "n, a", "Inradius (apothem) of a regular polygon with n sides of length a: a/(2·tan(π/n)).", Category, args =>
        {
            var (n, a) = Read(args);
            return args.Result(Polygon.Inradius(n, a), Dimensions.Length);
        });
    }

    private static (int N, double A) Read(Arguments args) =>
        (args.Index(0, "n", 3, 1000), args.Positive(1, "a", ArgumentKind.Length));
}

/// <summary>The formulas, apart from how OCP calls them, so they are easy to test.</summary>
public static class Polygon
{
    /// <summary>Area: n·a²/(4·tan(π/n)).</summary>
    public static double Area(int n, double a) => n * a * a / (4 * Math.Tan(Math.PI / n));

    /// <summary>Circumradius: a/(2·sin(π/n)).</summary>
    public static double Circumradius(int n, double a) => a / (2 * Math.Sin(Math.PI / n));

    /// <summary>Inradius: a/(2·tan(π/n)).</summary>
    public static double Inradius(int n, double a) => a / (2 * Math.Tan(Math.PI / n));

    /// <summary>The polygon's corners, centred on the origin, the first at the top.</summary>
    public static IEnumerable<(double X, double Y)> Corners(int n, double a)
    {
        var r = Circumradius(n, a);
        for (var i = 0; i < n; i++)
        {
            var angle = Math.PI / 2 + 2 * Math.PI * i / n;
            yield return (r * Math.Cos(angle), r * Math.Sin(angle));
        }
    }
}

/// <summary>A worksheet component: a regular polygon's properties, with a drawing.</summary>
public sealed class PolygonComponents : IWorksheetComponentProvider
{
    /// <inheritdoc />
    public IEnumerable<IWorksheetComponent> GetComponents() => [new PolygonComponent()];
}

/// <summary>Area and radii of a regular polygon.</summary>
public sealed class PolygonComponent : IWorksheetComponent
{
    /// <inheritdoc />
    public ComponentDescriptor Descriptor { get; } = new(
        "regular-polygon", 1, "Regular polygon", "Area, circumradius and inradius of a regular polygon, with a drawing.", "Geometry",
        [
            Parameters.Number("sides", "Number of sides", "Geometry", "6", "n"),
            Parameters.Length("side", "Side length", "Geometry", "100 mm", "a"),
        ])
    {
        DefaultName = "A_polygon",
    };

    /// <inheritdoc />
    public ComponentResult Calculate(ComponentInput input, CancellationToken cancellationToken)
    {
        var sides = input.Si("sides");
        var a = input.Si("side");
        if (sides != Math.Floor(sides) || sides is < 3 or > 1000)
            return ComponentResult.Failure(Descriptor.DisplayName, "The number of sides must be a whole number from 3 to 1000.");
        if (!(a > 0))
            return ComponentResult.Failure(Descriptor.DisplayName, "The side length must be greater than zero.");

        var n = (int)sides;
        var area = Polygon.Area(n, a);
        var digits = (int)input.Settings.GetNumber(GeometrySettings.Digits);
        var report = new ReportWriter($"Regular polygon, n = {n}")
            .Section("Input")
            .Number("Number of sides", "n", n)
            .Value("Side length", "a", a, Dimensions.Length, "mm")
            .Section("Properties")
            .Step("Area", "A", "n·a²/(4·tan(π/n))", new Quantity(area, Dimensions.Area), "mm^2")
            .Step("Circumradius", "R", "a/(2·sin(π/n))", new Quantity(Polygon.Circumradius(n, a), Dimensions.Length), "mm")
            .Step("Inradius", "r", "a/(2·tan(π/n))", new Quantity(Polygon.Inradius(n, a), Dimensions.Length), "mm");
        var result = report.Result([new ComponentVisual("Polygon", Drawing(n, a))], new Quantity(area, Dimensions.Area));
        var shown = Significant(area * 1e6, digits).ToString("0.##########", CultureInfo.InvariantCulture);
        return result with { Summary = $"A = {shown} mm²" };
    }

    // Rounded to a number of significant digits, e.g. 25980.76 to 4 digits is 25980.
    private static double Significant(double value, int digits)
    {
        if (value == 0)
            return 0;
        var scale = Math.Pow(10, digits - 1 - (int)Math.Floor(Math.Log10(Math.Abs(value))));
        return Math.Round(value * scale) / scale;
    }

    private static string Drawing(int n, double a)
    {
        var r = Polygon.Circumradius(n, a);
        var scale = 90 / r;
        var points = string.Join(" ", Polygon.Corners(n, a).Select(p => FormattableString.Invariant($"{100 + p.X * scale:0.##},{100 - p.Y * scale:0.##}")));
        return $"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 200" width="200" height="200"><polygon points="{points}" fill="#dbe7f5" stroke="#1f4e8c" stroke-width="1.5"/><circle cx="100" cy="100" r="90" fill="none" stroke="#888" stroke-dasharray="4 3"/></svg>""";
    }
}

/// <summary>A ribbon command that inserts the component.</summary>
public sealed class GeometryCommands : ICommandProvider
{
    /// <inheritdoc />
    public IEnumerable<PluginCommand> GetCommands() =>
    [
        new("insert-polygon", "Regular polygon", "Insert a regular polygon component.", "Geometry", (context, _) =>
        {
            if (context.HasWorksheet)
                context.InsertComponent("regular-polygon");
            else
                context.ShowMessage("Regular polygon", "Open a worksheet first.");
            return ValueTask.CompletedTask;
        })
        {
            Glyph = "",
        },
    ];
}

/// <summary>A template: a hexagon worked out with the functions, then with the component.</summary>
public sealed class GeometryTemplates : ITemplateProvider
{
    /// <inheritdoc />
    public IEnumerable<WorksheetTemplate> GetTemplates() =>
    [
        new("hexagon", "Hexagon", "A regular hexagon: its area from the plugin's functions and from its component.", "Geometry",
        [
            new TemplateText("Regular hexagon"),
            new TemplateFormula(@"a_{hex}\coloneq 50\,\mathrm{mm}"),
            new TemplateFormula(@"A_{hex}\coloneq A_{poly}\left(6,a_{hex}\right)="),
            new TemplateComponent("regular-polygon", new Dictionary<string, string> { ["side"] = "a_hex" }, "A_component"),
        ]),
    ];
}
