# Contributing to OCP core

Thank you for helping. Issues (a wrong result, a unit that is missing, a crash) and pull
requests are both welcome.

- **A wrong result or a crash:** please include the formula or a small worksheet (`.ocp`)
  that shows it, what OCP gave, and what you expected.
- **A pull request:** keep it to one change, with a test in `tests/` that fails without it.
  `dotnet test OCP.Core.slnx` must pass.
- **Licence:** what you contribute is under the licence of the files you change: MPL-2.0 for
  the engine, the document model and the runtime, MIT for the plugin API, the SDK and the
  example plugin.

This repository is a copy of the open part of OCP, updated at each release. A pull request
accepted here is applied to OCP's own repository with you as its author, and appears here
again with the next release.
