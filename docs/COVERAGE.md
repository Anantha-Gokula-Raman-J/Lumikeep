# Test coverage report

**99.5 % line coverage** (4355 of 4378 lines) across `Lumikeep.Core`, `Lumikeep.Vision` and the optional gateway, from **352 tests**: 283 in the core suite and 69 in the gateway suite. 32 of 37 source files are at 100 %.

Measured on 2026-12-04 with [coverlet](https://github.com/coverlet-coverage/coverlet) (MIT) using the settings in [`coverage.runsettings`](../coverage.runsettings). The two Cobertura reports are merged per line: a line counts as covered if either suite runs it. Branch coverage for the core suite is 82 % (3101 of 3768 branches).

## How the tests were written

The tests drive the code the way a person uses the app. Nothing calls private methods, uses reflection or adds test-only hooks to the product code. Each test is a user scenario:

| Scenario suite | What a person does |
| --- | --- |
| [`ChatScenarioTests`](../tests/Lumikeep.Core.Tests/ChatScenarioTests.cs) | Types 52 everyday requests ("too bright", "make the sky pop", "black and white") into the on-device assistant; presses Stop; hits the step limit; clears the chat; hits a rejected key, a timeout, a provider outage or a privacy block |
| [`EditingSessionTests`](../tests/Lumikeep.Core.Tests/EditingSessionTests.cs) | Opens a photo; moves every slider; tries every look; crops, rotates, flips and resizes with undo and redo; blurs or replaces the background; erases an object; manages layers; exports PNG, WebP and JPEG |
| [`PhotoFileTests`](../tests/Lumikeep.Core.Tests/PhotoFileTests.cs) | Opens phone and camera files with all 8 EXIF orientations, huge, truncated or damaged files; applies every style; cuts out an empty transparent sheet |
| [`FaceModelScenarioTests`](../tests/Lumikeep.Core.Tests/FaceModelScenarioTests.cs) | Runs the bundled YuNet face model on drawn faces: an avatar, a mirrored selfie, a group of three, a missing model file |
| [`GatewayE2ETests`](../tests/Lumikeep.Core.Tests/GatewayE2ETests.cs) | Points the app at the self-hosted gateway, which runs in-process over HTTP: health check, chat edits, model switch, access tokens |
| [`GatewayScenarioTests`](../gateway/tests/AiImageStudio.Gateway.Tests/GatewayScenarioTests.cs) | Every mock plan is checked against the app's real command registry; bad requests, oversized uploads, fallback models and OpenRouter failures |

Test pictures are generated in code (gradients, drawn faces, a notepad). No real person's photo is in the repository.

## What the coverage work found

### Bugs fixed

- **Rotate left/right, Resize and Blur background buttons failed** with "not a number". A UI button passes an integer, but number validation only accepted floating-point JSON. It now accepts any JSON number (`ToolSchema.cs`).
- **"It's too bright" made the photo brighter.** The on-device assistant matched "bright" before "too". It now reads "too X" the right way round for brightness, contrast, saturation and warmth, and a too-bright sky goes to highlights only (`OfflinePlanner.cs`).
- **The original photo could be moved above its own edits.** Reordering now keeps the original at the bottom, and the Layers panel hides Move up/down on it (`CommandRegistry.cs`, `EditorController.cs`, `LayersPanel.cs`).
- **The gateway's mock mode produced plans the app rejected.** It used style names the app does not have, a "sunset" preset instead of `golden_hour`, and a `target` on whole-subject tools. These are fixed, and a test now validates every mock plan against the app (`Upstream.cs`).
- **The gateway still named an older project** in the OpenRouter attribution headers. It now says Lumikeep (`Options.cs`).

### Unused code removed

`Document.UndoLabel` and `RedoLabel`, `ChatEntry.IsUser` and `IsInfo`, `AiModelInfo.Free`, `AppSettings.Models`, `Raster.Clone`, `Raster.ToString`, `Ops.Resize(Mask)` and the per-channel `Ops.Posterize` (the spec forbids it on photos), the unused `ToolDefinition.Category` on all 39 tools, the planner's `matched` flag, and two branches that could never run (a read timeout after a fully buffered response, and a fallback in the anime colour ramp). The in-memory settings store moved from the shipped library into the test project.

## Per-file line coverage

| File | Lines | Coverage |
| --- | ---: | ---: |
| `Lumikeep.Core/Ai/AiModels.cs` | 15 / 15 | 100 % |
| `Lumikeep.Core/Ai/AiProviders.cs` | 35 / 35 | 100 % |
| `Lumikeep.Core/Ai/AssistantService.cs` | 144 / 144 | 100 % |
| `Lumikeep.Core/Ai/ChatTransport.cs` | 143 / 143 | 100 % |
| `Lumikeep.Core/Ai/DirectTransports.cs` | 145 / 145 | 100 % |
| `Lumikeep.Core/Ai/OfflinePlanner.cs` | 169 / 169 | 100 % |
| `Lumikeep.Core/Ai/PrivacyGuard.cs` | 53 / 53 | 100 % |
| `Lumikeep.Core/Ai/ToolCallParser.cs` | 51 / 51 | 100 % |
| `Lumikeep.Core/Ai/TransportFactory.cs` | 17 / 17 | 100 % |
| `Lumikeep.Core/Analysis/ImageAnalyzer.cs` | 311 / 311 | 100 % |
| `Lumikeep.Core/Commands/CommandRegistry.cs` | 76 / 76 | 100 % |
| `Lumikeep.Core/Commands/EditorController.cs` | 359 / 359 | 100 % |
| `Lumikeep.Core/Commands/ToolCatalog.cs` | 90 / 90 | 100 % |
| `Lumikeep.Core/Commands/ToolSchema.cs` | 110 / 110 | 100 % |
| `Lumikeep.Core/Document/Document.cs` | 86 / 86 | 100 % |
| `Lumikeep.Core/Engine/Codec.cs` | 93 / 97 | 95.9 % |
| `Lumikeep.Core/Engine/FaceDetection.cs` | 6 / 6 | 100 % |
| `Lumikeep.Core/Engine/Ops.cs` | 303 / 304 | 99.7 % |
| `Lumikeep.Core/Engine/Ops.Anime.cs` | 186 / 186 | 100 % |
| `Lumikeep.Core/Engine/Ops.Composite.cs` | 87 / 87 | 100 % |
| `Lumikeep.Core/Engine/Ops.Face.cs` | 51 / 51 | 100 % |
| `Lumikeep.Core/Engine/Ops.Geometry.cs` | 191 / 191 | 100 % |
| `Lumikeep.Core/Engine/Ops.Ghibli.cs` | 495 / 511 | 96.9 % |
| `Lumikeep.Core/Engine/Ops.Smart.cs` | 330 / 331 | 99.7 % |
| `Lumikeep.Core/Engine/Raster.cs` | 74 / 74 | 100 % |
| `Lumikeep.Core/Settings/AppSettings.cs` | 100 / 100 | 100 % |
| `Lumikeep.Core/Storage/ProjectStore.cs` | 102 / 102 | 100 % |
| `Lumikeep.Vision/YuNetFaceDetector.cs` | 98 / 98 | 100 % |
| `gateway/.../Failover.cs` | 62 / 62 | 100 % |
| `gateway/.../PrivacyGuard.cs` | 46 / 46 | 100 % |
| `gateway/.../Program.cs` | 175 / 176 | 99.4 % |
| `gateway/.../Upstream.cs` | 152 / 152 | 100 % |
| **Total** | **4355 / 4378** | **99.47 %** |

## The 23 lines not covered, and why

| Lines | What they guard | Why no user scenario reaches them |
| --- | --- | --- |
| `Ops.Ghibli.cs` 567–582 (16) | Removes tiny ink specks (stubble, pores) from the anime style's line art | Only photographic skin texture produces those specks. Drawn test faces are too clean, and real portraits are kept out of the repository. |
| `Codec.cs` 30–33 (3) | Falls back to a full decode when SkiaSharp cannot decode at a reduced size | Every format the app opens (JPEG, PNG, WebP, GIF, BMP) supports reduced-size decoding. A damaged file fails earlier, and that path is tested. |
| `Codec.cs` 70 (1) | Native pixel-copy failure | SkiaSharp does not fail this copy for the formats the app produces. |
| `Ops.Smart.cs` 292, `Ops.cs` 204 (2) | Unknown style or colour-grade name | The command registry rejects unknown names before the engine runs. That rejection is tested; these throws are a second line of defence. |
| `Program.cs` 84 (1) | A chunked upload with no `Content-Length` that is over the size limit | The in-memory test server always sets `Content-Length`, so the earlier length check answers first. Over-limit uploads are tested through that check. |

## Not in these numbers

`Lumikeep.App`, the .NET MAUI user interface, is a thin layer over `Lumikeep.Core`: every button and chat message calls `EditorController.ExecuteAsync`, which these tests cover. The UI itself is checked by building for Android and Windows and driving the app on the Android emulator with the [`maui-build-test`](../.claude/skills/maui-build-test/SKILL.md) scripts.

## Reproduce

~~~powershell
dotnet test tests/Lumikeep.Core.Tests --settings coverage.runsettings --collect:"XPlat Code Coverage" --results-directory coverage/core
dotnet test gateway/tests/AiImageStudio.Gateway.Tests --settings coverage.runsettings --collect:"XPlat Code Coverage" --results-directory coverage/gateway
~~~

Each command writes a `coverage.cobertura.xml` file, which any Cobertura viewer can open. The [CI workflow](../.github/workflows/ci.yml) runs both suites on every push and keeps the reports as a build artifact.
