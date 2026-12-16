# OCP plugins

Open Calculation Platform's core provides the calculation infrastructure — the worksheet,
the expression engine, units and dimensional analysis, solvers, reports, Mathcad
interoperability. **Everything domain-specific comes from plugins.** Structural engineering
is the first official plugin and the reference for how plugins are written.

| Document | For |
|---|---|
| [DeveloperGuide.md](DeveloperGuide.md) | Writing, building, testing, packaging, installing, debugging and publishing a plugin |
| [ApiReference.md](ApiReference.md) | The plugin API 1.0: every contract and what OCP does with it |
| [Manifest.md](Manifest.md) and [plugin-manifest.schema.json](plugin-manifest.schema.json) | `plugin.json` |
| [ApiVersioning.md](ApiVersioning.md) | How the API evolves without breaking plugins |
| [Security.md](Security.md) | What a plugin can do, what OCP checks, and the out-of-process design for untrusted plugins |

## What a plugin can contribute (API 1.0)

| Contribution | Interface | Where it appears |
|---|---|---|
| Worksheet functions | `ICalculationFunctionProvider` | Formulas, the Functions panel, and the plugin's Library on the Plugins tab |
| Units | `IUnitProvider` | After numbers in formulas |
| Worksheet components (calculation blocks with a report and drawings) | `IWorksheetComponentProvider` | Inserted from the Plugins tab; saved in worksheets; in Word and PDF reports |
| Templates (text, formulas and components) | `ITemplateProvider` | Inserted from the Plugins tab |
| Ribbon commands | `ICommandProvider` | The plugin's own tab (`PluginCommand.Tab`, e.g. Structure) or the Plugins tab |
| Settings | `IPluginSettingsProvider` | Plugin Manager |

Material and section databases, visualisations and reports are delivered through these:
a database is plugin code used by its functions and components (as the Structural plugin's
steel grades and section catalogue are); drawings are SVG returned with a component result;
reports are the `CalculationReport` a component returns.

## Where plugins live

| | Folder |
|---|---|
| Shipped with OCP (can be disabled, not uninstalled) | `<OCP folder>\plugins\<id>\` |
| Installed by the user | `%LocalAppData%\OCP\plugins\installed\<id>\` |
| Enabled/disabled state | `%LocalAppData%\OCP\plugins\plugins.json` |
| Settings | `%LocalAppData%\OCP\plugins\settings\<id>.json` |
| Each plugin's own data | `%LocalAppData%\OCP\plugins\data\<id>\` |
| Log (JSON lines) | `%LocalAppData%\OCP\plugins\logs\plugins.log` |

## Lifecycle

1. **Discovery**: every folder with a `plugin.json`, shipped first, then installed. Of two
   copies with the same id, the later version is used (a tie: the shipped one).
2. **Validation**: the manifest against every rule of the schema.
3. **Compatibility**: API major equal to OCP's, minor at most OCP's.
4. **Policy**: `IPluginLoadPolicy` may refuse (the hook for licensing; OCP allows all).
5. **Dependencies**: present, enabled, of an accepted version, and started first; cycles are reported.
6. **Loading** into the plugin's own collectible `AssemblyLoadContext`, then
   `InitializeAsync` with a 30-second timeout. Contributions that clash with OCP or another
   plugin are refused and reported; the plugin still runs.
7. **Shutdown** in reverse order (`ShutdownAsync`), then the load context is unloaded.

Enabling, disabling, installing or uninstalling restarts the set of plugins, so dependency
order always holds; open worksheets then recalculate with the plugins as they are.
