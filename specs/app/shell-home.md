# shell-home spec
Source: `src/Lumikeep.App/App.xaml(.cs)`, `AppShell.xaml(.cs)`, `MauiProgram.cs`, `Pages/HomePage.xaml(.cs)` | Language: C#/XAML | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
App startup and the landing screen. `MauiProgram` registers SkiaSharp and Open Sans; `App` creates the window (1360×860 on Windows) and autosaves on sleep; `AppShell` registers routes `editor`, `settings`, `aicontext`. Home, in one 640 px column: app bar, H1 + one privacy fact, primary **Open photo** with outline **Take photo** / **Try a sample**, Continue card, AI assistant card (model · provider, Ready / Needs a key / On device pill, one next step), recent projects, "How your photo stays private" (three numbered steps), licence line.

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `App.CreateWindow` | `App.xaml.cs:14` | window + title |
| `App.OnSleep` | `App.xaml.cs:26` | autosave changed document |
| `AppShell()` routes | `AppShell.xaml.cs` | navigation |
| `HomePage.OnAppearing` | `HomePage.xaml.cs:32` | first-run `AppServices.InitAsync`, refresh cards |
| `OpenPhotoAsync(camera)` | `HomePage.xaml.cs:90` | MediaPicker pick/capture → editor |
| `OpenSampleAsync` / `SampleImage.Create` | `HomePage.xaml.cs:121` / `:176` | procedural sample scene |
| `OnOpenProject` / `OnDeleteProject` | `HomePage.xaml.cs:149` / `:164` | recent projects |

## 3. Data Flows
- Open: `OpenButton.Clicked -> OpenPhotoAsync -> MediaPicker.PickPhotosAsync -> EditorController.OpenBytesAsync -> Codec.Decode -> AssistantService.Clear -> Shell.GoToAsync("editor")`
- Sample: `SampleButton.Clicked -> OpenSampleAsync -> SampleImage.Create -> EditorController.Attach -> GoToAsync("editor")`
- Recent: `OnAppearing -> RefreshRecentAsync -> ProjectStore.RecentAsync -> CollectionView`
- Delete: `OnDeleteProject -> DisplayAlertAsync (confirm) -> ProjectStore.DeleteAsync -> RefreshRecentAsync`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `OpenPhotoAsync` | pick or capture then open | `bool camera` |
| `OpenSampleAsync` | open generated sample | — |
| `OnOpenProject` | load saved project | `TappedEventArgs.Parameter = id` |
| `OnDeleteProject` | confirm + delete | sender `BindingContext = id` |

## 5. Edge Cases
- Unsupported/corrupt file → `EngineException` alert; permission denied → permission alert.
- Android photo picker returns a content id ("38") as the file name → `DocumentName` falls back to "Photo <date>".
- Narrow phones (< 560 px) stack the info cards; wide windows centre a 920 px column (`HomePage.xaml.cs:9` SizeChanged).
- "Take photo" hidden when capture is unsupported.
- `x:Static` strings cannot feed `Path.Data` in XAML source-gen (MAUIX2002) — inline path data there.
- Android Debug APK embeds assemblies (`EmbedAssembliesIntoApk`) so `adb install` works; without it the app aborts "No assemblies found … Fast Deployment".

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial shell and Home | all |
| 2026-12-01 | no-vcs | Centred column on wide windows | `HomePage` ctor |
| 2026-12-02 | no-vcs | Readable document name for picker content ids | `OpenPhotoAsync`, `DocumentName` |
| 2026-12-03 | no-vcs | Redesign: H1 + one fact, one primary action, outline secondary actions, AI card with status pill, numbered privacy steps, 640 px column; ember accent, no gradients | `HomePage.xaml`, `RefreshAi`, `LoadContinueThumbAsync` |
