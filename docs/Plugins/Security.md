# Plugin security

## What is true today

**A plugin runs inside OCP's process with the user's rights. It is not sandboxed.** .NET has
no in-process sandbox (Code Access Security does not exist in .NET Core and later), and an
`AssemblyLoadContext` isolates *dependencies*, not *permissions*. A plugin can read and
write the user's files, use the network and start programs, whatever its manifest declares.

What OCP does:

| Measure | Protects against |
|---|---|
| Only plugins shipped with OCP or installed explicitly by the user load | Drive-by loading |
| The install dialog shows the publisher, the declared permissions and says plainly that plugins run with the user's rights | Uninformed installs |
| Packages are read defensively: size, file count and unpacked size limits, paths that leave the folder refused, headers that lie about sizes stopped | Malformed or malicious archives (zip slip, zip bombs) |
| Manifests are validated against strict rules | Malformed manifests reaching the loader |
| Each plugin has its own collectible load context; OCP's contract assemblies are shared | Version conflicts between plugins; lets disabled plugins unload |
| Calls into plugins are guarded: exceptions become errors; startup and shutdown time out after 30 s | One faulty plugin breaking OCP or the worksheet |
| Drawings from plugins are shown only as `<img>` of SVG data; every other text is inserted as text | Script injection into the worksheet page |
| Plugin functions and units cannot replace OCP's built-ins or another plugin's | Silent redefinition of calculations |
| Worksheets store component data, never code | Worksheets carrying plugins |

Declared **permissions are informative only**. They let the user judge a plugin before
installing it; they are not enforced.

## Design for untrusted plugins (not implemented)

For plugins from a future public repository, the runtime is designed to host a plugin in a
separate, restricted process:

```
OpenCalculationPlatform.exe ──named pipe (JSON-RPC 2.0)──► OCP.PluginHost.exe  (one per untrusted plugin)
                                        • runs in a Windows AppContainer / low-integrity token
                                        • file system: its data folder only
                                        • network: only with the "network" permission (AppContainer capability)
                                        • memory and CPU limits through a job object
```

- **Contracts stay the same.** The plugin is written against API 1.0; the host process loads
  it as today. Only data crosses the boundary: function calls (`name`, SI arguments → result),
  component calculations (`ComponentInput` → `ComponentResult`), descriptors, templates and
  settings — all plain records that serialise to JSON.
- **In OCP**, a `RemotePluginProxy` implements the provider interfaces by sending requests
  over the pipe, with per-call timeouts and cancellation; a crash of the host process marks
  the plugin Failed and leaves OCP running.
- **Commands** (`ICommandContext`) become messages the host sends back, checked by OCP.
- **Trust levels** in the local registry decide in-process (trusted: shipped, signed by a
  trusted publisher, or chosen by the user) versus out-of-process.

The current runtime keeps everything this needs in one place (`PluginManager.LoadAsync`,
`PluginComponentHost`, `FunctionAdapter`), so the proxy can replace in-process loading per
plugin without touching the engine or the worksheet.
