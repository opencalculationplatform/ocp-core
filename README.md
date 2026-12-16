# OCP core

The open core of [Open Calculation Platform](https://opencalculationplatform.github.io/) (OCP):
the calculation engine behind OCP's engineering worksheets, its document model and file
format, and the plugin API, runtime and SDK.

A worksheet defines values with units, combines them in formulas and shows the results; change
a value and everything that depends on it calculates again. This repository is that part of
OCP, without any user interface: it reads and writes worksheets, parses and evaluates their
formulas, and loads plugins that add functions, components and templates.

The OCP app (Windows and Android) is a free download from the
[releases](https://github.com/opencalculationplatform/ocp/releases); its user interface is not
in this repository.

## What is here

| Folder | What it is | Licence |
|---|---|---|
| `src/OCP.Core` | Documents, regions, units and dimensions, number formatting, the `.ocp` file format | MPL-2.0 |
| `src/OCP.Engine` | Parsing, evaluation (units, vectors and matrices, complex numbers, programs, solve blocks), the dependency graph, reports | MPL-2.0 |
| `src/OCP.Plugin.Runtime` | Finding, checking, loading and installing plugins | MPL-2.0 |
| `src/OCP.Plugin.Abstractions` | The plugin API | MIT |
| `src/OCP.Plugin.SDK` | Helpers and build targets for writing plugins | MIT |
| `plugins/Examples` | An example plugin with its tests | MIT |
| `tests` | The tests of all of the above | MPL-2.0 |
| `docs` | The [file format](docs/FILE-FORMAT.md) and the [plugin documentation](docs/Plugins/README.md) | |

## Build and test

With the .NET SDK named in `global.json`:

```
dotnet build OCP.Core.slnx
dotnet test OCP.Core.slnx
```

The engine has no dependencies beyond .NET.

## Licences

- The engine, the document model and the plugin runtime are under the
  [Mozilla Public License 2.0](LICENSE). You may use them in any program, open or closed;
  changes to these files themselves are shared under the same licence.
- The plugin API, the SDK and the example plugin are under the [MIT licence](LICENSE-MIT), so
  a plugin may use any licence its author chooses, commercial ones included.

## How this repository is updated

OCP is developed in a private repository together with its app. At each OCP release, the open
code is copied here as one commit, named after the release, and tagged with its version
(`v0.9.11` is the core of OCP 0.9.11).

Issues and pull requests are welcome. A pull request accepted here is brought into OCP's own
repository, keeping its author's name, and comes back with the next release. See
[CONTRIBUTING.md](CONTRIBUTING.md).

Mathcad is a trademark of PTC Inc. OCP is independent of PTC; code comments mention Mathcad
where OCP behaves the same way, for worksheets opened from Mathcad Prime files.
