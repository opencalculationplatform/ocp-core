using OCP.Core.Diagnostics;
using OCP.Core.Units;
using OCP.Engine.Worksheet;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>
/// Calculates worksheet components with the active plugins: checks each parameter against the
/// component's descriptor (dimension, option, flag), calls the plugin, and turns its result into
/// what the worksheet shows. The plugin's <see cref="ComponentResult"/> is passed through as the
/// outcome's payload. Never throws.
/// </summary>
public sealed class PluginComponentHost(PluginManager manager) : IComponentHost
{
    /// <inheritdoc />
    public ComponentShape? Shape(string plugin, string type)
    {
        if (manager.Contributions.Component(plugin, type) is not { } component)
            return null;
        var parameters = component.Descriptor.Parameters;
        return new ComponentShape(
            parameters.Where(p => p.Kind is ParameterKind.Quantity or ParameterKind.Number).Select(p => p.Key).ToList(),
            parameters.Where(p => p.Kind is ParameterKind.Choice or ParameterKind.Flag).Select(p => p.Key).ToList(),
            parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal));
    }

    /// <inheritdoc />
    public string Stamp(string plugin) => manager.StampOf(plugin);

    /// <inheritdoc />
    public ComponentOutcome Calculate(ComponentRequest request)
    {
        if (manager.Contributions.Component(request.Plugin, request.Type) is not { } component)
            return new ComponentOutcome(null, [Warning($"The plugin \"{request.Plugin}\" is not active; the component is kept unchanged.")]) { Missing = true };

        var descriptor = component.Descriptor;
        var errors = new List<string>();
        foreach (var parameter in descriptor.Parameters)
        {
            var label = parameter.Symbol is { } symbol ? $"{parameter.Label} ({symbol})" : parameter.Label;
            switch (parameter.Kind)
            {
                case ParameterKind.Quantity or ParameterKind.Number:
                    if (request.InputErrors.TryGetValue(parameter.Key, out var why))
                        errors.Add($"{label}: {why}");
                    else if (!request.Values.TryGetValue(parameter.Key, out var value))
                        errors.Add($"{label} has no value.");
                    else if (!double.IsFinite(value.Magnitude))
                        errors.Add($"{label} is not a finite value.");
                    else if (parameter.Kind == ParameterKind.Number && !value.Dimension.IsDimensionless)
                        errors.Add($"{label} must be a plain number, but is in {UnitFormatter.PreferredUnit(value.Dimension).Symbol}.");
                    else if (parameter.Kind == ParameterKind.Quantity && value.Dimension != parameter.Dimension)
                        errors.Add($"{label} must be in {UnitFormatter.PreferredUnit(parameter.Dimension).Symbol} or a unit of the same kind, but is {(value.Dimension.IsDimensionless ? "a plain number" : $"in {UnitFormatter.PreferredUnit(value.Dimension).Symbol}")}.");
                    break;
                case ParameterKind.Choice:
                    if (!request.Choices.TryGetValue(parameter.Key, out var choice) || parameter.Options.All(o => o.Value != choice))
                        errors.Add($"{label} must be one of {string.Join(", ", parameter.Options.Select(o => o.Value).Take(8))}{(parameter.Options.Count > 8 ? ", …" : string.Empty)}.");
                    break;
                case ParameterKind.Flag:
                    if (!request.Choices.TryGetValue(parameter.Key, out var flag) || flag is not ("true" or "false"))
                        errors.Add($"{label} must be true or false.");
                    break;
            }
        }
        if (errors.Count > 0)
        {
            var failure = ComponentResult.Failure(descriptor.DisplayName, errors.ToArray());
            return new ComponentOutcome(null, errors.Select(Error).ToList()) { Payload = failure, Report = ReportFormatter.Format(failure) };
        }

        var settings = (IPluginSettings?)manager.SettingsOf(request.Plugin) ?? EmptySettings.Instance;
        var input = new ComponentInput(request.Values, request.Choices, settings);
        ComponentResult result;
        // Reports are text in OCP's one number format (a point for decimals), whatever the machine's culture.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            result = component.Calculate(input, CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            manager.Log.Write(request.Plugin, PluginLogLevel.Error, "Component {Type} failed: {Message}", e, request.Type, e.Message);
            var failure = ComponentResult.Failure(descriptor.DisplayName, $"The calculation failed: {e.Message}");
            return new ComponentOutcome(null, [Error(failure.Errors[0])]) { Payload = failure, Report = ReportFormatter.Format(failure) };
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }

        var diagnostics = result.Status switch
        {
            ComponentStatus.Error => result.Errors.DefaultIfEmpty(result.Summary).Select(Error).ToList(),
            ComponentStatus.Failed => [Warning($"Not verified: {result.Summary}")],
            _ => new List<Diagnostic>(),
        };
        var defined = result.Status == ComponentStatus.Error ? null
            : result.Value ?? (result.Utilization is { } utilization ? Quantity.Dimensionless(utilization) : null);
        return new ComponentOutcome(defined is { } v && double.IsFinite(v.Magnitude) ? v : null, diagnostics) { Payload = result, Report = ReportFormatter.Format(result) };
    }

    private static Diagnostic Error(string message) => new(DiagnosticCode.InvalidArgument, message, default);

    private static Diagnostic Warning(string message) => new(DiagnosticCode.InvalidArgument, message, default, DiagnosticSeverity.Warning);

    private sealed class EmptySettings : IPluginSettings
    {
        public static EmptySettings Instance { get; } = new();

        public string Get(string key) => throw new KeyNotFoundException($"The plugin declares no setting \"{key}\".");

        public IReadOnlyDictionary<string, string> Values { get; } = new Dictionary<string, string>();

        public bool IsChanged(string key) => false;
    }
}
