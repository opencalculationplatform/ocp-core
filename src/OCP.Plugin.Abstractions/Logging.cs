namespace OCP.Plugin.Abstractions;

/// <summary>How serious a log entry is.</summary>
public enum PluginLogLevel
{
    /// <summary>Detail for the plugin's developer.</summary>
    Debug,

    /// <summary>Something worth knowing happened.</summary>
    Information,

    /// <summary>Something went wrong but the plugin carries on.</summary>
    Warning,

    /// <summary>Something failed.</summary>
    Error,
}

/// <summary>
/// A structured log: each entry has a message template with named holes, e.g.
/// <c>"Loaded {Count} sections from {File}"</c>, and the values that fill them, which are
/// kept as properties so logs can be searched by them.
/// </summary>
public interface IPluginLogger
{
    /// <summary>Writes an entry.</summary>
    /// <param name="level">How serious it is.</param>
    /// <param name="messageTemplate">The message, with <c>{Name}</c> holes filled by <paramref name="values"/> in order.</param>
    /// <param name="exception">An exception to record with it; null if none.</param>
    /// <param name="values">The values of the holes.</param>
    void Log(PluginLogLevel level, string messageTemplate, Exception? exception, params object?[] values);
}

/// <summary>Shorter ways to write to an <see cref="IPluginLogger"/>.</summary>
public static class PluginLoggerExtensions
{
    /// <summary>Writes a debug entry.</summary>
    public static void Debug(this IPluginLogger logger, string messageTemplate, params object?[] values) =>
        logger.Log(PluginLogLevel.Debug, messageTemplate, null, values);

    /// <summary>Writes an information entry.</summary>
    public static void Information(this IPluginLogger logger, string messageTemplate, params object?[] values) =>
        logger.Log(PluginLogLevel.Information, messageTemplate, null, values);

    /// <summary>Writes a warning.</summary>
    public static void Warning(this IPluginLogger logger, string messageTemplate, params object?[] values) =>
        logger.Log(PluginLogLevel.Warning, messageTemplate, null, values);

    /// <summary>Writes an error, with the exception that caused it.</summary>
    public static void Error(this IPluginLogger logger, Exception? exception, string messageTemplate, params object?[] values) =>
        logger.Log(PluginLogLevel.Error, messageTemplate, exception, values);
}
