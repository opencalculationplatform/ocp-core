using OCP.Plugin.Abstractions;

namespace OCP.Plugin.SDK;

/// <summary>
/// A convenient base for a plugin's entry type: override <see cref="OnInitialize"/> and register
/// contributions there.
/// </summary>
/// <example>
/// <code>
/// public sealed class HelloPlugin : OcpPlugin
/// {
///     protected override void OnInitialize(IPluginContext context) =>
///         context.Register(new HelloFunctions());
/// }
/// </code>
/// </example>
public abstract class OcpPlugin : IOcpPlugin
{
    private IPluginContext? _context;

    /// <summary>The plugin's context, from <see cref="InitializeAsync"/> on.</summary>
    /// <exception cref="InvalidOperationException">Read before the plugin was initialized.</exception>
    protected IPluginContext Context => _context ?? throw new InvalidOperationException("The plugin is not initialized yet.");

    /// <inheritdoc />
    public ValueTask InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _context = context;
        OnInitialize(context);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public virtual ValueTask ShutdownAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>Registers the plugin's contributions with <see cref="IPluginContext.Register"/>.</summary>
    protected abstract void OnInitialize(IPluginContext context);
}
