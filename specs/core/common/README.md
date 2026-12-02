# core — module spine
Source: `src/Lumikeep.Core` | Language: C# (net10.0) | Commit: no-vcs | Generated: 2026-12-01

## Responsibility
Everything except UI: pixel engine, on-device image understanding, document/history, the command catalog and controller, the AI assistant loop and transports, project storage and settings. It references no MAUI types, so it is unit-tested on plain .NET (`tests/Lumikeep.Core.Tests`, 83 tests; the YuNet face model runs in `src/Lumikeep.Vision`, which Core does not reference).

## Shared data types
| Type | Location | Notes |
|---|---|---|
| `Raster` | `Engine/Raster.cs:10` | RGBA8 straight alpha; treat as immutable |
| `Mask` | `Engine/Raster.cs:52` | 8-bit, 255 = selected |
| `Rgba` | `Engine/Raster.cs:109` | colour parsing (`TryParse` :112) |
| `Layer`, `DocumentState`, `ImageDocument` | `Document/Document.cs:10`, `:27`, `:79` | immutable snapshots + history |
| `ToolDefinition`, `Param` family | `Commands/ToolSchema.cs:147`, `:11` | one schema for AI, UI, validation |
| `ValidatedCommand`, `CommandResult` | `Commands/CommandRegistry.cs:7`, `Commands/EditorController.cs:12` | |
| `ImageAnalysis` | `Analysis/ImageAnalyzer.cs:13` | text-only photo summary |
| `ChatEntry`, `ChatReply` | `Ai/AssistantService.cs:11`, `Ai/ChatTransport.cs:26` | |

## Submodules
| Spec | Summary |
|---|---|
| `engine.md` | pure pixel ops, codecs, segmentation, inpainting, stylizer |
| `analysis.md` | turns pixels into a short text description on the device |
| `document.md` | layers, snapshot undo/redo, AI-visible metadata |
| `commands.md` | tool catalog, strict validation, the single execution path |
| `ai.md` | chat → tool calls loop, offline planner, transports, privacy guard |
| `storage.md` | versioned app-private projects |
| `settings.md` | preferences, secrets, free model catalog |

## Cross-module flows
- Manual edit: `app/editor Run` → `EditorController.ExecuteAsync` → `CommandRegistry.Validate` → `DispatchAsync` → `Ops.*` → `ImageDocument.Commit`.
- AI edit: `AssistantService.SendAsync` → `BuildContextAsync` (`DocumentState.DescribeForAi` + `ImageAnalyzer.Analyze`) → `IChatTransport.CompleteAsync` → `ToolCallParser.Parse` → `EditorController.ExecuteAsync(origin: Ai)`.

## Calls into other modules
None (core is the bottom layer). `app` depends on core; `gateway` shares only the `/v1/chat` JSON contract.
