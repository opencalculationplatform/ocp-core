# OCP plugin template

A `dotnet new` template for an Open Calculation Platform plugin: an entry point, a function, a
worksheet component and a setting.

```
dotnet new install OCP.Plugin.Templates          # or, from a checkout: templates/PluginTemplate/content
dotnet new ocp-plugin -n Contoso.Hvac --pluginId com.contoso.hvac --publisher "Contoso"
cd Contoso.Hvac
dotnet build                                   # with the OCP.Plugin.SDK NuGet package
dotnet build -p:OcpSource=C:\path\to\ocp-core  # or against a local checkout of OCP core
```

Each build writes `bin\packages\<Name>-<Version>.ocpplugin`; install it from OCP's
**Plugins › Plugin Manager › Install from file…**.

See [docs/Plugins/DeveloperGuide.md](../../docs/Plugins/DeveloperGuide.md).
