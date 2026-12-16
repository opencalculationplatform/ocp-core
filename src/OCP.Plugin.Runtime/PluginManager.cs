using System.Reflection;
using System.Text.RegularExpressions;
using OCP.Core.Documents;
using OCP.Core.Units;
using OCP.Engine.Evaluation;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>
/// Finds, checks, loads, starts and stops plugins; installs and uninstalls packages; and
/// gathers what the active plugins contribute.
/// </summary>
/// <remarks>
/// <para>Lifecycle: <see cref="InitializeAsync"/> discovers every plugin and starts the enabled,
/// compatible ones whose dependencies are met, dependencies first. Enabling, disabling,
/// installing or uninstalling restarts the set of plugins, so dependencies stay consistent;
/// plugins should keep no state they cannot rebuild. <see cref="ShutdownAsync"/> stops them in
/// reverse order.</para>
/// <para>Calls are not thread-safe: make them from one thread (OCP's user interface thread).
/// <see cref="Contributions"/> may be read from any thread.</para>
/// </remarks>
public sealed partial class PluginManager : IAsyncDisposable
{
    private readonly PluginManagerOptions _options;
    private readonly PluginStateStore _state;
    private readonly Dictionary<string, PluginSettings> _settings = new(StringComparer.Ordinal);
    private readonly List<ActivePlugin> _active = [];
    private List<PluginInfo> _plugins = [];
    private volatile PluginContributions _contributions = PluginContributions.Empty;
    private int _generation;

    /// <param name="options">Where plugins are found and kept.</param>
    public PluginManager(PluginManagerOptions options)
    {
        _options = options;
        _state = new PluginStateStore(options.DataFolder is { } data ? Path.Combine(data, "plugins.json") : null);
        Log = new PluginLog(options.DataFolder is { } folder ? Path.Combine(folder, "logs", "plugins.log") : null);
    }

    /// <summary>The log of the runtime and every plugin.</summary>
    public PluginLog Log { get; }

    /// <summary>Every plugin found, in the order they were found.</summary>
    public IReadOnlyList<PluginInfo> Plugins => _plugins;

    /// <summary>What the active plugins contribute.</summary>
    public PluginContributions Contributions => _contributions;

    /// <summary>Raised after plugins started or stopped, on the calling thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised after a plugin's setting changed, with the plugin's id.</summary>
    public event Action<string>? SettingsChanged;

    /// <summary>Whether packages can be installed (an install folder was given).</summary>
    public bool CanInstall => _options.InstallFolder is not null;

    /// <summary>A plugin's settings; null when it has none or is not known.</summary>
    public PluginSettings? SettingsOf(string id) =>
        _settings.TryGetValue(id, out var settings) && settings.Definitions.Count > 0 ? settings : null;

    /// <summary>A text that changes whenever a component of the plugin could calculate differently.</summary>
    public string StampOf(string pluginId)
    {
        var plugin = _active.FirstOrDefault(p => p.Manifest.Id == pluginId);
        return plugin is null ? "inactive" : $"{plugin.Manifest.Version}#{_generation}#{plugin.Settings.Stamp}";
    }

    /// <summary>Discovers every plugin and starts the enabled ones.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        RemovePendingFolders();
        await StartAsync(cancellationToken);
    }

    /// <summary>Enables or disables a plugin, restarting the plugins.</summary>
    public async Task SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default)
    {
        if (_state.IsEnabled(id) == enabled)
            return;
        _state.SetEnabled(id, enabled);
        Log.Write(PluginLog.RuntimeSource, PluginLogLevel.Information, "Plugin {Id} {Action} by the user", null, id, enabled ? "enabled" : "disabled");
        await RestartAsync(cancellationToken);
    }

    /// <summary>
    /// Installs a package. A plugin with the same id that was installed before is replaced; one
    /// shipped with OCP stays, and the later version of the two is used.
    /// </summary>
    /// <returns>The installed plugin as it now stands.</returns>
    /// <exception cref="PluginPackageException">The package is invalid, or cannot be installed.</exception>
    public async Task<PluginInfo> InstallAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        var installFolder = _options.InstallFolder ?? throw new PluginPackageException("This OCP cannot install plugins.");
        var manifest = PluginPackage.ReadManifest(packagePath);
        if (!PluginApi.Supports(manifest.ApiVersion))
            throw new PluginPackageException($"{manifest.Name} {manifest.Version} needs plugin API {manifest.ApiVersion}; this OCP has API {PluginApi.Version}.");

        // Unpack beside, then swap: a failed install leaves the old version in place.
        Directory.CreateDirectory(installFolder);
        var target = Path.Combine(installFolder, manifest.Id);
        var staging = Path.Combine(installFolder, $".staging-{manifest.Id}-{Guid.NewGuid():N}");
        PluginPackage.Extract(packagePath, staging);

        await StopAllAsync(cancellationToken);
        try
        {
            if (Directory.Exists(target))
            {
                var old = Path.Combine(installFolder, $".old-{manifest.Id}-{Guid.NewGuid():N}");
                Directory.Move(target, old);
                if (!TryDelete(old))
                    _state.AddPendingRemoval(old);
            }
            Directory.Move(staging, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            PluginPackage.TryDelete(staging);
            await StartAsync(cancellationToken);
            throw new PluginPackageException($"{manifest.Name} cannot be installed: {e.Message}", e);
        }

        _state.SetEnabled(manifest.Id, true);
        Log.Write(PluginLog.RuntimeSource, PluginLogLevel.Information, "Installed {Id} {Version} from {Package}", null, manifest.Id, manifest.Version, Path.GetFileName(packagePath));
        await StartAsync(cancellationToken);
        return _plugins.First(p => p.Id == manifest.Id && string.Equals(p.Folder, target, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Uninstalls a plugin the user installed. Plugins shipped with OCP can only be disabled.</summary>
    /// <exception cref="InvalidOperationException">The plugin is not one the user installed.</exception>
    public async Task UninstallAsync(string id, CancellationToken cancellationToken = default)
    {
        var plugin = _plugins.FirstOrDefault(p => p.Id == id && p.Source == PluginSource.Installed)
            ?? throw new InvalidOperationException($"{id} was not installed by the user, so it cannot be uninstalled; it can be disabled.");
        await StopAllAsync(cancellationToken);
        if (!TryDelete(plugin.Folder))
            _state.AddPendingRemoval(plugin.Folder);
        Log.Write(PluginLog.RuntimeSource, PluginLogLevel.Information, "Uninstalled {Id}", null, id);
        await StartAsync(cancellationToken);
    }

    /// <summary>Sets one of a plugin's settings, or resets it with null.</summary>
    /// <returns>Null when set, else why not.</returns>
    public string? SetSetting(string id, string key, string? value)
    {
        if (SettingsOf(id) is not { } settings)
            return $"{id} has no settings.";
        var problem = settings.Set(key, value);
        if (problem is null)
        {
            Log.Write(id, PluginLogLevel.Information, "Setting {Key} set to {Value}", null, key, value ?? "(default)");
            _contributions = Snapshot();   // new generation: results recalculate
            SettingsChanged?.Invoke(id);
        }
        return problem;
    }

    /// <summary>Stops every plugin.</summary>
    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        await StopAllAsync(cancellationToken);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAllAsync(CancellationToken.None);

    private async Task RestartAsync(CancellationToken cancellationToken)
    {
        await StopAllAsync(cancellationToken);
        await StartAsync(cancellationToken);
    }

    // Discover, decide, then start in dependency order.
    private async Task StartAsync(CancellationToken cancellationToken)
    {
        var found = Discover();
        var chosen = ChooseCopies(found);
        var infos = new Dictionary<string, PluginInfo>(StringComparer.Ordinal);
        foreach (var candidate in found)
        {
            if (candidate.Manifest is null)
                infos[candidate.Key] = Info(candidate, PluginStatus.Invalid, candidate.Errors);
            else if (!chosen.Contains(candidate))
                infos[candidate.Key] = Info(candidate, PluginStatus.Superseded, ["Another copy of this plugin with a later version is used."]);
        }

        var usable = chosen.ToDictionary(c => c.Manifest!.Id, StringComparer.Ordinal);
        foreach (var candidate in OrderByDependencies(usable.Values, infos))
        {
            var manifest = candidate.Manifest!;
            if (infos.ContainsKey(candidate.Key))
                continue;   // a dependency cycle, already recorded
            if (!_state.IsEnabled(manifest.Id))
            {
                infos[candidate.Key] = Info(candidate, PluginStatus.Disabled, []);
                continue;
            }
            if (!PluginApi.Supports(manifest.ApiVersion))
            {
                infos[candidate.Key] = Info(candidate, PluginStatus.Incompatible,
                    [$"Built for plugin API {manifest.ApiVersion}; this OCP has plugin API {PluginApi.Version}. Install a version of the plugin made for this OCP."]);
                continue;
            }
            if (_options.Policy.Refusal(manifest) is { } refusal)
            {
                infos[candidate.Key] = Info(candidate, PluginStatus.Refused, [refusal]);
                continue;
            }
            var missing = MissingDependencies(manifest, usable);
            if (missing.Count > 0)
            {
                infos[candidate.Key] = Info(candidate, PluginStatus.MissingDependency, missing);
                continue;
            }

            var (active, problem) = await LoadAsync(candidate, cancellationToken);
            if (active is null)
            {
                infos[candidate.Key] = Info(candidate, PluginStatus.Failed, [problem!]);
                continue;
            }
            _active.Add(active);
            infos[candidate.Key] = Info(candidate, PluginStatus.Active, active.Warnings) with { Contributions = active.Summary };
        }

        _plugins = found.Select(c => infos[c.Key]).ToList();
        _contributions = Snapshot();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private PluginInfo Info(Candidate candidate, PluginStatus status, IReadOnlyList<string> problems) =>
        new(candidate.Manifest?.Id ?? Path.GetFileName(candidate.Folder), candidate.Folder, candidate.Source, candidate.Manifest, status, problems)
        {
            Enabled = _state.IsEnabled(candidate.Manifest?.Id ?? Path.GetFileName(candidate.Folder)),
        };

    private List<string> MissingDependencies(PluginManifest manifest, Dictionary<string, Candidate> usable)
    {
        var missing = new List<string>();
        foreach (var dependency in manifest.Dependencies)
        {
            var range = VersionRange.TryParse(dependency.Version)!;
            var active = _active.FirstOrDefault(a => a.Manifest.Id == dependency.Id);
            if (active is not null && range.Includes(SemanticVersion.Parse(active.Manifest.Version)))
                continue;
            if (active is not null)
                missing.Add($"Needs {dependency.Id} {range}, but version {active.Manifest.Version} is installed.");
            else if (!usable.ContainsKey(dependency.Id))
                missing.Add($"Needs {dependency.Id} {range}, which is not installed.");
            else if (!_state.IsEnabled(dependency.Id))
                missing.Add($"Needs {dependency.Id}, which is disabled.");
            else
                missing.Add($"Needs {dependency.Id}, which could not start.");
        }
        return missing;
    }

    // Dependencies before the plugins that need them; a cycle is recorded as such.
    private static List<Candidate> OrderByDependencies(IEnumerable<Candidate> candidates, Dictionary<string, PluginInfo> infos)
    {
        var byId = candidates.ToDictionary(c => c.Manifest!.Id, StringComparer.Ordinal);
        var ordered = new List<Candidate>();
        var state = new Dictionary<string, int>(StringComparer.Ordinal);   // 1 visiting, 2 done
        void Visit(Candidate candidate, Stack<string> path)
        {
            var id = candidate.Manifest!.Id;
            if (state.GetValueOrDefault(id) == 2)
                return;
            if (state.GetValueOrDefault(id) == 1)
            {
                var cycle = path.Reverse().SkipWhile(p => p != id).Append(id).ToList();
                foreach (var member in cycle.Distinct())
                    if (byId.TryGetValue(member, out var inCycle))
                        infos[inCycle.Key] = new PluginInfo(member, inCycle.Folder, inCycle.Source, inCycle.Manifest, PluginStatus.MissingDependency,
                            [$"Its dependencies form a cycle: {string.Join(" → ", cycle)}."]);
                return;
            }
            state[id] = 1;
            path.Push(id);
            foreach (var dependency in candidate.Manifest.Dependencies)
                if (byId.TryGetValue(dependency.Id, out var next))
                    Visit(next, path);
            path.Pop();
            state[id] = 2;
            ordered.Add(candidate);
        }
        foreach (var candidate in byId.Values.OrderBy(c => c.Manifest!.Id, StringComparer.Ordinal))
            Visit(candidate, new Stack<string>());
        return ordered;
    }

    private async Task<(ActivePlugin? Plugin, string? Problem)> LoadAsync(Candidate candidate, CancellationToken cancellationToken)
    {
        var manifest = candidate.Manifest!;
        var logger = Log.For(manifest.Id);
        var mainPath = Path.GetFullPath(Path.Combine(candidate.Folder, manifest.Entry.Assembly));
        if (!File.Exists(mainPath))
            return (null, $"Its entry assembly {manifest.Entry.Assembly} is missing.");

        var dependencies = _active.Where(a => manifest.Dependencies.Any(d => d.Id == a.Manifest.Id)).Select(a => a.LoadContext).ToList();
        var loadContext = new PluginLoadContext(manifest.Id, mainPath, dependencies);
        if (!_settings.TryGetValue(manifest.Id, out var settings))
        {
            settings = new PluginSettings(_options.DataFolder is { } data ? Path.Combine(data, "settings", manifest.Id + ".json") : null);
            _settings[manifest.Id] = settings;
        }

        var context = new PluginContext(manifest, _options.HostVersion, logger, settings,
            _options.DataFolder is { } dataFolder ? Path.Combine(dataFolder, "data", manifest.Id) : Path.Combine(Path.GetTempPath(), "ocp-plugin-data", manifest.Id));
        IOcpPlugin? instance = null;
        try
        {
            var assembly = loadContext.LoadMain(mainPath);
            var type = assembly.GetType(manifest.Entry.Type, throwOnError: false);
            if (type is null)
                return Fail($"Its entry type {manifest.Entry.Type} is not in {manifest.Entry.Assembly}.");
            if (!typeof(IOcpPlugin).IsAssignableFrom(type) || type.IsAbstract || !type.IsClass)
                return Fail($"Its entry type {manifest.Entry.Type} does not implement {nameof(IOcpPlugin)} (plugin API {PluginApi.Version}).");
            if (type.GetConstructor(BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes) is null)
                return Fail($"Its entry type {manifest.Entry.Type} has no public constructor without parameters.");

            instance = (IOcpPlugin)Activator.CreateInstance(type)!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.Timeout);
            await instance.InitializeAsync(context, timeout.Token).AsTask().WaitAsync(timeout.Token);
            context.Seal();

            var active = new ActivePlugin(manifest, loadContext, instance, settings);
            Collect(active, context.Registered, logger);
            Log.Write(PluginLog.RuntimeSource, PluginLogLevel.Information, "Started {Id} {Version}: {Contributions}", null, manifest.Id, manifest.Version, active.Summary);
            return (active, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Fail($"It did not start within {_options.Timeout.TotalSeconds:0} seconds.");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            var inner = e is TargetInvocationException { InnerException: { } cause } ? cause : e;
            Log.Write(manifest.Id, PluginLogLevel.Error, "Failed to start: {Message}", inner, inner.Message);
            return Fail($"It failed to start: {inner.Message}");
        }

        (ActivePlugin?, string?) Fail(string problem)
        {
            Log.Write(PluginLog.RuntimeSource, PluginLogLevel.Error, "Plugin {Id} not started: {Problem}", null, manifest.Id, problem);
            settings.Clear();
            UnitCatalog.Unregister(manifest.Id);
            loadContext.Unload();
            return (null, problem);
        }
    }

    [GeneratedRegex(@"^\p{L}[\p{L}\p{N}_]{0,63}$")]
    private static partial Regex FunctionName();

    // Reads what a plugin registered, refusing what would clash with OCP or another plugin.
    private void Collect(ActivePlugin plugin, IReadOnlyList<IPluginContribution> registered, IPluginLogger logger)
    {
        var id = plugin.Manifest.Id;
        var functionNames = _active.SelectMany(a => a.Functions).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var contribution in registered)
        {
            if (contribution is ICalculationFunctionProvider functions)
            {
                foreach (var function in Safe(() => functions.GetFunctions(), logger))
                {
                    if (!FunctionName().IsMatch(function.Name) || function.MinArguments < 0 || function.MaxArguments < function.MinArguments || function.MaxArguments > 64)
                        plugin.Warn($"Function \"{function.Name}\" was not added: its name or argument counts are invalid.", logger);
                    else if (BuiltIns.IsBuiltIn(function.Name))
                        plugin.Warn($"Function {function.Name} was not added: OCP has a built-in of that name.", logger);
                    else if (!functionNames.Add(function.Name))
                        plugin.Warn($"Function {function.Name} was not added: another plugin already has it.", logger);
                    else
                        plugin.Functions.Add(function);
                }
            }
            if (contribution is IUnitProvider units)
            {
                foreach (var unit in Safe(() => units.GetUnits(), logger))
                {
                    if (UnitCatalog.Register(new Unit(unit.Symbol, unit.Scale, unit.Dimension), id) is { } refusal)
                        plugin.Warn($"Unit {unit.Symbol} was not added: {refusal}", logger);
                    else
                        plugin.Units.Add(unit);
                }
            }
            if (contribution is IWorksheetComponentProvider components)
            {
                foreach (var component in Safe(() => components.GetComponents(), logger))
                {
                    if (ComponentProblem(component.Descriptor) is { } problem)
                        plugin.Warn($"Component \"{component.Descriptor.TypeId}\" was not added: {problem}", logger);
                    else if (plugin.Components.Any(c => c.Descriptor.TypeId == component.Descriptor.TypeId))
                        plugin.Warn($"Component {component.Descriptor.TypeId} was not added: the plugin has another of that id.", logger);
                    else
                        plugin.Components.Add(component);
                }
            }
            if (contribution is IWorksheetGeneratorProvider generators)
            {
                foreach (var generator in Safe(() => generators.GetGenerators(), logger))
                {
                    var d = generator.Descriptor;
                    if (!ComponentData.TypeId().IsMatch(d.TypeId) || d.Version < 1 || d.Inputs.Select(i => i.Key).Distinct().Count() != d.Inputs.Count || d.Inputs.Any(i => !ComponentData.TypeId().IsMatch(i.Key)))
                        plugin.Warn($"Generator \"{d.TypeId}\" was not added: its type id, version or input keys are invalid.", logger);
                    else if (plugin.Generators.Any(g => g.Descriptor.TypeId == d.TypeId))
                        plugin.Warn($"Generator {d.TypeId} was not added: the plugin has another of that id.", logger);
                    else
                        plugin.Generators.Add(generator);
                }
            }
            if (contribution is ICommandProvider commands)
                plugin.Commands.AddRange(Safe(() => commands.GetCommands(), logger).Where(c => c.Id.Length > 0 && c.Label.Length > 0));
            if (contribution is ITemplateProvider templates)
                plugin.Templates.AddRange(Safe(() => templates.GetTemplates(), logger).Where(t => t.Id.Length > 0 && t.Regions.Count > 0));
        }
    }

    /// <summary>
    /// The problem with a component's descriptor that would keep OCP from offering it, or null
    /// when it is valid. Plugin tests can call it to catch a mistake before OCP does.
    /// </summary>
    public static string? ComponentProblem(ComponentDescriptor descriptor)
    {
        if (!ComponentData.TypeId().IsMatch(descriptor.TypeId))
            return "its type id must start with a letter and hold only letters, digits, '-' and '_'.";
        if (descriptor.Version < 1)
            return "its version must be 1 or more.";
        if (descriptor.Parameters.Count > ComponentData.MaxValues)
            return "it has too many parameters.";
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in descriptor.Parameters)
        {
            if (!ComponentData.TypeId().IsMatch(parameter.Key) || !keys.Add(parameter.Key))
                return $"parameter key \"{parameter.Key}\" is invalid or used twice.";
            if (parameter.Kind == ParameterKind.Choice && parameter.Options.All(o => o.Value != parameter.DefaultValue))
                return $"the default of {parameter.Key} is not one of its options.";
            if (parameter.Kind == ParameterKind.Flag && parameter.DefaultValue is not ("true" or "false"))
                return $"the default of flag {parameter.Key} must be true or false.";
        }
        return null;
    }

    private static IReadOnlyList<T> Safe<T>(Func<IEnumerable<T>> get, IPluginLogger logger)
    {
        try
        {
            return get().Where(item => item is not null).ToList();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            logger.Error(e, "A contribution could not be read: {Message}", e.Message);
            return [];
        }
    }

    private PluginContributions Snapshot() => new(
        _active.SelectMany(a => a.Functions.Select(f => new Contributed<CalculationFunction>(a.Manifest.Id, f))).ToList(),
        _active.SelectMany(a => a.Components.Select(c => new Contributed<IWorksheetComponent>(a.Manifest.Id, c))).ToList(),
        _active.SelectMany(a => a.Commands.Select(c => new Contributed<PluginCommand>(a.Manifest.Id, c))).ToList(),
        _active.SelectMany(a => a.Templates.Select(t => new Contributed<WorksheetTemplate>(a.Manifest.Id, t))).ToList(),
        _active.SelectMany(a => a.Units.Select(u => new Contributed<UnitDefinition>(a.Manifest.Id, u))).ToList(),
        ++_generation)
    {
        Generators = _active.SelectMany(a => a.Generators.Select(g => new Contributed<IWorksheetGenerator>(a.Manifest.Id, g))).ToList(),
    };

    private async Task StopAllAsync(CancellationToken cancellationToken)
    {
        for (var i = _active.Count - 1; i >= 0; i--)
        {
            var plugin = _active[i];
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_options.Timeout);
                await plugin.Instance.ShutdownAsync(timeout.Token).AsTask().WaitAsync(timeout.Token);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log.Write(plugin.Manifest.Id, PluginLogLevel.Warning, "Did not shut down cleanly: {Message}", e, e.Message);
            }
            UnitCatalog.Unregister(plugin.Manifest.Id);
            plugin.Settings.Clear();
            plugin.LoadContext.Unload();
        }
        _active.Clear();
        _contributions = Snapshot();
    }

    // Every folder with a plugin.json, shipped first, then installed.
    private List<Candidate> Discover()
    {
        var found = new List<Candidate>();
        void Scan(string? root, PluginSource source)
        {
            if (root is null || !Directory.Exists(root))
                return;
            foreach (var folder in Directory.EnumerateDirectories(root).Where(f => !Path.GetFileName(f).StartsWith('.')).Order(StringComparer.OrdinalIgnoreCase))
            {
                var manifestPath = Path.Combine(folder, ManifestReader.FileName);
                if (!File.Exists(manifestPath))
                    continue;
                var result = ManifestReader.ReadFile(manifestPath);
                if (!result.IsValid)
                    Log.Write(PluginLog.RuntimeSource, PluginLogLevel.Warning, "Invalid manifest in {Folder}: {Errors}", null, folder, string.Join(" ", result.Errors));
                found.Add(new Candidate(Path.GetFullPath(folder), source, result.Manifest, result.Errors));
            }
        }
        Scan(_options.BundledFolder, PluginSource.Bundled);
        Scan(_options.InstallFolder, PluginSource.Installed);
        return found;
    }

    // Of copies with the same id, the latest version; on a tie, the one shipped with OCP.
    private static HashSet<Candidate> ChooseCopies(List<Candidate> found) =>
        found.Where(c => c.Manifest is not null)
            .GroupBy(c => c.Manifest!.Id, StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(c => SemanticVersion.Parse(c.Manifest!.Version))
                .ThenBy(c => c.Source)
                .First())
            .ToHashSet();

    private void RemovePendingFolders()
    {
        foreach (var folder in _state.PendingRemovals.ToList())
            if (TryDelete(folder) || !Directory.Exists(folder))
                _state.RemovePendingRemoval(folder);
    }

    private static bool TryDelete(string folder)
    {
        PluginPackage.TryDelete(folder);
        return !Directory.Exists(folder);
    }

    private sealed record Candidate(string Folder, PluginSource Source, PluginManifest? Manifest, IReadOnlyList<string> Errors)
    {
        public string Key => Folder;
    }

    private sealed class ActivePlugin(PluginManifest manifest, PluginLoadContext loadContext, IOcpPlugin instance, PluginSettings settings)
    {
        public PluginManifest Manifest { get; } = manifest;
        public PluginLoadContext LoadContext { get; } = loadContext;
        public IOcpPlugin Instance { get; } = instance;
        public PluginSettings Settings { get; } = settings;
        public List<CalculationFunction> Functions { get; } = [];
        public List<UnitDefinition> Units { get; } = [];
        public List<IWorksheetComponent> Components { get; } = [];
        public List<IWorksheetGenerator> Generators { get; } = [];
        public List<PluginCommand> Commands { get; } = [];
        public List<WorksheetTemplate> Templates { get; } = [];
        public List<string> Warnings { get; } = [];

        public string Summary
        {
            get
            {
                var parts = new List<string>();
                void Add(int count, string what)
                {
                    if (count > 0)
                        parts.Add($"{count} {what}{(count == 1 ? string.Empty : "s")}");
                }
                Add(Functions.Count, "function");
                Add(Generators.Count, "generator");
                Add(Components.Count, "component");
                Add(Templates.Count, "template");
                Add(Commands.Count, "command");
                Add(Units.Count, "unit");
                Add(Settings.Definitions.Count, "setting");
                return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
            }
        }

        public void Warn(string message, IPluginLogger logger)
        {
            Warnings.Add(message);
            logger.Warning("{Message}", message);
        }
    }

    // What a plugin sees of OCP while it starts.
    private sealed class PluginContext(PluginManifest manifest, Version hostVersion, IPluginLogger logger, PluginSettings settings, string dataDirectory) : IPluginContext
    {
        private readonly List<IPluginContribution> _registered = [];
        private bool _sealed;

        public PluginManifest Manifest { get; } = manifest;
        public Version HostVersion { get; } = hostVersion;
        public IPluginLogger Logger { get; } = logger;
        public IPluginSettings Settings { get; } = settings;

        public string DataDirectory
        {
            get
            {
                Directory.CreateDirectory(dataDirectory);
                return dataDirectory;
            }
        }

        public IReadOnlyList<IPluginContribution> Registered => _registered;

        public void Register(IPluginContribution contribution)
        {
            ArgumentNullException.ThrowIfNull(contribution);
            if (_sealed)
                throw new InvalidOperationException("Contributions are registered while the plugin initializes.");
            if (contribution is not (ICalculationFunctionProvider or IUnitProvider or IWorksheetComponentProvider or IWorksheetGeneratorProvider or ICommandProvider or ITemplateProvider or IPluginSettingsProvider))
                throw new InvalidOperationException($"{contribution.GetType().Name} implements no contribution interface OCP knows.");
            // Settings first, so the plugin can read them while it starts.
            if (contribution is IPluginSettingsProvider provider)
                settings.Declare(provider.GetSettings());
            _registered.Add(contribution);
        }

        public void Seal() => _sealed = true;
    }
}
