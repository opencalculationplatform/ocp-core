using OCP.Core.Diagnostics;
using OCP.Engine.Evaluation;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>A contribution with the plugin that made it.</summary>
/// <param name="PluginId">The plugin's id.</param>
/// <param name="Item">The contribution.</param>
public sealed record Contributed<T>(string PluginId, T Item);

/// <summary>
/// What the active plugins contribute, at one moment. A new snapshot replaces it whenever
/// plugins start or stop; holders of an old one should take the new one (see
/// <see cref="PluginManager.Changed"/>).
/// </summary>
public sealed class PluginContributions
{
    /// <summary>Nothing contributed.</summary>
    public static PluginContributions Empty { get; } = new([], [], [], [], [], 0);

    internal PluginContributions(
        IReadOnlyList<Contributed<CalculationFunction>> functions,
        IReadOnlyList<Contributed<IWorksheetComponent>> components,
        IReadOnlyList<Contributed<PluginCommand>> commands,
        IReadOnlyList<Contributed<WorksheetTemplate>> templates,
        IReadOnlyList<Contributed<UnitDefinition>> units,
        int generation)
    {
        Functions = functions;
        Components = components;
        Commands = commands;
        Templates = templates;
        Units = units;
        Generation = generation;
        Library = BuildLibrary(functions);
    }

    /// <summary>Functions, by plugin.</summary>
    public IReadOnlyList<Contributed<CalculationFunction>> Functions { get; }

    /// <summary>Worksheet generators, by plugin.</summary>
    public IReadOnlyList<Contributed<IWorksheetGenerator>> Generators { get; init; } = [];

    /// <summary>A generator by plugin and type id; null when no active plugin has it.</summary>
    public IWorksheetGenerator? Generator(string pluginId, string typeId) =>
        Generators.FirstOrDefault(g => g.PluginId == pluginId && g.Item.Descriptor.TypeId == typeId)?.Item;

    /// <summary>Worksheet components, by plugin.</summary>
    public IReadOnlyList<Contributed<IWorksheetComponent>> Components { get; }

    /// <summary>Ribbon commands, by plugin.</summary>
    public IReadOnlyList<Contributed<PluginCommand>> Commands { get; }

    /// <summary>Worksheet templates, by plugin.</summary>
    public IReadOnlyList<Contributed<WorksheetTemplate>> Templates { get; }

    /// <summary>Units that were registered, by plugin.</summary>
    public IReadOnlyList<Contributed<UnitDefinition>> Units { get; }

    /// <summary>Counts up each time plugins start or stop.</summary>
    public int Generation { get; }

    /// <summary>The functions, ready for the engine.</summary>
    public FunctionLibrary Library { get; }

    /// <summary>A component by plugin and type id; null when no active plugin has it.</summary>
    public IWorksheetComponent? Component(string pluginId, string typeId) =>
        Components.FirstOrDefault(c => c.PluginId == pluginId && c.Item.Descriptor.TypeId == typeId)?.Item;

    /// <summary>A template by plugin and id; null when no active plugin has it.</summary>
    public WorksheetTemplate? Template(string pluginId, string templateId) =>
        Templates.FirstOrDefault(t => t.PluginId == pluginId && t.Item.Id == templateId)?.Item;

    private static FunctionLibrary BuildLibrary(IReadOnlyList<Contributed<CalculationFunction>> functions) =>
        FunctionAdapter.ToLibrary(functions.Select(f => f.Item));
}

/// <summary>Plugin functions as OCP's engine calls them, e.g. to test a plugin's functions in worksheet formulas.</summary>
public static class FunctionAdapter
{
    /// <summary>A function library with the given functions.</summary>
    /// <exception cref="ArgumentException">Two functions share a name, or one has a built-in's name.</exception>
    public static FunctionLibrary ToLibrary(IEnumerable<CalculationFunction> functions)
    {
        var library = new FunctionLibrary();
        foreach (var function in functions)
            library.Add(Adapt(function));
        return library;
    }

    /// <summary>A plugin function as the engine calls it. Its exceptions become the call's error.</summary>
    public static NativeFunction Adapt(CalculationFunction function) =>
        new(function.Name, function.MinArguments, function.MaxArguments, function.Signature, function.Description, function.Category, arguments =>
        {
            try
            {
                var result = function.Invoke(arguments);
                return result.Value is { } value && double.IsFinite(value.Magnitude)
                    ? NativeResult.Ok(value)
                    : NativeResult.Fail(result.Kind == FunctionErrorKind.DimensionMismatch ? DiagnosticCode.DimensionMismatch : DiagnosticCode.InvalidArgument,
                        result.Error ?? $"{function.Name} gave no finite value.", result.ArgumentIndex);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return NativeResult.Fail(DiagnosticCode.InvalidArgument, $"{function.Name} failed: {e.Message}");
            }
        });
}
