using OCP.Core.Documents;
using OCP.Core.Units;

namespace OCP.Engine.Reports;

/// <summary>A quantity whose display unit can be chosen: its id in the file, its name, its dimension and the units offered.</summary>
/// <param name="Id">Saved in <see cref="UnitChoices"/>, e.g. "length".</param>
/// <param name="Name">As the Units window shows it, e.g. "Length".</param>
/// <param name="Dimension">What every unit for it measures.</param>
/// <param name="Choices">The units offered, as typed after a result's '=' (any other of the dimension can be typed).</param>
public sealed record UnitQuantity(string Id, string Name, Dimension Dimension, IReadOnlyList<string> Choices);

/// <summary>
/// A worksheet's display units: its unit system with the units chosen per quantity over it
/// (<see cref="DocumentSettings.UnitPreset"/>, <see cref="DocumentSettings.UnitChoices"/>).
/// </summary>
public static class UnitSettings
{
    private static UnitQuantity Q(string id, string name, string si, params string[] choices) =>
        new(id, name, ExpressionEngine.ParseUnit(si)!.Dimension, choices);

    /// <summary>The quantities a unit can be chosen for, in the order the Units window lists them.</summary>
    public static IReadOnlyList<UnitQuantity> Quantities { get; } =
    [
        Q("length", "Length", "m", "mm", "cm", "m", "km", "in", "ft", "yd", "mi"),
        Q("area", "Area", "m^2", "mm^2", "cm^2", "m^2", "in^2", "ft^2"),
        Q("volume", "Volume, section modulus", "m^3", "mm^3", "cm^3", "m^3", "L", "in^3", "ft^3"),
        Q("inertia", "Second moment of area", "m^4", "mm^4", "cm^4", "m^4", "in^4", "ft^4"),
        Q("mass", "Mass", "kg", "gm", "kg", "tonne", "lb", "slug", "ton"),
        Q("time", "Time", "s", "ms", "s", "min", "hr", "day", "yr"),
        Q("force", "Force", "N", "N", "kN", "MN", "kgf", "tonnef", "lbf", "kip", "dyne"),
        Q("line", "Force per length", "N/m", "N/m", "N/mm", "kN/m", "kN/cm", "lbf/ft", "kip/ft", "lbf/in", "dyne/cm"),
        Q("moment", "Moment, energy", "N*m", "N*m", "N*mm", "kN*m", "kN*cm", "kN*mm", "MN*m", "J", "kJ", "lbf*ft", "kip*ft", "lbf*in", "kip*in", "erg"),
        Q("stress", "Stress, pressure", "Pa", "Pa", "kPa", "MPa", "GPa", "N/mm^2", "kN/m^2", "kN/cm^2", "bar", "psi", "ksi", "psf", "ksf", "dyne/cm^2"),
        Q("weight", "Unit weight", "N/m^3", "N/m^3", "kN/m^3", "lbf/ft^3", "dyne/cm^3"),
        Q("density", "Density", "kg/m^3", "kg/m^3", "tonne/m^3", "gm/cm^3", "lb/ft^3"),
        Q("velocity", "Velocity", "m/s", "m/s", "km/hr", "ft/s", "mph", "cm/s"),
        Q("acceleration", "Acceleration", "m/s^2", "m/s^2", "ft/s^2", "cm/s^2", "g"),
        Q("power", "Power", "W", "W", "kW", "MW", "hp", "erg/s"),
    ];

    /// <summary>The unit a formula can use for <paramref name="text"/> when it measures <paramref name="quantity"/>; null otherwise.</summary>
    public static Unit? Read(UnitQuantity quantity, string? text) =>
        string.IsNullOrWhiteSpace(text) || ExpressionEngine.ParseUnit(text.Trim()) is not { } unit || unit.Dimension != quantity.Dimension || unit.Offset != 0
            ? null
            : unit;

    /// <summary>The unit <paramref name="system"/> itself shows <paramref name="quantity"/> in.</summary>
    public static Unit SystemUnit(UnitPreferences system, UnitQuantity quantity) => system.PreferredUnit(quantity.Dimension);

    /// <summary>The display units of a worksheet with these settings.</summary>
    public static UnitPreferences Preferences(DocumentSettings settings) => Preferences(settings.UnitPreset, settings.UnitChoices);

    /// <summary>The display units of <paramref name="system"/> with <paramref name="choices"/> over it (units it cannot read are left out).</summary>
    public static UnitPreferences Preferences(string system, UnitChoices choices)
    {
        var chosen = Quantities
            .Select(q => Read(q, choices[q.Id]))
            .OfType<Unit>()
            .ToList();
        var preferences = UnitPreferences.System(system);
        return chosen.Count == 0 ? preferences : preferences.With(chosen);
    }

    /// <summary>The units in words, for a report: "SI" or "SI, with mm, kN, MPa".</summary>
    public static string Describe(DocumentSettings settings)
    {
        var system = UnitPreferences.System(settings.UnitPreset);
        var chosen = Quantities
            .Select(q => Read(q, settings.UnitChoices[q.Id]))
            .OfType<Unit>()
            .Select(u => OCP.Engine.Worksheet.SketchEvaluator.Pretty(u.Symbol))
            .ToList();
        return chosen.Count == 0 ? system.Name : $"{system.Name}, with {string.Join(", ", chosen)}";
    }
}
