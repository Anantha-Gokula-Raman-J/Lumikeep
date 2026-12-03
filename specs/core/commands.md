# commands spec
Source: `src/Lumikeep.Core/Commands` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
The single definition of what the editor can do and the single path that runs it. `ToolCatalog` (39 tools) drives the AI function-tool JSON, the manual UI and validation. `CommandRegistry.Validate` rejects unknown tools/params, wrong types, out-of-range values, missing layers and cross-field violations. `EditorController.ExecuteAsync` is the only way to change a document: it validates, asks for confirmation on AI-issued destructive commands, runs pixel work off the UI thread, keeps the original layer untouched, commits one undo step and rolls back on failure. Depends on `engine`, `document`, `analysis`.

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `ToolCatalog.All` / `ByName` | `ToolCatalog.cs:14` | tool list (analysis, history, adjust, color, detail, transform, smart, text, layers, output) |
| `ToolDefinition.ToOpenAiTool()` | `ToolSchema.cs:155` | strict JSON schema (`additionalProperties:false`) for the AI |
| `Param.Validate` (Number/Enum/String/Bool/Target) | `ToolSchema.cs:13`, `:58`, `:78`, `:102`, `:127` | coercion + bounds |
| `CommandRegistry.Validate(name, raw, doc)` | `CommandRegistry.cs:28` | validation gate |
| `CommandRegistry.OpenAiTools()` | `CommandRegistry.cs:26` | tools for transports |
| `EditorController.ExecuteAsync(name, args, origin, ct)` | `EditorController.cs:116` | every manual and AI edit |
| `OpenBytesAsync` / `Attach` / `Close` | `EditorController.cs:62` / `:68` / `:77` | open documents |
| `BeginReview` / `AcceptReview` / `RejectReview` / `HasPendingReview` | `EditorController.cs:89`–`:99` | AI turn review |
| `RenderCompositeAsync(maxSide)` | `EditorController.cs:517` | canvas preview, analysis |
| `IEditorHost` | `EditorController.cs:26` | confirm dialog + save export (UI or test fake) |

## 3. Data Flows
- Manual/AI edit: `EditorPage.Run | AssistantService.SendAsync -> EditorController.ExecuteAsync -> CommandRegistry.Validate -> CrossValidate -> (Ai && Destructive) IEditorHost.ConfirmAsync -> DispatchAsync`
- Pixel op: `DispatchAsync -> PixelEditAsync -> PixelSource -> (subject/background) Ops.SegmentSubject -> Ops.<op> -> Ops.BlendMasked -> (original) InsertAbove working copy "Edits" -> ImageDocument.Commit`
- Geometry: `DispatchAsync -> GeometryAsync -> Ops.<transform> on every layer + masks + SubjectMask -> Commit`
- Background: `DispatchAsync -> CutoutAsync -> PixelSource -> Ops.SegmentSubject -> Ops.ApplyAlphaMask -> (blur) Ops.Inpaint + Ops.Blur | (color) Raster.Filled | (gradient) Ops.LinearGradient -> Commit`
- Style/Text: `DispatchAsync -> Ops.Stylize | Codec.RenderText -> InsertAbove -> Commit`
- Export: `DispatchAsync("export_image") -> Ops.Composite -> Codec.Encode -> IEditorHost.SaveExportAsync -> CommandResult{file: bare name}`
- Failure: `ExecuteAsync catch -> Rollback -> ImageDocument.SetTransient(before)`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `ExecuteAsync` | validate + run one command; never throws | `string name, JsonObject? args, CommandOrigin origin, CancellationToken ct` |
| `Validate` | validated args with defaults | `string name, JsonObject? raw, DocumentState? doc` |
| `RejectReview` | restore checkpoint as undoable step | — |
| `RenderCompositeAsync` | downscaled composite | `int maxSide` |
| `PixelEditAsync` (private) | original-preserving pixel edit | `label, target, Func<Raster,Raster> op, ct` |
| `CutoutAsync` (private) | remove/replace background | `ValidatedCommand? replace, ct` |

## 5. Edge Cases
- Busy → second command returns `fail("busy…")` and is not queued (`ExecuteAsync`, test `Busy_controller_refuses_a_second_command`).
- Any exception rolls back the exact prior state and returns a failed result; non-engine exceptions report only the type name.
- Models say `layer`/`layer_id`/`target` interchangeably → aliased (`Validate` alias loop).
- Numeric strings ("90", "30%") are coerced; NaN/Infinity rejected.
- `remove_layer` on the original or the only layer is rejected; destructive AI commands need host confirmation.
- Crop/inpaint rectangles must fit in 0..1 (tolerance 1e-4); `replace_background` color/gradient need colours; resize ≤ 40 MP.
- Edits aimed at the original go to one working copy reused by later edits; copy + edit is one undo step (test `Edits_on_the_original_go_to_one_working_copy_and_undo_in_one_step`).
- Region edits auto-segment when no subject selection exists and store it.
- Background removal hides (never deletes) the source and everything below it.
- A whole-photo (`active`) edit on a cut-out also edits the visible replacement background (`params.background`) in the same undo step; results name every changed layer so the AI cannot over-claim (found in a live run: model said "both layers" when only the subject was graded).
- Blur radii scale with image size (`ScaleFactor`, `EditorController.cs:335`).
- Export result carries only a bare file name (privacy guard rejects paths).
- Adding a tool: follow skill `editor-command-authoring`.
- Number parameters accept any JSON number kind (an in-memory int from a UI button, a double from the AI); `NumberParam.Validate` parses the JSON text. Earlier the UI's Rotate left/right, Resize and Blur background buttons failed with "not a number".
- `reorder_layer` cannot move the original photo, and nothing moves below it (`CommandRegistry.CrossValidate`, `EditorController` reorder floor). Hide it with `set_layer_visibility` instead.

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial catalog (39 tools), registry and controller | all |
| 2026-12-01 | no-vcs | `analyze_image` reports real document size | `DispatchAsync` |
| 2026-12-01 | no-vcs | Whole-photo edits on a cut-out include the replacement background; results name changed layers | `PixelEditAsync` |
| 2026-12-04 | no-vcs | Int-valued numbers accepted; original photo pinned at the bottom of the layers; unused `ToolDefinition.Category` removed | `NumberParam.Validate`, `CommandRegistry.CrossValidate`, `EditorController.DispatchAsync`, `ToolCatalog.All` |
