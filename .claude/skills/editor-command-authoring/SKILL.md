---
name: editor-command-authoring
description: How to add or change a Lumikeep editor command (tool) so the AI, the manual UI, validation, the offline planner, tests and specs stay in sync. Use whenever a tool in ToolCatalog is added, renamed, or its parameters change.
---
# Adding an editor command

0. **Read the spec first** - `specs/core/commands.md` (Entry Points, Data Flows, Edge Cases). Open source only for the methods it names.

One command has three callers: the AI (as a function tool), the manual UI, and the offline planner. They must share one definition, or the AI will call tools the editor rejects.

1. **Catalog** - `src/Lumikeep.Core/Commands/ToolCatalog.cs`: add a `ToolDefinition` with typed params (`NumberParam` with min/max, `EnumParam`, `TargetParam`, `StringParam`, `BoolParam`). Mark `Destructive` if it removes user content (the AI then needs confirmation).
2. **Validation** - cross-field rules go in `CommandRegistry.CrossValidate`. Unknown params, wrong types and out-of-range values are rejected automatically.
3. **Execution** - `EditorController.DispatchAsync`: pixel edits go through `PixelEditAsync` so the original is preserved (working copy) and the step is one undo entry.
4. **Offline planner** - add a keyword rule in `OfflinePlanner.Plan` if a plain phrase maps to it.
5. **UI** - expose it in the matching tool panel with the same args.
6. **Tests** - a registry validation test and a controller test in `tests/Lumikeep.Core.Tests`.
7. **Specs** - update the owning spec's APIs, Entry Points and Data Flows, and append a History row.
