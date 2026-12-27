# OCP plugin SDK

Packages for writing plugins for [Open Calculation Platform](https://opencalculationplatform.github.io/)
(OCP), the free engineering calculation app for Windows and Android. A plugin adds worksheet
functions with units, components with their own forms and reports, calculation sections and
ribbon commands.

| Package | What it is | Licence |
|---|---|---|
| `OCP.Plugin.SDK` | What a plugin references: the plugin API, helpers, and build targets that package the plugin as an `.ocpplugin` file | MIT |
| `OCP.Plugin.Abstractions` | The plugin API: the contracts between OCP and its plugins | MIT |
| `OCP.Core` | Units, quantities and dimensions, which the plugin API uses | MPL-2.0 |
| `OCP.Plugin.Templates` | `dotnet new ocp-plugin`: a plugin project with a function, a component and a setting | MIT |

```
dotnet new install OCP.Plugin.Templates
dotnet new ocp-plugin -n Contoso.Hvac --pluginId com.contoso.hvac --publisher "Contoso"
cd Contoso.Hvac
dotnet build
```

The build writes `bin/packages/<Name>-<Version>.ocpplugin`; install it in OCP with
**Plugins › Plugin Manager › Install from file…**. OCP provides the SDK at run time, so a plugin
references it with `ExcludeAssets="runtime"` (the template does).

Guide: [writing an OCP plugin](https://github.com/opencalculationplatform/ocp-core/blob/main/docs/Plugins/DeveloperGuide.md).
Source: [OCP core on GitHub](https://github.com/opencalculationplatform/ocp-core).
