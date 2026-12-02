# app — module spine
Source: `src/Lumikeep.App` | Language: C# / XAML (.NET MAUI 10, net10.0-android + net10.0-windows10.0.19041.0) | Commit: no-vcs | Generated: 2026-12-01

## Responsibility
The MAUI user interface and platform glue for Android and Windows: Shell navigation, Home, the Editor (canvas, tool panels, layers, AI chat), Settings, the "What the AI sees" transparency page, design tokens (Astryx Neutral → XAML), and platform services (secure storage, preferences, export to gallery/Pictures, confirm dialogs).

## Shared types
| Type | Location | Notes |
|---|---|---|
| `AppServices` | `Services/AppServices.cs:12` | singleton composition root (`App.Services`, `App.xaml.cs:7`) |
| `IconButton`, `Kit`, `ValueSlider` | `Controls/Kit.cs:9`, `:102`, `:155` | token-based controls; IconButton wraps a real transparent `Button` |
| `PhotoCanvas` | `Controls/PhotoCanvas.cs:15` | SkiaSharp canvas |
| `Tokens`, `Icons` | `Theme/Tokens.cs` | colours by role, original stroke icons |
| `ToolCategory` | `Pages/EditorPage.cs:11` | Adjust, Color, Effects, Crop, Smart, Layers, Ai |

## Submodules
| Spec | Summary |
|---|---|
| `shell-home.md` | app start, routes, Home screen |
| `editor.md` | editor layout, canvas, tool panels, layers panel |
| `chat.md` | AI chat panel and transparency page |
| `settings-ui.md` | Settings page |
| `services.md` | composition root, platform services, design system |

## Cross-module flows
- Every control → `EditorPage.Run` → `core/commands EditorController.ExecuteAsync`.
- Chat → `core/ai AssistantService.SendAsync`.
- Projects → `core/storage ProjectStore`.

## Calls into other modules
`core` (all submodules). Never the network directly — only through `core/ai` transports (privacy audit rule).
