---
name: maui-build-test
description: Build, unit-test, deploy and drive the Lumikeep .NET MAUI app on the Android emulator and on Windows. Use when asked to build, test, run on the emulator, take screenshots of the app, or verify a flow in the real app.
---
# Build and test Lumikeep

Why scripts: the MAUI toolchain needs exact flags (target framework, emulator serial, package id). The scripts keep every run identical.

## Commands
- Core + unit tests: `powershell -File .claude/skills/maui-build-test/scripts/build.ps1 -Target core`
- Android debug APK: `... build.ps1 -Target android`; add `-Deploy` to install and launch on the running emulator.
- Windows: `... build.ps1 -Target windows`
- Emulator: `powershell -File .claude/skills/maui-build-test/scripts/emulator.ps1 [-Wipe]` boots `Medium_Phone` and waits for boot complete.
- Screenshot: `powershell -File .claude/skills/maui-build-test/scripts/shot.ps1 -Name <name>` -> `_workspace/screens/<name>.png`
- Push a test photo: `adb push <file> /sdcard/Pictures/` then `adb shell am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d file:///sdcard/Pictures/<file>`

## Stale APK after a failed build
If an Android build fails with `XAWAS7024 The file is locked by .NET Host`, the next build can still package an old `lib_Lumikeep.Core.dll.so` (seen 2026-12-02: app ran the morning's Core). Run `dotnet build-server shutdown`, delete `src/Lumikeep.App/obj/Debug/net10.0-android/android-x64` and the APKs in `bin/Debug/net10.0-android`, rebuild, and check the APK entry date of `lib/x86_64/lib_Lumikeep.Core.dll.so`.
The Android photo picker may switch to multi-select (tap the photo, then **Done**). On phones the chat is behind the **AI** tab; tap it before `Message`.

## Driving the UI
`powershell -File .claude/skills/maui-build-test/scripts/tap.ps1 -Text "<label>"` dumps the UI with uiautomator, finds the node whose `text` or `content-desc` matches (MAUI maps `AutomationProperties.Name` / `SemanticProperties.Description` to `content-desc`) and taps its centre. Type with `adb shell input text "..."` (spaces as `%s`).

## Typing on the emulator
Tap the input first (the chat box is named `Message`), then `adb shell input text`. Never type with nothing focused: a space key then focuses and presses the first button (Back) and the app leaves the editor.

## Live AI check (uses the OpenRouter key in gateway user-secrets; ask the user first)
`$env:Gateway__Mode="Live"` when starting the gateway, then `$env:LUMIKEEP_LIVE="1"; $env:LUMIKEEP_GATEWAY_URL="http://localhost:5296"; dotnet test tests/Lumikeep.Core.Tests --filter LiveTranscript --logger "console;verbosity=detailed"`.

## What to verify
- Open photo -> canvas shows it; an Adjust slider + Apply changes the canvas; Undo restores it.
- Chat "make it brighter and warmer" -> a step card for each command, review bar, Accept/Reject works.
- Settings -> Offline mode works with no network.
- `adb logcat -d` filtered for `lumikeep` and `FATAL` shows no crash.

## Windows
- Launch: `src\Lumikeep.App\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Lumikeep.App.exe` (close it before rebuilding; the exe is locked while running).
- Drive: `scripts/wintap.ps1 -Name "<accessible name>"` (UI Automation Invoke only — no synthetic mouse clicks) and `-SetText "..."` for text boxes. It prefers a Button when two elements share a name (the editor has two "Back").
- Open a photo: `wintap.ps1 -Name "Open photo"`, then `scripts/winopen.ps1 -Path <image>`. The Win32 Open dialog's file box has no UIA ValuePattern and its Open button no InvokePattern, so the script sends WM_SETTEXT / BM_CLICK to the dialog's own controls.
- Face model check: "What the AI sees" must say "found by the on-device face model (YuNet)"; the build output needs `onnxruntime.dll` and `models/face_detection_yunet_2023mar.onnx`.
- Capture: `scripts/winshot.ps1 -Name <name>` captures only the Lumikeep window (DPI-aware PrintWindow).
- Crash log: `%LOCALAPPDATA%\Lumikeep\crash.log`.

## Gateway (for gateway-mode tests)
`$env:Gateway__Mode="Mock"; dotnet run --project gateway/src/AiImageStudio.Gateway --launch-profile http` (port 5296; emulator uses `http://10.0.2.2:5296`). The gateway end-to-end tests (`GatewayE2ETests`) host the gateway in-process, so plain `dotnet test tests/Lumikeep.Core.Tests` runs them without a server.
