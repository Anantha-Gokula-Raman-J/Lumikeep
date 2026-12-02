# Contributing to Lumikeep

Thanks for helping make private photo editing easier.

## Before you start
Read [CLAUDE.md](CLAUDE.md) and the [specification index](specs/index.md). Open the spec of the module you are changing first: its Entry Points and Data Flows tell you which methods matter. If behaviour changes, update that spec and add a History row in the same pull request.

## The rules that never bend
- **Photos never leave the device.** Only text goes to an AI service. Every network request goes through `ChatTransportBase.PostJsonAsync`, which runs `PrivacyGuard`. Do not add another network path.
- **One command path.** The UI and the AI both run edits through `EditorController.ExecuteAsync` and `CommandRegistry` validation.
- **MIT or Apache-2.0 dependencies only.** List any new component in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Development
Install the .NET 10 SDK with the MAUI workload (`dotnet workload install maui`), plus the Android SDK for Android builds. Then:

```powershell
dotnet test tests/Lumikeep.Core.Tests
dotnet build src/Lumikeep.App -f net10.0-android
dotnet build src/Lumikeep.App -f net10.0-windows10.0.19041.0
```

For UI changes, check the app on an Android phone or emulator and on Windows, in light and dark mode.

## Pull requests
Explain the problem, the intended behaviour, edge cases, the tests you ran and any manual checks left. Include screenshots for UI changes, using the built-in sample photo or images you have the rights to.
Do not commit build output, logs, API keys, `.env` files, keystores or personal photos.

## Issues
Include the app version, platform (Android version or Windows build), steps to reproduce, and expected and actual behaviour. Never paste an API key. For AI problems, the **What the AI sees** page shows exactly what was sent; it contains no image data, but check it for personal text before sharing.

By contributing, you agree that your contribution may be distributed under this project's MIT license.
