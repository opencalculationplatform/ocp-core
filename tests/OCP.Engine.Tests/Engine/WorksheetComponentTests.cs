using OCP.Core.Documents;
using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Worksheet;

namespace OCP.Tests.Engine;

/// <summary>A worksheet made into a component, without code: its inputs given by a form, its result used below it.</summary>
public class WorksheetComponentTests
{
    // σ = N / (B·L), with B, L and N as its inputs.
    private static WorksheetComponent Footing()
    {
        var worksheet = new WorksheetDocument(
        [
            new Region(RegionId.New(), RegionKind.Math, 0, 0, @"B\coloneq 2\,\mathrm{m}"),
            new Region(RegionId.New(), RegionKind.Math, 0, 40, @"L\coloneq 3\,\mathrm{m}"),
            new Region(RegionId.New(), RegionKind.Math, 0, 80, @"N\coloneq 600\,\mathrm{kN}"),
            new Region(RegionId.New(), RegionKind.Math, 0, 120, @"\sigma\coloneq\frac{N}{B\cdot L}"),
        ]);
        var spec = new WorksheetComponentSpec("pad-footing", "Pad footing pressure", "Foundations", "Bearing pressure under a pad footing.", 1,
            [new("B", "Width"), new("L", "Length"), new("N", "Axial load")],
            [new("σ", "Bearing pressure")]);
        return new WorksheetComponent(spec, worksheet);
    }

    [Fact]
    public void A_worksheet_component_calculates_with_the_forms_values_and_defines_its_result_below_it()
    {
        var components = new WorksheetComponents([Footing()], UnitPreferences.Si);
        var width = new Region(RegionId.New(), RegionKind.Math, 0, 0, @"W\coloneq 4\,\mathrm{m}");
        var block = new Region(RegionId.New(), RegionKind.Component, 0, 40, "Pad footing pressure")
        {
            // The width is a name of the worksheet it is used in; the others are values.
            Component = new ComponentData(WorksheetComponents.PluginId, "pad-footing", 1,
                new Dictionary<string, string> { ["in1"] = "W", ["in2"] = "3 m", ["in3"] = "1200 kN" }) { Name = "p" },
        };
        var twice = new Region(RegionId.New(), RegionKind.Math, 0, 200, @"q\coloneq 2\cdot p");

        var results = new DocumentCalculator(UnitPreferences.Si, null, components).Update(new WorksheetDocument([width, block, twice]));

        Assert.Equal(100_000, results[block.Id].Component!.Value!.Value.Magnitude, 6);   // 1200 kN / (4 m · 3 m)
        Assert.Equal(200_000, results[twice.Id].Line!.Value!.Value.Magnitude, 6);
        var report = results[block.Id].Component!.Report!;
        Assert.Equal("calculated", report.Status);
        Assert.Equal(["Inputs", "Calculation", "Results"], report.Sections.Select(s => s.Title));
        Assert.Equal("N/(B·L)", report.Sections[1].Lines.Single(l => l.Symbol == "σ").Formula);
        Assert.Equal(@"\frac{N}{B\cdot L}", report.Sections[1].Lines.Single(l => l.Symbol == "σ").Latex);   // drawn as math
        Assert.StartsWith("Bearing pressure σ = ", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void A_temperature_starts_the_form_with_its_unit_apart()
    {
        var worksheet = new WorksheetDocument([new Region(RegionId.New(), RegionKind.Math, 0, 0, @"T\coloneq 90\,\mathrm{°C}")]);
        Assert.Equal("90 °C", WorksheetComponents.DefaultOf(worksheet, "T"));
    }

    [Fact]
    public void A_result_shows_in_the_unit_its_formula_names()
    {
        var worksheet = new WorksheetDocument(
        [
            new Region(RegionId.New(), RegionKind.Math, 0, 0, @"I\coloneq 80\,\mathrm{A}"),
            new Region(RegionId.New(), RegionKind.Math, 0, 40, @"R\coloneq 0.05\,\mathrm{\Omega}"),
            new Region(RegionId.New(), RegionKind.Math, 0, 80, @"\Delta U\coloneq I\cdot R=\mathrm{V}"),
            new Region(RegionId.New(), RegionKind.Math, 0, 120, @"P\coloneq\Delta U\cdot I"),
        ]);
        var spec = new WorksheetComponentSpec("drop", "Voltage drop", "Electrical", string.Empty, 1,
            [new("I", "Current"), new("R", "Resistance")], [new("ΔU", "Voltage drop"), new("P", "Loss")]);
        var components = new WorksheetComponents([new WorksheetComponent(spec, worksheet)], UnitPreferences.Si);
        var outcome = components.Calculate(new ComponentRequest("r", WorksheetComponents.PluginId, "drop", 1,
            new Dictionary<string, Quantity> { ["in1"] = new(80, Dimensions.Current), ["in2"] = new(0.05, Dimensions.Resistance) }, new Dictionary<string, string>(), new Dictionary<string, string>()));

        Assert.Equal(["4 V", "320 W"], outcome.Report!.Sections[2].Lines.Select(l => l.Value));   // the second names none: the worksheet's
    }

    // A component whose worksheet uses the footing: two footings side by side, W wide each.
    private static WorksheetComponent TwoFootings(string inner = "pad-footing", string id = "two-footings")
    {
        var worksheet = new WorksheetDocument(
        [
            new Region(RegionId.New(), RegionKind.Math, 0, 0, @"W\coloneq 4\,\mathrm{m}"),
            new Region(RegionId.New(), RegionKind.Component, 0, 40, "Pad footing pressure")
            {
                Component = new ComponentData(WorksheetComponents.PluginId, inner, 1,
                    new Dictionary<string, string> { ["in1"] = "W", ["in2"] = "3 m", ["in3"] = "1200 kN" }) { Name = "p" },
            },
            new Region(RegionId.New(), RegionKind.Math, 0, 300, @"t\coloneq 2\cdot p"),
        ]);
        var spec = new WorksheetComponentSpec(id, "Two footings", "Foundations", string.Empty, 1, [new("W", "Width")], [new("t", "Twice the pressure")]);
        return new WorksheetComponent(spec, worksheet);
    }

    [Fact]
    public void A_component_can_use_another_component_inside_it()
    {
        var components = new WorksheetComponents([Footing(), TwoFootings()], UnitPreferences.Si);
        var outcome = components.Calculate(new ComponentRequest("r", WorksheetComponents.PluginId, "two-footings", 1,
            new Dictionary<string, Quantity> { ["in1"] = new(2, Dimensions.Length) }, new Dictionary<string, string>(), new Dictionary<string, string>()));

        Assert.Equal(400_000, outcome.Value!.Value.Magnitude, 6);   // 2 · 1200 kN / (2 m · 3 m)
        Assert.Contains(outcome.Report!.Sections[1].Lines, l => l.Symbol == "p" && l.Formula == "Pad footing pressure");
        Assert.Contains(("p", false), WorksheetComponents.DefinedNames(TwoFootings().Worksheet));   // offered as a result
    }

    [Fact]
    public void A_component_inside_itself_says_so_instead_of_calculating_forever()
    {
        var components = new WorksheetComponents([TwoFootings(inner: "two-footings")]);
        var outcome = components.Calculate(new ComponentRequest("r", WorksheetComponents.PluginId, "two-footings", 1,
            new Dictionary<string, Quantity> { ["in1"] = new(2, Dimensions.Length) }, new Dictionary<string, string>(), new Dictionary<string, string>()));

        Assert.Null(outcome.Value);
        Assert.Contains(outcome.Report!.Errors, e => e.Contains("contains itself", StringComparison.Ordinal));
    }

    [Fact]
    public void Inputs_show_in_the_unit_they_were_typed_and_a_name_as_written()
    {
        var components = new WorksheetComponents([Footing()], UnitPreferences.Si);
        var outcome = components.Calculate(new ComponentRequest("r", WorksheetComponents.PluginId, "pad-footing", 1,
            new Dictionary<string, Quantity> { ["in1"] = new(4, Dimensions.Length), ["in2"] = new(3, Dimensions.Length), ["in3"] = new(1_200_000, Dimensions.Force) },
            new Dictionary<string, string>(), new Dictionary<string, string>())
        {
            Expressions = new Dictionary<string, string> { ["in1"] = "W", ["in2"] = "3000 mm", ["in3"] = "1200 kN" },
        });

        var inputs = outcome.Report!.Sections[0].Lines;
        Assert.Equal(("W", "4 m"), (inputs[0].Formula, inputs[0].Value));   // a name, in the worksheet's own unit (2 m)
        Assert.Equal("3000 mm", inputs[1].Value);
        Assert.Equal("1200 kN", inputs[2].Value);
    }

    [Fact]
    public void The_worksheets_own_values_become_a_worked_example_that_passes_until_the_answer_changes()
    {
        var footing = Footing();
        var components = new WorksheetComponents([footing], UnitPreferences.Si);

        var example = components.ExampleOf(footing, "Example 1")!;
        Assert.Equal("2 m", example.Inputs["B"]);
        Assert.Equal("100000 Pa", example.Expected["σ"]);   // 600 kN / (2 m · 3 m), full precision
        var withExample = new WorksheetComponent(footing.Spec with { Examples = [example] }, footing.Worksheet);
        Assert.True(components.Check(withExample).Single().Passed);

        // The formula changed (twice the pressure): the example says what it gives now.
        var regions = footing.Worksheet.Regions.ToList();
        regions[3] = regions[3] with { Content = @"\sigma\coloneq\frac{2\cdot N}{B\cdot L}" };
        var changed = new WorksheetComponent(withExample.Spec, new WorksheetDocument(regions));
        var check = components.Check(changed).Single();
        Assert.False(check.Passed);
        Assert.Contains("not 100000 Pa", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Worked_examples_are_kept_in_the_components_file()
    {
        var footing = Footing();
        var example = new WorksheetComponents([footing]).ExampleOf(footing, "Example 1")!;
        using var file = new MemoryStream();
        ComponentPackage.Save(footing.Spec with { Examples = [example] }, footing.Worksheet, file);
        file.Position = 0;

        var read = ComponentPackage.Load(file).Spec.Examples.Single();

        Assert.Equal(("Example 1", "600 kN", 0.001), (read.Name, read.Inputs["N"], read.Tolerance));
        Assert.Equal(example.Expected["σ"], read.Expected["σ"]);
    }

    [Fact]
    public void Its_form_starts_with_the_values_written_in_its_worksheet()
    {
        var shape = new WorksheetComponents([Footing()]).Shape(WorksheetComponents.PluginId, "pad-footing")!;

        Assert.Equal(["in1", "in2", "in3"], shape.ExpressionKeys);
        Assert.Equal("2 m", shape.Defaults["in1"]);
        Assert.Equal("600 kN", shape.Defaults["in3"]);
        Assert.Null(new WorksheetComponents([Footing()]).Shape("ocp.structural-engineering", "pad-footing"));
    }

    [Fact]
    public void Plain_values_are_offered_as_inputs_and_calculations_as_results()
    {
        var names = WorksheetComponents.DefinedNames(Footing().Worksheet);

        Assert.Equal([("B", true), ("L", true), ("N", true), ("σ", false)], names);
    }

    [Fact]
    public void An_input_that_cannot_be_calculated_says_which_and_defines_nothing()
    {
        var components = new WorksheetComponents([Footing()]);
        var outcome = components.Calculate(new ComponentRequest("r", WorksheetComponents.PluginId, "pad-footing", 1,
            new Dictionary<string, Quantity> { ["in1"] = new(2, Dimensions.Length), ["in2"] = new(3, Dimensions.Length) },
            new Dictionary<string, string>(), new Dictionary<string, string> { ["in3"] = "is empty" }));

        Assert.Null(outcome.Value);
        Assert.Equal("error", outcome.Report!.Status);
        Assert.Contains("Axial load is empty", outcome.Report.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_component_saves_to_one_file_and_reads_back()
    {
        var footing = Footing();
        using var file = new MemoryStream();
        ComponentPackage.Save(footing.Spec, footing.Worksheet, file);
        file.Position = 0;

        var read = ComponentPackage.Load(file);

        Assert.Equal(footing.Spec.Title, read.Spec.Title);
        Assert.Equal(footing.Spec.Inputs, read.Spec.Inputs);
        Assert.Equal(footing.Spec.Results, read.Spec.Results);
        Assert.Equal(4, read.Worksheet.Regions.Count);
    }

    [Fact]
    public void A_component_without_a_result_or_with_a_name_twice_is_refused()
    {
        var spec = Footing().Spec;
        Assert.NotNull((spec with { Results = [] }).Validate());
        Assert.NotNull((spec with { Results = [new("B", "Width again")] }).Validate());
        Assert.NotNull((spec with { Id = "9 bad id" }).Validate());
        Assert.Throws<WorksheetFileException>(() => ComponentPackage.Load(new MemoryStream([1, 2, 3])));
    }

    // A component whose first result is N_{b,Rd} or λ̄ names its region so: a worksheet that
    // inserted it saves and opens again (the subscript comma and the macron are part of the name).
    [Theory]
    [InlineData("N_b‚Rd")]
    [InlineData("λ̄")]
    [InlineData("M_c‚Rd")]
    public void A_component_region_named_with_a_subscript_comma_or_a_mark_saves_and_opens(string name)
    {
        var region = new Region(RegionId.New(), RegionKind.Component, 0, 0, "Column")
        {
            Component = new ComponentData(WorksheetComponents.PluginId, "steel-column-buckling", 1, new Dictionary<string, string> { ["in1"] = "1 m" }) { Name = name },
        };
        using var file = new MemoryStream();
        WorksheetFile.Save(new WorksheetDocument([region]), file);
        file.Position = 0;

        Assert.Null(region.Component!.Validate());
        Assert.Equal(name, WorksheetFile.Load(file).Document.Regions.Single().Component!.Name);
        Assert.NotNull((region.Component with { Name = "1x" }).Validate());
    }

    [Theory]
    [InlineData("Pad footing check", "pad-footing-check")]
    [InlineData("Poutre béton armé (EC2)", "poutre-beton-arme-ec2")]
    [InlineData("2D frame", "component-2d-frame")]
    public void An_id_is_made_from_the_title(string title, string id) =>
        Assert.Equal(id, WorksheetComponentSpec.IdFrom(title));
}
