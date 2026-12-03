# document spec
Source: `src/Lumikeep.Core/Document/Document.cs` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
Immutable document model. `Layer` (pixels, opacity, visibility, mask, kind, text params), `DocumentState` (size, layers bottom→top, active layer, subject mask, name) and `ImageDocument` (current state + linear snapshot history, max 40). Snapshots share raster buffers. `DescribeForAi()` is the only document view the AI receives.

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `ImageDocument.FromImage(raster, name)` | `Document.cs:99` | new document with protected `Original` layer |
| `Commit(label, next)` | `Document.cs:112` | every undoable edit |
| `SetTransient(next)` | `Document.cs:122` | selection/rollback without history |
| `Undo()` / `Redo()` | `Document.cs:128` / `:139` | history |
| `Restore(label, checkpoint)` | `Document.cs:150` | reject an AI turn as a new undoable step |
| `DocumentState.DescribeForAi()` | `Document.cs:47` | AI-visible metadata JSON |
| `ReplaceLayer`, `Find`, `ActiveLayer`, `Original` | `Document.cs:40`, `:37` | controller helpers |
| `Ids.New(prefix)` | `Document.cs:162` | layer/doc ids |

## 3. Data Flows
- Edit: `EditorController.* -> ImageDocument.Commit -> Bump -> Changed event -> EditorController.DocumentChanged -> EditorPage.OnDocumentChanged`
- Undo: `EditorController.DispatchAsync("undo") -> ImageDocument.Undo -> Bump`
- Reject AI: `EditorController.RejectReview -> ImageDocument.Restore -> Commit`
- AI context: `AssistantService.BuildContextAsync -> DocumentState.DescribeForAi`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `FromImage` | create document | `Raster, string name` |
| `Commit` | push undo, clear redo, revision++ | `string label, DocumentState next` |
| `Undo` / `Redo` | move through history; false when empty | — |
| `Restore` | checkpoint as new step | `string label, DocumentState` |
| `DescribeForAi` | text-only metadata | — |

## 5. Edge Cases
- History cap 40 drops the oldest snapshot (`MaxHistory`).
- New commit after undo clears redo.
- Active layer removed → `ActiveLayer` falls back to the top layer.
- `DescribeForAi` lists layers top-first and never includes pixels, file names or the photo's name; text layers expose at most 40 chars of their text.
- `Revision` increments on every change, including transient ones, so the canvas always re-renders.
- `Layer.WorkingCopyOf` (`params["workingCopyOf"]`) marks the single "Edits" copy above the original.
- Undo/redo labels are not exposed (`UndoLabel`/`RedoLabel` removed as unused); the result message names the step instead.

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial document model | all |
| 2026-12-04 | no-vcs | Unused `UndoLabel`/`RedoLabel` removed | `ImageDocument` |
