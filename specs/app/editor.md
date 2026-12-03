# editor spec
Source: `src/Lumikeep.App/Pages/EditorPage.cs`, `EditorPage.Panels.cs`, `LayersPanel.cs`, `Controls/PhotoCanvas.cs` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
The editing workspace, built in C#. **Phone (< 900 px):** top bar, canvas with floating pill (zoom out, fit, zoom in, compare), sliding tool panel (36 % of height, 50 % for AI), 7-item dock. **Desktop:** top bar, tool rail (5 categories) + 320 px panel, canvas, 400 px right column with Layers (2/5) and AI chat (3/5). Every control calls the same validated commands as the AI.

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `EditorPage()` | `EditorPage.cs:18` | builds chrome, panels, dock and rail once |
| `ApplyLayout` | `EditorPage.cs:200` | switch phone/desktop at 900 px, re-parent views |
| `ShowCategory` | `EditorPage.cs:290` | dock/rail selection (tap active on phone collapses) |
| `Run(name, args)` | `EditorPage.cs:391` | the only command call from UI; toast on failure |
| `RequestRender` | `EditorPage.cs:357` | coalesced composite render (≤ 1600 px phone, 2048 desktop) |
| `ExportAsync` / `SaveProjectAsync` | `EditorPage.cs:417` / `:405` | export sheet, project save |
| `SetSelectionMode` / `OnEraseSelectionAsync` | `EditorPage.cs:426` / `:433` | drag-a-box erase → `inpaint_region` |
| Panels: `AdjustPanel`, `ColorPanel`, `EffectsPanel`, `CropPanel`, `SmartPanel` | `EditorPage.Panels.cs:38`, `:54`, `:76`, `:118`, `:155` | manual tools |
| `RegionPicker` | `EditorPage.Panels.cs:23` | Whole photo / Subject only / Background only → `target` |
| `LayersPanel.Refresh` / `Row` / `BuildActiveTools` | `LayersPanel.cs:35` / `:47` / `:82` | layer list, opacity, duplicate, reorder, rename, delete |
| `PhotoCanvas.SetImage` / `SetCompareImage` / `OnPaintSurface` / `OnTouch` | `PhotoCanvas.cs:38` / `:46` / `:67` / `:120` | draw, checkerboard, zoom/pan, wheel zoom, double-tap fit, selection rectangle |

## 3. Data Flows
- Slider: `ValueSlider Apply -> EditorPage.Run -> EditorController.ExecuteAsync -> DocumentChanged -> OnDocumentChanged -> RefreshChrome + LayersPanel.Refresh + RequestRender -> RenderCompositeAsync -> PhotoCanvas.SetImage`
- Compare: `compare.Clicked -> ToggleCompare -> PhotoCanvas.ShowOriginal (original raster from SetCompareImage)`
- Erase: `Erase object… -> SetSelectionMode(true) -> PhotoCanvas.OnTouch (drag) -> SelectionCompleted(normalized rect) -> OnEraseSelectionAsync -> Run("inpaint_region")`
- Back: `GoBackAsync -> ProjectStore.SaveAsync (if changed) -> Shell.GoToAsync("..")`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `Run` | execute one command from UI | `string name, JsonObject? args` |
| `ShowCategory` | open a tool panel | `ToolCategory?` |
| `SetSelectionMode` | start/stop erase box | `bool` |
| `PhotoCanvas.SetImage` | show composite | `Raster?` |

## 5. Edge Cases
- A view can have one parent: `Detach` handles Layout/ContentView/Border/ScrollView parents when moving `_layers`/`_chat` between phone panel and desktop column (`EditorPage.cs:239`).
- Busy: undo/redo disabled and "Working on device…" pill shown; a second command fails with "busy" (not toasted).
- Render coalescing: `_dirty` loop draws the latest revision; old SKBitmaps disposed.
- Layers panel must refresh on appear (desktop showed an empty card before the first edit).
- Sliders reset to 0 after Apply so edits stack; zero-amount apply is ignored.
- WinUI duplicate back arrow hidden with `Shell.SetBackButtonBehavior(IsVisible=false)`.
- Picker `Title` only on Android (WinUI renders it as a duplicate header).
- Icons: a flat line (`M5 12 H19`) cannot scale with `Aspect=Uniform` (rendered as a dot) — use icons with 2-D bounds.
- Android back button closes the erase mode first, then saves and leaves.
- Layers panel hides Move up/down on the original photo (it stays at the bottom; the core rejects moving it).

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial editor | all |
| 2026-12-01 | no-vcs | Magnifier zoom icons, compare via Clicked, layers refresh on appear, WinUI back/picker fixes | `EditorPage` ctor, `OnAppearing`, `RegionPicker` |
| 2026-12-03 | no-vcs | AI tab first and selected by default; Smart tab uses the cut-out icon; selected tab tinted; top bar right padding; text entry in a bordered field | `EditorPage` ctor, `ToolCategory`, text panel |
| 2026-12-04 | no-vcs | Move chips hidden for the original layer | `LayersPanel.Refresh` |
