# Open-core readiness

OCP's core — the calculation engine, the document format, the plugin API, the SDK and the
runtime — is open and has no dependency on anything commercial. It is published at
https://github.com/opencalculationplatform/ocp-core, updated at each release: the engine, the
document model and the runtime under MPL-2.0, the plugin API, the SDK and the example plugin
under MIT. The app (Windows, Android), Mathcad interop, Word export and the Structural
Engineering plugin are not part of it. Commercial offerings would
be built **beside** it, through extension points that exist today. None of them is
implemented; there is no payment, account or cloud code in OCP.

| Future offering | Extension point already in place |
|---|---|
| Premium and enterprise plugins | `edition` in the manifest (`community`, `premium`, `enterprise`); `IPluginLoadPolicy` decides per manifest whether a plugin may load (OCP's default allows all); refused plugins show as "Not licensed" with the reason |
| Licence management | A licensing module implements `IPluginLoadPolicy` (and could add a settings page); it is passed in `PluginManagerOptions.Policy` |
| A community or commercial plugin repository | `.ocpplugin` packages, validated manifests, semantic versions and ranges, install/upgrade/uninstall in `PluginManager`; a repository client only has to download a package and call `InstallAsync` |
| Cloud synchronisation and collaboration | The document format is an open, documented ZIP+JSON format (docs/FILE-FORMAT.md) with deterministic `worksheet.json` (suitable for diffing and merging); the engine runs without UI, so it can run as a service |
| Professional support | Structured JSON-lines plugin log with per-plugin sources; About page with version and commit |

Principles:

1. The engine, the file format and the plugin API stay open; a worksheet never needs a paid
   component to open, and a component whose plugin is missing keeps its data.
2. Commercial plugins use the same public API as community ones.
3. Entitlement checks live outside the engine (in the load policy), so calculations are
   never altered by licensing.
