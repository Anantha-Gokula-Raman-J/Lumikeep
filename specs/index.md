# Lumikeep specs — read this first
Commit: no-vcs | Generated: 2026-12-01

## How to use
1. Read this file and find the module for your task (table below).
2. Open the module spine `specs/<module>/common/README.md`.
3. Open the submodule spec and read its **Entry Points** and **Data Flows**.
4. Only then read source — and only the methods those sections name, by line range.
5. When a source change affects a spec, update its sections and append a History row in the same change.

## Invariants (never break)
1. **Privacy boundary:** pixels, masks, thumbnails, file paths and base64 never leave the device. Only text goes to the AI (`core/ai.md`, `core/analysis.md`).
2. **One command path:** UI and AI both call `EditorController.ExecuteAsync` → `CommandRegistry.Validate` (`core/commands.md`).
3. **Original preserved, every edit undoable** (`core/document.md`, `core/commands.md`).
4. **OpenRouter and the gateway use free models only; direct API keys (OpenAI, Anthropic, Gemini, other) use the model the user chose, billed to their own account** (`core/ai.md`, `core/settings.md`).
5. **Only MIT / Apache-2.0 dependencies** (SkiaSharp MIT, .NET MAUI MIT, ONNX Runtime MIT, YuNet face model MIT, Open Sans Apache-2.0, Astryx tokens MIT).

## Modules
| Module | Path | Spine | Submodules |
|---|---|---|---|
| core | `src/Lumikeep.Core` | `core/common/README.md` | engine, analysis, document, commands, ai, storage, settings |
| app | `src/Lumikeep.App` | `app/common/README.md` | shell-home, editor, chat, settings-ui, services |
| gateway | `gateway/` | `gateway/common/README.md` | api |

## Submodule index
| Spec | Keywords |
|---|---|
| `core/engine.md` | Raster, Mask, Ops, blur, sharpen, color grade, crop, rotate, composite, segmentation, inpainting, stylize, codec, SkiaSharp, text rendering |
| `core/analysis.md` | on-device image understanding, ImageAnalyzer, exposure, color cast, subject, scene guess, AI context text |
| `core/document.md` | Layer, DocumentState, ImageDocument, undo/redo, DescribeForAi, ids |
| `core/commands.md` | ToolCatalog, Param schema, CommandRegistry, validation, EditorController, review accept/reject, export |
| `core/ai.md` | AssistantService loop, ToolCallParser, OfflinePlanner, transports, failover, PrivacyGuard, AiProviders, TransportFactory, OpenAI, Anthropic/Claude, Gemini, custom OpenAI-compatible, API key detection |
| `core/storage.md` | ProjectStore, project.json, atomic save, recent list, thumbnails |
| `core/settings.md` | AppSettings, AI mode, per-provider keys and models, secure keys, free model catalog, v1 migration |
| `app/shell-home.md` | App, AppShell, routes, HomePage, open/take photo, sample, recent projects |
| `app/editor.md` | EditorPage, phone/desktop layout, PhotoCanvas, tool panels, LayersPanel, toasts, export UI, erase selection |
| `app/chat.md` | ChatPanel, chat bubbles, step cards, review bar, AiContextPage ("What the AI sees") |
| `app/settings-ui.md` | SettingsPage, provider list, API key, key detection, model chips, base URL, gateway URL, test connection |
| `app/services.md` | AppServices composition root, MauiEditorHost, ExportSaver, secure/prefs stores, design tokens, IconButton |
| `gateway/api.md` | /health, /v1/models, /v1/usage, /v1/chat, failover, mock upstream |

## Task → spec lookup
| Task | Spec |
|---|---|
| add or change an editor command / tool | `core/commands.md` (+ skill `editor-command-authoring`) |
| new pixel effect or filter | `core/engine.md`, then `core/commands.md` |
| change what the AI is told about the photo | `core/analysis.md`, `core/document.md`, `core/ai.md` |
| model failover, keys, providers (OpenAI, Claude, Gemini, OpenRouter, custom), gateway client | `core/ai.md`, `core/settings.md` |
| chat UI, review bar | `app/chat.md` |
| canvas, zoom, compare, erase box | `app/editor.md` |
| save/load projects | `core/storage.md` |
| export to gallery / Pictures | `app/services.md`, `core/commands.md` |
| colors, radii, icons, accessibility names | `app/services.md` (+ skill `astryx-maui-design`) |
| server-side gateway | `gateway/api.md` |
