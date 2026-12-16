using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OCP.Core.Documents;

namespace OCP.Core.Persistence;

/// <summary>
/// A worksheet made into a component: what it is called, which of the names it defines the user
/// fills in (inputs) and which it gives back (results). Anyone can make one from a worksheet,
/// without code; OCP then offers it like a plugin's component, with a form for its inputs.
/// </summary>
/// <param name="Id">Its id, e.g. <c>pad-footing</c>: a letter, then letters, digits, - or _. Saved in worksheets that use it: never change it.</param>
/// <param name="Title">Its name in menus, e.g. "Pad footing bearing check".</param>
/// <param name="Category">A heading for menus, e.g. "Foundations".</param>
/// <param name="Description">What it calculates, to which standard, and its limits.</param>
/// <param name="Version">Raised each time it is saved again, for the user's information.</param>
/// <param name="Inputs">The names the user gives values to, in the form's order.</param>
/// <param name="Results">The names it gives back; the first is the component's value for the formulas below it.</param>
public sealed record WorksheetComponentSpec(
    string Id,
    string Title,
    string Category,
    string Description,
    int Version,
    IReadOnlyList<WorksheetComponentInput> Inputs,
    IReadOnlyList<WorksheetComponentResult> Results)
{
    public const int MaxTitleLength = 100;
    public const int MaxCategoryLength = 60;
    public const int MaxDescriptionLength = 2_000;
    public const int MaxNames = 50;
    public const int MaxLabelLength = 100;
    public const int MaxExamples = 20;
    public const int MaxExampleValueLength = 200;

    /// <summary>
    /// Worked examples: inputs with the results they must give. OCP calculates them again when the
    /// component is saved or added, so a change that breaks a known answer does not pass unseen.
    /// </summary>
    public IReadOnlyList<WorksheetComponentExample> Examples { get; init; } = [];

    /// <summary>The problem with this description, or null when it is valid.</summary>
    public string? Validate()
    {
        if (!ComponentData.TypeId().IsMatch(Id ?? string.Empty))
            return $"\"{Id}\" is not a valid component id: a letter, then letters, digits, - or _.";
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > MaxTitleLength)
            return $"A component needs a title of at most {MaxTitleLength} characters.";
        if ((Category?.Length ?? 0) > MaxCategoryLength)
            return $"The category is longer than {MaxCategoryLength} characters.";
        if ((Description?.Length ?? 0) > MaxDescriptionLength)
            return $"The description is longer than {MaxDescriptionLength} characters.";
        if (Version is < 1 or > 1_000_000)
            return "The component's version is out of range.";
        if (Inputs is null || Results is null || Inputs.Count > MaxNames || Results.Count > MaxNames)
            return $"A component has at most {MaxNames} inputs and {MaxNames} results.";
        if (Results.Count == 0)
            return "A component gives back at least one result.";
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in Inputs.Select(i => i.Name).Concat(Results.Select(r => r.Name)))
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 64)
                return "A name of the component is empty or too long.";
            if (!names.Add(name))
                return $"{name} is both an input and a result, or listed twice.";
        }
        if (Inputs.Any(i => (i.Label?.Length ?? 0) > MaxLabelLength) || Results.Any(r => (r.Label?.Length ?? 0) > MaxLabelLength))
            return $"A label is longer than {MaxLabelLength} characters.";
        if ((Examples?.Count ?? 0) > MaxExamples)
            return $"A component keeps at most {MaxExamples} worked examples.";
        foreach (var example in Examples ?? [])
        {
            if (example is null || string.IsNullOrWhiteSpace(example.Name) || example.Name.Length > MaxLabelLength || example.Inputs is null || example.Expected is null
                || example.Inputs.Count > MaxNames || example.Expected.Count > MaxNames)
                return "A worked example of the component is not valid.";
            if (example.Inputs.Concat(example.Expected).Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value is null || p.Value.Length > MaxExampleValueLength))
                return $"A value of the worked example \"{example.Name}\" is empty or too long.";
            if (example.Tolerance is not (> 0 and < 1))
                return $"The tolerance of the worked example \"{example.Name}\" is out of range.";
        }
        return null;
    }

    /// <summary>The key of the <paramref name="index"/>th input in a component region's values (names may be Greek; keys are not).</summary>
    public static string InputKey(int index) => $"in{index + 1}";

    /// <summary>An id made from a title: "Pad footing check" → <c>pad-footing-check</c>.</summary>
    public static string IdFrom(string title)
    {
        var id = new StringBuilder();
        foreach (var c in title.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
                id.Append(c);
            else if (char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark && id.Length > 0 && id[^1] != '-')
                id.Append('-');
            if (id.Length >= 48)
                break;
        }
        var text = id.ToString().Trim('-');
        return text.Length == 0 || !char.IsAsciiLetter(text[0]) ? "component-" + text : text;
    }
}

/// <summary>
/// A worked example of a component: values for its inputs (<c>2 m</c>), and what its results must
/// then be (<c>0.1 MPa</c>), within <see cref="Tolerance"/> (relative; 0.001 is 0.1 %).
/// </summary>
public sealed record WorksheetComponentExample(string Name, IReadOnlyDictionary<string, string> Inputs, IReadOnlyDictionary<string, string> Expected)
{
    public double Tolerance { get; init; } = 0.001;
}

/// <summary>A name the user fills in, with the label its form shows ("Footing width").</summary>
public sealed record WorksheetComponentInput(string Name, string Label);

/// <summary>A name the component gives back, with its label ("Bearing pressure").</summary>
public sealed record WorksheetComponentResult(string Name, string Label);

/// <summary>A worksheet component as read from its file.</summary>
public sealed record WorksheetComponent(WorksheetComponentSpec Spec, WorksheetDocument Worksheet);

/// <summary>
/// A worksheet component's file (.ocpc): a zip holding its description (component.json) and
/// its worksheet (worksheet.ocp, an ordinary OCP worksheet). One file to keep, send or share.
/// </summary>
public static class ComponentPackage
{
    public const string Extension = ".ocpc";
    public const string SpecEntry = "component.json";
    public const string WorksheetEntry = "worksheet.ocp";
    private const int MaxSpecBytes = 1024 * 1024;
    private const long MaxWorksheetBytes = 256L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <exception cref="ArgumentException">The description is not valid.</exception>
    public static void Save(WorksheetComponentSpec spec, WorksheetDocument worksheet, Stream stream)
    {
        if (spec.Validate() is { } problem)
            throw new ArgumentException(problem, nameof(spec));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8);
        using (var entry = archive.CreateEntry(SpecEntry, CompressionLevel.Optimal).Open())
            entry.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(spec, Json)));
        using var sheet = archive.CreateEntry(WorksheetEntry, CompressionLevel.NoCompression).Open();
        WorksheetFile.Save(worksheet, sheet);
    }

    /// <exception cref="WorksheetFileException">The file is not a valid component; the message says why.</exception>
    public static WorksheetComponent Load(Stream stream)
    {
        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var specEntry = archive.GetEntry(SpecEntry) ?? throw new WorksheetFileException("This is not an OCP component: it has no component.json.");
            var sheetEntry = archive.GetEntry(WorksheetEntry) ?? throw new WorksheetFileException("This OCP component has no worksheet.");
            if (specEntry.Length > MaxSpecBytes || sheetEntry.Length > MaxWorksheetBytes)
                throw new WorksheetFileException("This OCP component is too large.");
            WorksheetComponentSpec? spec;
            using (var reader = specEntry.Open())
                spec = JsonSerializer.Deserialize<WorksheetComponentSpec>(reader, Json);
            if (spec is null)
                throw new WorksheetFileException("This OCP component's description is empty.");
            if (spec.Validate() is { } problem)
                throw new WorksheetFileException(problem);
            using var sheet = new MemoryStream();
            using (var reader = sheetEntry.Open())
                reader.CopyTo(sheet);
            sheet.Position = 0;
            return new WorksheetComponent(spec, WorksheetFile.Load(sheet).Document);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or NotSupportedException)
        {
            throw new WorksheetFileException($"This OCP component cannot be read: {e.Message}");
        }
    }
}
