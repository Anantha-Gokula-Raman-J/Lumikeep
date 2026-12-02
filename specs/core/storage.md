# storage spec
Source: `src/Lumikeep.Core/Storage/ProjectStore.cs` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
Versioned, app-private project storage (format `lumikeep-project` v1). No pixels in JSON, no cloud backup (Android backup is disabled in the manifest). Layout under `FileSystem.AppDataDirectory/projects`: `index.json`, `<id>/project.json`, `<id>/layers/*.png`, `<id>/masks/*.png` (+ `_subject.png`), `<id>/thumb.jpg` (≤ 360 px). Saves are atomic (tmp → swap). Depends on `engine`, `document`.

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `SaveAsync(doc)` | `ProjectStore.cs:32` | Save button, leaving the editor, app sleep |
| `LoadAsync(id)` | `ProjectStore.cs:83` | open a recent project |
| `RecentAsync()` | `ProjectStore.cs:125` | Home recent strip |
| `DeleteAsync(id)` | `ProjectStore.cs:132` | Home delete (after confirmation) |
| `ThumbnailPath(id)` | `ProjectStore.cs:30` | Home thumbnails |

## 3. Data Flows
- Save: `EditorPage.SaveProjectAsync | GoBackAsync | App.OnSleep -> ProjectStore.SaveAsync -> Codec.Encode (layers, masks, thumb) -> write <id>.tmp -> move <id> to <id>.old -> move tmp -> UpdateIndexAsync`
- Load: `HomePage.OnOpenProject -> ProjectStore.LoadAsync -> (recover .old) -> format/version check -> Codec.Decode layers/masks -> new ImageDocument(state, id)`
- Recent: `HomePage.RefreshRecentAsync -> RecentAsync -> ReadIndexAsync`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `SaveAsync` | atomic save, returns summary | `ImageDocument` |
| `LoadAsync` | rebuild document | `string id` |
| `RecentAsync` | list summaries newest first | — |
| `DeleteAsync` | remove folders + index entry | `string id` |

## 5. Edge Cases
- Interrupted save (crash between renames) → `.old` restored on load (test `Interrupted_save_is_recovered_and_corrupt_projects_are_reported`).
- Corrupt JSON / foreign format / newer version → `ProjectFormatException` with a readable message.
- `project.json` stays small (< 4 KB in tests): pixel data only in PNGs.
- Saves are serialised with a semaphore; index capped at 100 entries.
- Load decodes at full size (`maxSide = int.MaxValue`) so saved resolution is kept.

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial project store | all |
