# Plugin API versioning

The plugin API (`OCP.Plugin.Abstractions`, and the parts of `OCP.Core` it uses: `Quantity`,
`Dimension`, `Dimensions`, `UnitCatalog`, `UnitFormatter`) has its own version,
`PluginApi.Version`, independent of OCP's version. It is **1.5**.

| Version | Adds |
|---|---|
| 1.0 | Functions, units, components, templates, commands, settings |
| 1.1 | Calculation sections: `IWorksheetGeneratorProvider`, `TemplateSection`, `ICommandContext.InsertSection` |
| 1.2 | Drawn ribbon icons: `PluginCommand.Icon` (`PluginIcon`, `IconPath`, `IconStyle`) |
| 1.3 | A plugin's own ribbon tab: `PluginCommand.Tab` |
| 1.4 | Sketches in sections: `SheetSketch`, `SheetWriter.Sketch` |
| 1.5 | Charts and diagrams in sections: `SheetPlot`, `SheetWriter.Plot` |

A plugin declares `apiVersion` in its manifest. OCP loads it when the **major** versions are
equal and the plugin's **minor** is at most OCP's.

| Change | Version |
|---|---|
| Add a type, an interface, an optional member with a default, an enum value plugins only receive | minor + 1 |
| Remove or rename anything, change a signature or a meaning, add an abstract member to an interface plugins implement | major + 1 |
| Fix documentation, internal behaviour that keeps the contract | none |

Rules for maintainers:

1. Interfaces plugins implement (`IOcpPlugin`, the providers, `IWorksheetComponent`) never
   gain members within a major version; add a new interface instead (e.g.
   `IWorksheetComponent2 : IWorksheetComponent`) and detect it.
2. Records plugins construct gain only `init` properties with defaults.
3. A major version is accompanied by an adapter in the runtime for the previous major where
   practical, so plugins keep loading for one more release.
4. `PluginApi.Version` and the manifest schema change in the same commit as the API.
