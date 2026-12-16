using OCP.Core.Persistence;
using OCP.Core.Units;
using OCP.Engine.Evaluation;

namespace OCP.Engine.Worksheet;

/// <summary>Where a worksheet's include("file") lines find the worksheets they bring in.</summary>
public interface IWorksheetIncludes
{
    /// <summary>Every name the worksheet at <paramref name="path"/> defines, and how many of its lines have errors.</summary>
    /// <exception cref="DataFileException">It cannot be read, or includes itself; the message says why.</exception>
    (IReadOnlyDictionary<string, Binding> Names, int Errors) Load(string path);
}

/// <summary>
/// Worksheets on disk, as Mathcad's Include Worksheet: each is calculated on its own (in its
/// folder, with its own includes and data files) and its definitions are given to the line
/// that includes it. Files are read through <see cref="DiskDataFiles"/>, with its checks, so a
/// change to an included worksheet, or to a file it reads, is noticed like a data file's.
/// </summary>
public sealed class WorksheetIncludes(DiskDataFiles files, UnitPreferences preferences, FunctionLibrary? library = null) : IWorksheetIncludes
{
    /// <summary>How deep includes may nest.</summary>
    public const int MaxDepth = 8;

    private static readonly string[] Extensions = [WorksheetFile.Extension, ".engcal", ".mcdx"];

    /// <summary>The formula that includes a worksheet: its path relative to <paramref name="folder"/> when it can be, with / and LaTeX's special characters escaped.</summary>
    public static string Latex(string path, string? folder)
    {
        var written = folder is not null && System.IO.Path.GetRelativePath(folder, path) is { } relative && !System.IO.Path.IsPathRooted(relative) ? relative : path;
        var escaped = new System.Text.StringBuilder();
        foreach (var c in written.Replace('\\', '/'))
            escaped.Append(c is '{' or '}' or '#' or '$' or '%' or '&' or '_' or '^' or '~' ? $"\\{c}" : c.ToString());
        return $@"\operatorname{{include}}\left(\text{{""{escaped}""}}\right)";
    }

    private readonly IReadOnlyList<string> _within = [];

    /// <summary>
    /// Reads a Mathcad Prime worksheet (.mcdx) as an OCP one; the app gives it (Mathcad files are read
    /// outside the engine). Null: a .mcdx cannot be included.
    /// </summary>
    public Func<Stream, Core.Documents.WorksheetDocument>? MathcadReader { get; init; }

    private WorksheetIncludes(DiskDataFiles files, UnitPreferences preferences, FunctionLibrary? library, IReadOnlyList<string> within)
        : this(files, preferences, library) => _within = within;

    public (IReadOnlyDictionary<string, Binding> Names, int Errors) Load(string path)
    {
        var full = files.Resolve(path, Extensions);
        if (_within.Contains(full, StringComparer.OrdinalIgnoreCase))
            throw new DataFileException($"{Path.GetFileName(full)} includes itself, through {string.Join(" → ", _within.Append(full).Select(Path.GetFileName))}.");
        if (_within.Count >= MaxDepth)
            throw new DataFileException($"Includes nest more than {MaxDepth} deep.");

        var bytes = files.Read(path, Extensions);
        Core.Documents.WorksheetDocument document;
        try
        {
            document = Path.GetExtension(full).Equals(".mcdx", StringComparison.OrdinalIgnoreCase)
                ? (MathcadReader ?? throw new DataFileException($"{Path.GetFileName(full)} is a Mathcad worksheet, which cannot be included here."))(new MemoryStream(bytes))
                : WorksheetFile.Load(new MemoryStream(bytes)).Document;
        }
        catch (Exception e) when (e is InvalidDataException or FormatException or IOException or System.Text.Json.JsonException or System.Xml.XmlException or NotSupportedException)
        {
            throw new DataFileException($"{Path.GetFileName(full)} cannot be opened: {e.Message}");
        }

        // Its own folder for what it names without one; the same record of what was read.
        var folder = Path.GetDirectoryName(full);
        var inner = files.Within(folder);
        var calculator = new DocumentCalculator(preferences, library)
        {
            DataFiles = inner,
            Includes = new WorksheetIncludes(inner, preferences, library, [.. _within, full]) { MathcadReader = MathcadReader },
        };
        var results = calculator.Update(document);
        return (calculator.Defined(), results.Values.Count(r => r.HasErrors));
    }
}
