using System.Text.Json;
using System.Text.RegularExpressions;

namespace OCP.Core.Documents;

/// <summary>
/// A worksheet component made by a plugin, such as a steel beam check: which plugin and
/// component it is, and the values of its parameters as the user wrote them. OCP keeps it
/// exactly as read whether or not the plugin is installed, so a worksheet opened without the
/// plugin loses nothing and calculates again once the plugin is back.
/// </summary>
/// <param name="Plugin">The plugin's id, e.g. <c>ocp.structural-engineering</c>.</param>
/// <param name="Type">The component's type id within the plugin, e.g. <c>steel-beam</c>.</param>
/// <param name="TypeVersion">The version of the component's parameters it was saved with.</param>
/// <param name="Values">Each parameter's value by key: an expression (<c>6 m</c>, <c>L/2</c>), an option or <c>true</c>/<c>false</c>.</param>
public sealed partial record ComponentData(string Plugin, string Type, int TypeVersion, IReadOnlyDictionary<string, string> Values)
{
    public const int MaxValues = 200;
    public const int MaxValueLength = 2_000;

    /// <summary>The name the component's result is given for the formulas below it; null gives none.</summary>
    public string? Name { get; init; }

    /// <summary>The version of the plugin that last saved it, for the user's information; null if unknown.</summary>
    public string? PluginVersion { get; init; }

    /// <summary>
    /// Whether the full calculation (steps, drawings) is shown under the summary, or the summary only.
    /// </summary>
    public bool Expanded { get; init; } = true;

    /// <summary>
    /// Fields of the saved component this version of OCP does not know, kept as read and written
    /// back unchanged, so a newer OCP's data survives a round trip through an older one.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement>? Unknown { get; init; }

    /// <summary>A copy with one parameter's value changed.</summary>
    public ComponentData WithValue(string key, string value)
    {
        var values = new Dictionary<string, string>(Values, StringComparer.Ordinal) { [key] = value };
        return this with { Values = values };
    }

    /// <summary>The problem with this component, or null when it is valid.</summary>
    public string? Validate()
    {
        if (!PluginId().IsMatch(Plugin ?? string.Empty))
            return $"\"{Plugin}\" is not a valid plugin id.";
        if (!TypeId().IsMatch(Type ?? string.Empty))
            return $"\"{Type}\" is not a valid component type.";
        if (TypeVersion is < 1 or > 10_000)
            return "The component's version is out of range.";
        if (Values is null || Values.Count > MaxValues)
            return "The component has too many values.";
        foreach (var (key, value) in Values)
        {
            if (!TypeId().IsMatch(key))
                return $"\"{key}\" is not a valid parameter key.";
            if (value is null || value.Length > MaxValueLength)
                return $"The value of {key} is too long.";
        }
        if (Name is not null && !Identifier().IsMatch(Name))
            return $"\"{Name}\" is not a valid name.";
        if (PluginVersion is { Length: > 64 })
            return "The plugin version is too long.";
        return null;
    }

    /// <summary>A plugin id: lower-case words separated by dots or hyphens, at most 64 characters.</summary>
    [GeneratedRegex(@"^(?=.{3,64}$)[a-z0-9]+([.-][a-z0-9]+)*$")]
    public static partial Regex PluginId();

    /// <summary>A component type or parameter key: a letter, then letters, digits, '-' or '_'.</summary>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_-]{0,63}$")]
    public static partial Regex TypeId();

    // A name as the engine reads it: a letter, then letters, digits, _, the subscript comma (M_c,Rd)
    // and combining marks (λ̄).
    [GeneratedRegex(@"^\p{L}[\p{L}\p{N}\p{Mn}_‚]{0,63}$")]
    private static partial Regex Identifier();
}
