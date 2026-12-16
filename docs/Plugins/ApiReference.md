# Plugin API 1.5 reference

Namespace `OCP.Plugin.Abstractions` (assembly `OCP.Plugin.Abstractions`, depends on
`OCP.Core` only). Every type and member carries XML documentation; IntelliSense shows it.
This page is the map.

## Entry and context

| Type | Purpose |
|---|---|
| `PluginApi` | `Version` (1.5) and `Supports(Version)` |
| `IOcpPlugin` | `InitializeAsync(IPluginContext, CancellationToken)`, `ShutdownAsync(CancellationToken)` |
| `IPluginContext` | `Manifest`, `HostVersion`, `Logger`, `Settings`, `DataDirectory`, `Register(IPluginContribution)` (during initialization only) |
| `IPluginContribution` | Marker for everything registered |
| `PluginManifest`, `PluginPublisher`, `PluginEntryPoint`, `PluginDependency` | The validated manifest |
| `PluginPermissions`, `PluginEditions` | Known values |
| `IPluginLogger`, `PluginLogLevel`, `PluginLoggerExtensions` | Structured log: message templates with `{Named}` holes |

## Contributions

| Interface | Provides | Notes |
|---|---|---|
| `ICalculationFunctionProvider` | `CalculationFunction(Name, Min, Max, Signature, Description, Category, Invoke)` returning `FunctionResult` (`Ok`, `Fail(error, argumentIndex, kind)`) | A name OCP or another plugin already has is refused |
| `IUnitProvider` | `UnitDefinition(Symbol, Scale, Dimension, Description)` | Existing symbols are refused; offsets are not allowed |
| `IWorksheetGeneratorProvider` (1.1) | `IWorksheetGenerator` with `Descriptor` and `Generate(GeneratorInput, CancellationToken)` | Writes a calculation section; see below. The preferred way to add a calculation |
| `IWorksheetComponentProvider` | `IWorksheetComponent` with `Descriptor` and `Calculate(ComponentInput, CancellationToken)` | See below |
| `ITemplateProvider` | `WorksheetTemplate` of `TemplateText`, `TemplateFormula` (LaTeX), `TemplateSection` (1.1), `TemplateComponent` | Inserted at the insertion point as one undo step |
| `ICommandProvider` | `PluginCommand(Id, Label, Description, Group, Execute)` with optional `Glyph` or (1.2) `Icon`, and (1.3) `Tab` | `Execute` gets an `ICommandContext`: `InsertSection` (1.1), `InsertComponent`, `InsertTemplate`, `ShowMessage` |
| `IPluginSettingsProvider` | `PluginSettingDefinition(Key, Label, Description, Kind, Default)` with `Options`, `Minimum`, `Maximum` | Read with `IPluginSettings.Get`, `GetNumber`, `GetFlag`, `IsChanged` |

## Calculation sections (1.1)

A generator writes its calculation into the worksheet as ordinary OCP content: one section
holding input formulas, headings, text, formulas, SVG drawings, tables and nested sections.
OCP calculates everything it writes itself; the plugin only decides what to write.

- `GeneratorDescriptor(TypeId, Version, DisplayName, Description, Category, Inputs)` with
  `Standards`.
- `GeneratorInputDefinition(Key, Name, Label, Kind, DefaultLatex)` with `Dimension`,
  `Options`, `Description`. `Name` is the formula name in LaTeX (`L_{LT}`, `M_{c,Rd}`);
  OCP writes the input as `Name\coloneq DefaultLatex` with the label beside it. Kinds:
  `Quantity`, `Number`, `Text` (a quoted value, one of `Options` when given). The user edits
  the formula like any other; it may use any name defined above.
- `GeneratorInput`: `Quantities` (SI), `Texts`, `Settings`; helpers `Si(key)`, `Text(key)`.
- `GeneratedSection(Title, Items)` with `Errors`; `GeneratedSection.Failure(title, errors)`
  shows the errors in the section instead of a calculation.
- Items: `SheetHeading`, `SheetText` (`Emphasis`), `SheetFormula(Latex)` with `Note` (the
  clause or source printed beside it), `SheetImage(Title, Svg)`, (1.4) `SheetSketch(Sketch, Width, Height)`,
  (1.5) `SheetPlot(Plot)` (an OCP chart or diagram of formulas, e.g. a moment diagram of `M(x)`)
  (an OCP sketch whose geometry and texts are formulas of the inputs, see the file format), `SheetTable(Cells, Header)`,
  `SheetGroup(Title, Items)` with `Collapsed` (a nested section the user can fold).

Write formulas as an engineer would: `M_{c,Rd}\coloneq\frac{W_{pl,y}\cdot f_y}{\gamma_{M0}}=\mathrm{kN\cdot m}`.
Subscripts may hold commas and accents (`\bar{\lambda}_{LT}`); every name defined is
usable below the section. OCP lays the items out, moves an item that would cross the
bottom of a page onto the next one, and rewrites the section (keeping the user's own
regions and the inputs) whenever an input value, the plugin's settings or the plugin version
changes. Without the plugin the section stays ordinary, calculable content.

`SheetWriter` (SDK) builds a section fluently: `Heading`, `Text`, `Given(name, value,
source)`, `Calc(name, expression, unit, note)`, `Formula`, `Check(name, action, resistance,
clause)` (defines a utilisation `U_{…}`), `CheckExpression`, `Image`, `Table`, `Group`, and
`Build(title, verdict)`, which adds `U_{max}` and an OK/NOT OK verdict. `Number`,
`Quantity` and `UnitLatex` format values invariantly.

## Ribbon tabs (1.3)

`PluginCommand.Tab` names the ribbon tab the command's group goes on, e.g. `"Structure"`. OCP
makes the tab just before the Plugins tab, shared by every plugin naming it, and puts the
plugin's library (its functions) there too. A name of one of OCP's own tabs, an empty name or
one longer than `PluginCommand.MaxTabLength` (24) puts the command on the Plugins tab, which
OCP hides while it holds nothing. The Plugin Manager is in the File menu.

## Ribbon icons (1.2)

`PluginCommand.Icon` is a `PluginIcon`: 1 to 32 `IconPath(Data, Style)` on a 32 × 32 grid, the
data being SVG / WPF path data (`M`, `L`, `H`, `V`, `C`, `Q`, `S`, `T`, `A`, `Z` and numbers, at
most 4000 characters). OCP draws it at 32 and 16 pixels in its own colours: `Line` (ink),
`Shape` (light fill, ink outline), `Solid` (ink), `Accent` and `AccentSolid` (the accent: loads,
diagrams, what the command is about). Nothing else in it is read, so an icon cannot carry
markup or links; one that does not validate is replaced by the command's glyph.

## Components

- `ComponentDescriptor(TypeId, Version, DisplayName, Description, Category, Parameters)`,
  with `DefaultName` and `Standards`.
- `ComponentParameter(Key, Label, Group, Kind, DefaultValue)` with `Symbol`, `Dimension`,
  `Options`, `Description`. Kinds: `Quantity` (an expression with that dimension),
  `Number` (dimensionless expression), `Choice`, `Flag`. Expressions may use any name defined
  above the component on the worksheet.
- `ComponentInput`: `Quantities` (SI), `Choices`, `Settings`; helpers `Si(key)`,
  `Choice(key)`, `Flag(key)`.
- `ComponentResult(Status, Summary, Report)` with `Utilization`, `Value` (what the
  component's name defines; default: the utilisation), `Visuals`, `Errors`;
  `ComponentResult.Failure(title, errors)`.
- `ComponentStatus`: `Passed`, `Failed`, `Calculated`, `Error`.

## Reports

`CalculationReport(Title, Sections)` with `Standards`, `Assumptions`, `Warnings`,
`Limitations`. A `ReportSection` holds `ReportParagraph`, `ReportValue` (given values with
their source), `ReportStep` (calculated values with formula, optional substitution and
clause) and `ReportCheck` (action, resistance, utilisation, clause; `Passed` when ≤ 1).
Values are `ReportQuantity(Quantity, Unit)`; OCP formats them to four significant digits in
the unit given. `ReportWriter` (SDK) builds all of this fluently and produces the
`ComponentResult` with its status and governing check.

## What OCP guarantees

- Components are recalculated only when an input they read (an expression's names), a
  choice, the plugin's settings or the plugin itself changed.
- Parameters are checked against their dimension, options and flags before `Calculate`.
- Exceptions from plugin code never take a worksheet down: they become errors and log entries.
- Data saved in worksheets by a component is preserved verbatim when the plugin is absent.
