using OCP.Core.Units;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.SDK;

/// <summary>Shorter ways to declare <see cref="ComponentParameter"/>s.</summary>
public static class Parameters
{
    /// <summary>A quantity parameter.</summary>
    /// <param name="key">Its key, e.g. <c>span</c>.</param>
    /// <param name="label">E.g. "Span".</param>
    /// <param name="group">E.g. "Geometry".</param>
    /// <param name="dimension">The dimension it must have.</param>
    /// <param name="defaultValue">E.g. <c>6 m</c>.</param>
    /// <param name="symbol">E.g. "L"; null for none.</param>
    /// <param name="description">A hint; null for none.</param>
    public static ComponentParameter Quantity(string key, string label, string group, Dimension dimension, string defaultValue, string? symbol = null, string? description = null) =>
        new(key, label, group, ParameterKind.Quantity, defaultValue) { Dimension = dimension, Symbol = symbol, Description = description };

    /// <summary>A length parameter.</summary>
    public static ComponentParameter Length(string key, string label, string group, string defaultValue, string? symbol = null, string? description = null) =>
        Quantity(key, label, group, Dimensions.Length, defaultValue, symbol, description);

    /// <summary>A force parameter.</summary>
    public static ComponentParameter Force(string key, string label, string group, string defaultValue, string? symbol = null, string? description = null) =>
        Quantity(key, label, group, Dimensions.Force, defaultValue, symbol, description);

    /// <summary>A moment parameter.</summary>
    public static ComponentParameter Moment(string key, string label, string group, string defaultValue, string? symbol = null, string? description = null) =>
        Quantity(key, label, group, Dimensions.Force.Multiply(Dimensions.Length), defaultValue, symbol, description);

    /// <summary>A load per length parameter.</summary>
    public static ComponentParameter LineLoad(string key, string label, string group, string defaultValue, string? symbol = null, string? description = null) =>
        Quantity(key, label, group, Dimensions.ForcePerLength, defaultValue, symbol, description);

    /// <summary>A stress parameter.</summary>
    public static ComponentParameter Stress(string key, string label, string group, string defaultValue, string? symbol = null, string? description = null) =>
        Quantity(key, label, group, Dimensions.Pressure, defaultValue, symbol, description);

    /// <summary>A plain number parameter.</summary>
    public static ComponentParameter Number(string key, string label, string group, string defaultValue, string? symbol = null, string? description = null) =>
        new(key, label, group, ParameterKind.Number, defaultValue) { Symbol = symbol, Description = description };

    /// <summary>A choice among options given as (value, label) pairs.</summary>
    public static ComponentParameter Choice(string key, string label, string group, string defaultValue, IEnumerable<(string Value, string Label)> options, string? description = null) =>
        new(key, label, group, ParameterKind.Choice, defaultValue)
        {
            Options = options.Select(o => new ComponentOption(o.Value, o.Label)).ToList(),
            Description = description,
        };

    /// <summary>A choice among options whose labels are their values.</summary>
    public static ComponentParameter Choice(string key, string label, string group, string defaultValue, IEnumerable<string> options, string? description = null) =>
        Choice(key, label, group, defaultValue, options.Select(o => (o, o)), description);

    /// <summary>A yes/no parameter.</summary>
    public static ComponentParameter Flag(string key, string label, string group, bool defaultValue, string? description = null) =>
        new(key, label, group, ParameterKind.Flag, defaultValue ? "true" : "false") { Description = description };
}
