using System.Text.Json;
using System.Text.RegularExpressions;
using OCP.Core.Documents;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>A manifest that was read, or why it could not be.</summary>
/// <param name="Manifest">The manifest; null when it has errors.</param>
/// <param name="Errors">Every problem found, for the user and the plugin's developer.</param>
public sealed record ManifestReadResult(PluginManifest? Manifest, IReadOnlyList<string> Errors)
{
    /// <summary>Whether the manifest is valid.</summary>
    public bool IsValid => Manifest is not null;
}

/// <summary>
/// Reads and validates <c>plugin.json</c>. Every rule of docs/Plugins/plugin-manifest.schema.json
/// is checked here, so a manifest that passes can be trusted to be well-formed (not its code).
/// </summary>
public static partial class ManifestReader
{
    /// <summary>The file name of a manifest in a plugin's folder or package.</summary>
    public const string FileName = "plugin.json";

    /// <summary>The largest manifest read.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>The manifest format this version reads.</summary>
    public const int CurrentManifestVersion = 1;

    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,128}\.dll$")]
    private static partial Regex AssemblyFile();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$")]
    private static partial Regex TypeName();

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}$")]
    private static partial Regex ApiVersion();

    private static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 16 };

    /// <summary>Reads a manifest file.</summary>
    public static ManifestReadResult ReadFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return Fail($"{FileName} is missing.");
            if (info.Length > MaxBytes)
                return Fail($"{FileName} is larger than {MaxBytes / 1024} KB.");
            return Read(File.ReadAllText(path));
        }
        catch (IOException e)
        {
            return Fail($"{FileName} cannot be read: {e.Message}");
        }
        catch (UnauthorizedAccessException e)
        {
            return Fail($"{FileName} cannot be read: {e.Message}");
        }
    }

    /// <summary>Reads a manifest's text.</summary>
    public static ManifestReadResult Read(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, Options);
        }
        catch (JsonException e)
        {
            return Fail($"{FileName} is not valid JSON: {e.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Fail($"{FileName} must hold a JSON object.");

            var errors = new List<string>();
            var manifestVersion = Integer(root, "manifestVersion", errors);
            if (manifestVersion is { } v && v != CurrentManifestVersion)
                errors.Add($"manifestVersion {v} is not supported; this version of OCP reads manifest version {CurrentManifestVersion}.");

            var id = Text(root, "id", errors, 64);
            if (id is not null && !ComponentData.PluginId().IsMatch(id))
                errors.Add($"id \"{id}\" must be 3 to 64 lower-case letters and digits, in words separated by '.' or '-', e.g. com.example.hvac.");

            var name = Text(root, "name", errors, 80);
            var version = Text(root, "version", errors, 64);
            if (version is not null && !SemanticVersion.TryParse(version, out _))
                errors.Add($"version \"{version}\" must be a semantic version such as 1.0.0.");
            var description = Text(root, "description", errors, 1000);

            PluginPublisher? publisher = null;
            if (Child(root, "publisher", JsonValueKind.Object, errors, required: true) is { } p)
            {
                var publisherName = Text(p, "name", errors, 100, "publisher.name");
                var url = Url(p, "url", errors, "publisher.url");
                if (publisherName is not null)
                    publisher = new PluginPublisher(publisherName, url);
            }

            Version? apiVersion = null;
            if (Text(root, "apiVersion", errors, 16) is { } api)
            {
                if (ApiVersion().IsMatch(api))
                    apiVersion = Version.Parse(api);
                else
                    errors.Add($"apiVersion \"{api}\" must be major.minor, e.g. {PluginApi.Version.Major}.{PluginApi.Version.Minor}.");
            }

            PluginEntryPoint? entry = null;
            if (Child(root, "entry", JsonValueKind.Object, errors, required: true) is { } e)
            {
                var assembly = Text(e, "assembly", errors, 132, "entry.assembly");
                var type = Text(e, "type", errors, 512, "entry.type");
                if (assembly is not null && !AssemblyFile().IsMatch(assembly))
                    errors.Add($"entry.assembly \"{assembly}\" must be the file name of a .dll in the plugin's folder, without a path.");
                if (type is not null && !TypeName().IsMatch(type))
                    errors.Add($"entry.type \"{type}\" must be a full type name such as Contoso.Hvac.HvacPlugin.");
                if (assembly is not null && type is not null)
                    entry = new PluginEntryPoint(assembly, type);
            }

            var dependencies = new List<PluginDependency>();
            if (Child(root, "dependencies", JsonValueKind.Array, errors, required: false) is { } deps)
            {
                foreach (var dependency in deps.EnumerateArray())
                {
                    if (dependency.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add("Each dependency must be an object with id and version.");
                        continue;
                    }
                    var depId = Text(dependency, "id", errors, 64, "dependencies[].id");
                    var range = Text(dependency, "version", errors, 64, "dependencies[].version");
                    if (depId is not null && !ComponentData.PluginId().IsMatch(depId))
                        errors.Add($"Dependency id \"{depId}\" is not a valid plugin id.");
                    if (range is not null && VersionRange.TryParse(range) is null)
                        errors.Add($"Dependency version \"{range}\" must be 1.2.0, >=1.2.0 or ^1.2.0.");
                    if (depId is not null && depId == id)
                        errors.Add("A plugin cannot depend on itself.");
                    if (depId is not null && range is not null)
                        dependencies.Add(new PluginDependency(depId, range));
                }
                if (dependencies.Select(d => d.Id).Distinct().Count() != dependencies.Count)
                    errors.Add("A dependency is listed twice.");
            }

            var permissions = Strings(root, "permissions", errors);
            foreach (var permission in permissions.Where(p => !PluginPermissions.All.Contains(p)))
                errors.Add($"Permission \"{permission}\" is unknown; known permissions are {string.Join(", ", PluginPermissions.All)}.");

            var categories = Strings(root, "categories", errors);
            var edition = root.TryGetProperty("edition", out _) ? Text(root, "edition", errors, 32) : PluginEditions.Community;
            if (edition is not null && !PluginEditions.All.Contains(edition))
                errors.Add($"edition \"{edition}\" must be one of {string.Join(", ", PluginEditions.All)}.");
            var license = root.TryGetProperty("license", out _) ? Text(root, "license", errors, 100) : null;
            var homepage = Url(root, "homepage", errors, "homepage");

            if (errors.Count > 0 || id is null || name is null || version is null || description is null || publisher is null || apiVersion is null || entry is null || manifestVersion is null)
                return new ManifestReadResult(null, errors.Count > 0 ? errors : ["The manifest is incomplete."]);

            return new ManifestReadResult(
                new PluginManifest(manifestVersion.Value, id, name, version, description, publisher, apiVersion, entry, dependencies, permissions.Distinct().ToList())
                {
                    License = license,
                    Homepage = homepage,
                    Categories = categories,
                    Edition = edition ?? PluginEditions.Community,
                },
                []);
        }
    }

    private static ManifestReadResult Fail(string error) => new(null, [error]);

    private static string? Text(JsonElement parent, string property, List<string> errors, int maxLength, string? label = null)
    {
        label ??= property;
        if (!parent.TryGetProperty(property, out var value))
        {
            errors.Add($"{label} is required.");
            return null;
        }
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text || text.Trim().Length == 0)
        {
            errors.Add($"{label} must be a non-empty string.");
            return null;
        }
        if (text.Length > maxLength)
        {
            errors.Add($"{label} is longer than {maxLength} characters.");
            return null;
        }
        return text.Trim();
    }

    private static int? Integer(JsonElement parent, string property, List<string> errors)
    {
        if (!parent.TryGetProperty(property, out var value))
        {
            errors.Add($"{property} is required.");
            return null;
        }
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
        {
            errors.Add($"{property} must be a whole number.");
            return null;
        }
        return number;
    }

    private static string? Url(JsonElement parent, string property, List<string> errors, string label)
    {
        if (!parent.TryGetProperty(property, out _))
            return null;
        var text = Text(parent, property, errors, 500, label);
        if (text is not null && !(Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"))
        {
            errors.Add($"{label} must be an http or https address.");
            return null;
        }
        return text;
    }

    private static JsonElement? Child(JsonElement parent, string property, JsonValueKind kind, List<string> errors, bool required)
    {
        if (!parent.TryGetProperty(property, out var value))
        {
            if (required)
                errors.Add($"{property} is required.");
            return null;
        }
        if (value.ValueKind != kind)
        {
            errors.Add($"{property} must be a JSON {kind.ToString().ToLowerInvariant()}.");
            return null;
        }
        return value;
    }

    private static List<string> Strings(JsonElement parent, string property, List<string> errors)
    {
        var list = new List<string>();
        if (Child(parent, property, JsonValueKind.Array, errors, required: false) is not { } array)
            return list;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 and <= 100 } text)
                list.Add(text);
            else
                errors.Add($"Each entry of {property} must be a string of 1 to 100 characters.");
        }
        if (list.Count > 50)
            errors.Add($"{property} has more than 50 entries.");
        return list;
    }
}
