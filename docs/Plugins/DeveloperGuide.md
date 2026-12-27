# Writing an OCP plugin

A plugin is a .NET 10 class library that references the **OCP plugin SDK** only — never OCP's
engine or application. This guide goes through the whole cycle with the template; the
example plugin in `plugins/Examples/OCP.Example.Geometry` is a complete reference (the
Structural Engineering plugin that ships with OCP is built the same way).

## 1. Create the project

```
dotnet new install OCP.Plugin.Templates
dotnet new ocp-plugin -n Contoso.Hvac --pluginId com.contoso.hvac --publisher "Contoso"
```

(From a checkout of this repository instead: `dotnet new install templates/PluginTemplate/content`.)

This makes `Contoso.Hvac.csproj`, `plugin.json` and `MyPlugin.cs` with a function, a
component and a setting. Edit `plugin.json` (see [Manifest.md](Manifest.md)).

## 2. Reference the SDK

The template references the [`OCP.Plugin.SDK`](https://www.nuget.org/packages/OCP.Plugin.SDK)
NuGet package, at the version of the OCP release it came with, with `ExcludeAssets="runtime"`:
the plugin compiles against the SDK, and OCP provides it at run time. The SDK, the plugin API
(`OCP.Plugin.Abstractions`) and `OCP.Core` are published at each OCP release, with OCP's
version. A plugin built against a newer SDK than a user's OCP may use API that OCP does not
have yet: reference the oldest SDK whose API the plugin needs, and set `apiVersion` in
`plugin.json` to match ([ApiVersioning.md](ApiVersioning.md)).

To build against a local checkout of OCP's source instead:

```
dotnet build -p:OcpSource=C:\src\ocp-core
```

The SDK gives you `OCP.Plugin.Abstractions` (the contracts), `OCP.Core` (units, quantities,
dimensions), and helpers: `OcpPlugin` (entry point base), `Arguments` (checked function
arguments), `Functions.Create`, `Parameters` (component parameters), `ReportWriter`
(calculation reports and results), `Si` (units ⇄ SI), and `Testing.TestInput` /
`Testing.TestSettings` for unit tests.

## 3. Implement

```csharp
public sealed class HvacPlugin : OcpPlugin
{
    protected override void OnInitialize(IPluginContext context)
    {
        context.Register(new HvacSettings());   // settings first: the others may read them
        context.Register(new DuctFunctions());
        context.Register(new DuctSections());   // IWorksheetGeneratorProvider: calculations written as OCP content
    }
}
```

Rules that keep plugins reliable:

- **Work in SI.** Arguments and parameters arrive in SI base units (m, N, Pa…). Use
  `Si.Of(355, "MPa")` / `Si.In(q, "kN*m")` to convert.
- **Check, never assume.** `Arguments.Positive(0, "b", ArgumentKind.Length)` reports
  "b must be a length (e.g. mm), but is in kN" against the right argument. Components get
  parameters already checked against their declared dimension and options.
- **Be stateless and pure.** OCP calls a function or component whenever an input changes,
  possibly on a background thread, and restarts plugins when the set changes.
- **Never throw for bad input.** Return `FunctionResult.Fail(...)` or
  `ComponentResult.Failure(...)`. Exceptions are caught and logged, but tell the user less.
- **Cite your sources.** Every step and check in a `ReportWriter` takes a clause; every
  value a source. A report should let an engineer check the calculation by hand.
- **Never change ids.** The plugin id, component type ids, parameter keys and option values
  are saved in worksheets. Raise the component's `Version` when parameters change meaning.
- **Use the invariant culture** for any text you format; OCP runs components under it.
- **Write calculations as sections.** A generator returns a `GeneratedSection` built with
  `SheetWriter`; OCP writes it as native formulas, text, drawings and tables that the user
  can read, fold, continue from and print. Use natural names (`M_{c,Rd}`, `\bar{\lambda}_{LT}`)
  and give each formula its clause as a note. See [ApiReference.md](ApiReference.md).
- Drawings are SVG strings (`SheetImage`, `ComponentVisual`), ≤ 1 MB. OCP shows them as images, so
  scripts and external references in them never run or load.

## 4. Build and package

`dotnet build` writes `bin\packages\<Name>-<Version>.ocpplugin` (the SDK's
`OCP.Plugin.SDK.targets`): your output folder minus OCP's shared assemblies, zipped. Set
`-p:OcpPackPlugin=false` to skip it.

A package is a ZIP with `plugin.json` at its root. OCP refuses packages over 200 MB, over
5,000 files, over 500 MB unpacked, with paths that leave the plugin's folder, or without a
valid manifest and its entry assembly.

## 5. Install

**Plugins › Plugin Manager › Install from file…** shows the manifest, the declared
permissions and a warning that plugins run with the user's rights, then installs to
`%LocalAppData%\OCP\plugins\installed\<id>` (replacing an earlier installed version) and
starts it. Uninstall from the same window. Plugins shipped with OCP can be disabled only.

## 6. Test

Test the calculations directly — they are ordinary .NET code — and, through
`OCP.Plugin.Runtime`, test them as OCP runs them:

```csharp
var input = TestInput.For(component.Descriptor, new HvacSettings(), ("flow", Si.Of(2, "m^3/s")));
var result = component.Calculate(input, CancellationToken.None);
Assert.Equal(ComponentStatus.Passed, result.Status);
Assert.Null(PluginManager.ComponentProblem(component.Descriptor));   // OCP would accept it

var library = FunctionAdapter.ToLibrary(new DuctFunctions().GetFunctions());
var value = ExpressionEngine.Evaluate("A_duct(300 mm, 200 mm)", library: library);
```

`plugins/Examples/OCP.Example.Geometry.Tests` tests a function and a component directly.

## 7. Debug

Plugins are loaded from memory with their `.pdb`, so breakpoints work. Either install the
Debug build's package, or copy the build output folder (with `plugin.json`) into
`<OCP folder>\plugins\<id>\`, then start `OpenCalculationPlatform.exe` under your debugger
(Visual Studio: *Debug › Attach to Process*, or a launch profile with OCP as the
executable). The **Plugin Manager** shows why a plugin did not start, and its log; the full
log is `%LocalAppData%\OCP\plugins\logs\plugins.log`, one JSON object per line.

## 8. Publish

Distribute the `.ocpplugin` file (a website, a release on your repository). There is no
online plugin repository yet; the runtime is ready for one (packages, manifests, versions,
editions and a load policy are all in place), see [../Architecture/OpenCore.md](../Architecture/OpenCore.md).
Sign your assemblies and publish a checksum of the package so users can check what they
install.
