# services spec
Source: `src/Lumikeep.App/Services/*.cs`, `Platforms/*/ExportSaver.*.cs`, `Platforms/Windows/App.xaml.cs`, `Controls/Kit.cs`, `Theme/Tokens.cs`, `Resources/Styles/*.xaml` | Language: C#/XAML | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
Composition root, platform services and the design system. `AppServices` owns one `AppSettings`, `EditorController`, `AssistantService` and `ProjectStore`, and picks the chat transport per settings. `MauiEditorHost` implements `IEditorHost` (confirm dialog, export). `ExportSaver` writes to MediaStore `Pictures/Lumikeep` on Android 10+ (app pictures folder on 7–9) and `Pictures\Lumikeep` on Windows. Design tokens port Astryx Neutral roles to XAML (`Colors.xaml`, `Styles.xaml`); icons are Lumikeep's own stroke paths (`Icons`).

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `AppServices()` / `InitAsync` / `CurrentTransport` | `AppServices.cs:11` / `:37` / `:45` | composition (installs the lazy YuNet face detector from `Resources/Raw/models`), startup (warms the model off the UI thread), transport choice |
| `MauiEditorHost.ConfirmAsync` / `SaveExportAsync` | `Platform.cs:31` / `:38` | destructive AI confirm, export |
| `ExportSaver.SaveAsync` | `Platforms/Android/ExportSaver.Android.cs:10`, `Platforms/Windows/ExportSaver.Windows.cs:6` | write image, return bare file name |
| `PreferencesStore`, `SecureSecretStore` | `Platform.cs:6`, `:17` | settings backends |
| `IconButton` | `Kit.cs:9` | round icon over a transparent real `Button` (Invoke pattern, focus, semantics) |
| `Kit.Chip` / `Action` / `CenterColumn` / `ValueSlider` | `Kit.cs:112` / `:121` / `:140` / `:152` | consistent controls |
| `Tokens.Bind` / `Res` | `Tokens.cs` | light/dark role colours in code |
| `CrashLog.Write` | `Platforms/Windows/App.xaml.cs` | local-only crash log `%LOCALAPPDATA%\Lumikeep\crash.log` |

## 3. Data Flows
- Export: `EditorController.DispatchAsync(export_image) -> MauiEditorHost.SaveExportAsync -> ExportSaver.SaveAsync -> (Android) ContentResolver.Insert/OpenOutputStream/IsPending=0 | (Windows) File.WriteAllBytesAsync`
- Transport: `AssistantService (per turn) -> AppServices.CurrentTransport -> OpenRouterTransport | GatewayTransport | OfflinePlanner`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `CurrentTransport` | transport for the effective mode | — |
| `SaveExportAsync` | save to gallery | `byte[] bytes, string fileName, string mimeType` |
| `ConfirmAsync` | Allow/Cancel dialog | `string title, string message` |

## 5. Edge Cases
- Export returns only the file name (privacy guard rejects paths in tool results).
- Face model: `face_detection_yunet_2023mar.onnx` (OpenCV Zoo, MIT, 233 KB, licence in `Resources/Raw/models/YUNET_LICENSE.txt`) ships in the app package. `Lumikeep.Vision` runs it with ONNX Runtime 1.32.0 (MIT). It is never downloaded at run time. It adds `libonnxruntime.so` (about 45 MB uncompressed per ABI) to the APK. If loading fails, analysis falls back to the heuristic face estimate.
- Face model: `face_detection_yunet_2023mar.onnx` (OpenCV Zoo, MIT, 233 KB, licence in `Resources/Raw/models/YUNET_LICENSE.txt`) ships in the app package and is run by `Lumikeep.Vision` with ONNX Runtime 1.32.0 (MIT). Never downloaded at run time. It adds `libonnxruntime.so` (about 45 MB uncompressed per ABI) to the APK. If loading fails, analysis falls back to the heuristic face estimate.
- Android manifest: `allowBackup=false`, data-extraction rules exclude everything, cleartext only for `10.0.2.2`/`localhost`, camera + READ_MEDIA_IMAGES.
- `IconButton` previously used a tap gesture on a Border: no keyboard/Narrator/UIA invoke. Now a transparent `Button` carries the name; keep it that way.
- Never use synthetic mouse clicks in QA scripts (`wintap.ps1` uses UIA Invoke only) — they can hit other windows.
- Astryx Figtree (OFL) and Lucide (ISC) are intentionally not used: license policy is MIT/Apache only.
- `Microsoft.Maui.Controls` is pinned to 10.0.110 because SkiaSharp.Views.Maui.Controls 4.157.1 requires it (NU1605 otherwise).

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial services and design system | all |
| 2026-12-01 | no-vcs | IconButton rebuilt on a real Button; semantic descriptions; Windows crash log | `IconButton`, `ApplyLabel` |
| 2026-12-02 | no-vcs | On-device YuNet face model installed at startup (lazy, warmed in InitAsync) | `AppServices()`, `InitAsync` |
| 2026-12-03 | no-vcs | TransportFactory composes transports; ember palette (BrandText, BrandMuted, Warning), OutlineButton/LinkButton styles, Cutout icon; Android Entry underline removed | `AppServices`, `Colors.xaml`, `Styles.xaml`, `Tokens`, `MauiProgram` |
