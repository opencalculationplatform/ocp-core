using System.Text.Json;
using OCP.Core.Documents;

namespace OCP.Core.Persistence;

/// <summary>
/// How results are written, as last chosen (Format: the format, its digits or decimals, trailing
/// zeros, the values put in, ×10ⁿ and 0 thresholds): what a new worksheet starts with. A worksheet
/// opened keeps its own.
/// </summary>
public sealed record ResultDefaults(
    int SignificantDigits = 4,
    int? DecimalPlaces = null,
    ResultStyle DecimalStyle = ResultStyle.Decimal,
    bool TrailingZeros = false,
    bool ShowValues = false,
    int ExponentialThreshold = DocumentSettings.DefaultExponentialThreshold,
    int ZeroThreshold = DocumentSettings.DefaultZeroThreshold)
{
    public static ResultDefaults Of(DocumentSettings settings) => new(
        settings.SignificantDigits, settings.DecimalPlaces, settings.DecimalStyle, settings.TrailingZeros,
        settings.ShowValues, settings.ExponentialThreshold, settings.ZeroThreshold);

    /// <summary>The settings with these results, each value kept to what the settings allow.</summary>
    public DocumentSettings ApplyTo(DocumentSettings settings) => settings with
    {
        SignificantDigits = Math.Clamp(SignificantDigits, 1, 15),
        DecimalPlaces = DecimalPlaces is { } places ? Math.Clamp(places, 0, DocumentSettings.MaxDecimalPlaces) : null,
        DecimalStyle = DecimalStyle is ResultStyle.Significant || !Enum.IsDefined(DecimalStyle) ? ResultStyle.Decimal : DecimalStyle,
        TrailingZeros = TrailingZeros,
        ShowValues = ShowValues,
        ExponentialThreshold = Math.Clamp(ExponentialThreshold, 0, DocumentSettings.MaxExponentialThreshold),
        ZeroThreshold = Math.Clamp(ZeroThreshold, 0, DocumentSettings.MaxZeroThreshold),
    };
}

/// <summary>
/// Keeps <see cref="ResultDefaults"/> in a small JSON file. A damaged or missing file means
/// EngCal's defaults, and failing to write one must not get in the way of the work.
/// </summary>
public sealed class ResultDefaultsFile(string path)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public ResultDefaults Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<ResultDefaults>(File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    /// <summary>The settings a new worksheet starts with.</summary>
    public DocumentSettings NewSettings() => Load().ApplyTo(DocumentSettings.Default);

    public void Save(ResultDefaults defaults)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(defaults, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A convenience, like the recent-files list.
        }
    }
}
