using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>One entry of the plugin log.</summary>
/// <param name="Time">When it was written.</param>
/// <param name="Source">The plugin's id, or <c>ocp</c> for OCP's plugin runtime itself.</param>
/// <param name="Level">How serious it is.</param>
/// <param name="Template">The message template, e.g. "Loaded {Count} sections".</param>
/// <param name="Message">The template with its values filled in.</param>
/// <param name="Properties">The values by hole name, for searching.</param>
/// <param name="Exception">The exception recorded with it, as text; null if none.</param>
public sealed record PluginLogEntry(
    DateTimeOffset Time,
    string Source,
    PluginLogLevel Level,
    string Template,
    string Message,
    IReadOnlyDictionary<string, string?> Properties,
    string? Exception);

/// <summary>
/// The structured log of the plugin runtime and every plugin: kept in memory (the most recent
/// entries of each source, for the Plugin Manager) and, when a file is given, appended to it
/// as one JSON object per line.
/// </summary>
public sealed partial class PluginLog
{
    /// <summary>How many entries are kept in memory per source.</summary>
    public const int EntriesPerSource = 500;

    /// <summary>The source name of OCP's own plugin runtime.</summary>
    public const string RuntimeSource = "ocp";

    private readonly ConcurrentDictionary<string, ConcurrentQueue<PluginLogEntry>> _entries = new(StringComparer.Ordinal);
    private readonly string? _file;
    private readonly Lock _fileLock = new();

    /// <param name="file">A JSON-lines file to append to; null keeps the log in memory only.</param>
    public PluginLog(string? file = null)
    {
        _file = file;
    }

    /// <summary>Raised after each entry is written, on the writer's thread.</summary>
    public event Action<PluginLogEntry>? Written;

    /// <summary>The entries kept for a source, oldest first.</summary>
    public IReadOnlyList<PluginLogEntry> EntriesOf(string source) =>
        _entries.TryGetValue(source, out var queue) ? queue.ToList() : [];

    /// <summary>A logger that writes entries for <paramref name="source"/>.</summary>
    public IPluginLogger For(string source) => new SourceLogger(this, source);

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex Hole();

    /// <summary>Writes an entry; never throws.</summary>
    public void Write(string source, PluginLogLevel level, string template, Exception? exception, params object?[] values)
    {
        try
        {
            var properties = new Dictionary<string, string?>(StringComparer.Ordinal);
            var index = 0;
            var message = Hole().Replace(template, match =>
            {
                var name = match.Groups[1].Value;
                var value = index < values.Length ? values[index++] : null;
                var text = value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value?.ToString();
                properties[name] = text;
                return text ?? "null";
            });
            var entry = new PluginLogEntry(DateTimeOffset.Now, source, level, template, message, properties, exception?.ToString());

            var queue = _entries.GetOrAdd(source, _ => new ConcurrentQueue<PluginLogEntry>());
            queue.Enqueue(entry);
            while (queue.Count > EntriesPerSource && queue.TryDequeue(out _))
            {
            }

            if (_file is not null)
            {
                var line = JsonSerializer.Serialize(new
                {
                    time = entry.Time,
                    source,
                    level = level.ToString(),
                    template,
                    message,
                    properties,
                    exception = entry.Exception,
                });
                lock (_fileLock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                    File.AppendAllText(_file, line + Environment.NewLine, Encoding.UTF8);
                }
            }

            Written?.Invoke(entry);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            // A log that cannot be written must not take OCP down.
        }
    }

    private sealed class SourceLogger(PluginLog log, string source) : IPluginLogger
    {
        public void Log(PluginLogLevel level, string messageTemplate, Exception? exception, params object?[] values) =>
            log.Write(source, level, messageTemplate, exception, values);
    }
}
