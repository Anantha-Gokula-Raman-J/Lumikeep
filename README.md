<p align="center"><img src="docs/images/icon.png" width="96" alt="Lumikeep icon"></p>

# Lumikeep

[![CI](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/actions/workflows/ci.yml/badge.svg)](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/actions/workflows/ci.yml)
[![Coverage 99.5%](https://img.shields.io/badge/coverage-99.5%25-brightgreen)](docs/COVERAGE.md)
[![Tests 352 passing](https://img.shields.io/badge/tests-352%20passing-brightgreen)](docs/COVERAGE.md)
[![Release](https://img.shields.io/github/v/release/Anantha-Gokula-Raman-J/Lumikeep)](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/releases/latest)
[![.NET 10 MAUI](https://img.shields.io/badge/.NET%2010-MAUI-512BD4)](https://dotnet.microsoft.com/apps/maui)
[![Platforms](https://img.shields.io/badge/platforms-Android%20%7C%20Windows-informational)](#download-and-install)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

**Edit photos by describing the change. Your photo never leaves your device.**

Lumikeep is a free, open-source photo editor for Android and Windows. Type what you want ("make it warmer and brighter", "blur the background", "turn it into a watercolor") and an AI assistant turns your words into edit steps that run on your phone or PC. You review the result and keep or reject it.

The AI never sees your photo. Lumikeep analyses the image on the device and sends only text: your request plus a short written summary such as "landscape, a little dark, warm cast, subject left of centre". Bring your own API key for **OpenAI (ChatGPT models)**, **Anthropic (Claude)**, **Google Gemini**, **OpenRouter** or any OpenAI-compatible service, or use the built-in on-device assistant with no network at all.

**[⬇ Android APK](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/releases/download/v1.0.1/Lumikeep-1.0.1-Android.apk)** · **[⬇ Windows x64 ZIP](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/releases/download/v1.0.1/Lumikeep-1.0.1-Windows-x64.zip)** · [SHA-256](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/releases/download/v1.0.1/Lumikeep-1.0.1-SHA256.txt) · [All releases](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/releases)

| Home | Describe an edit | Keep or reject |
| --- | --- | --- |
| ![Lumikeep Home: open a photo, AI assistant status, how privacy works](docs/images/android-home.png) | ![The assistant ran auto enhance, vibrance and contrast on an aerial forest photo and asks to keep the changes](docs/images/android-chat.png) | ![The assistant ran auto enhance, vibrance, sharpen and a soft vignette on a cat photo](docs/images/android-chat-cat.png) |

## Before and after

Each result below came from one sentence typed into the app, using the on-device assistant with no network. The photos were exported from the Android app exactly as it rendered them.

**"enhance it, boost the vibrance and add more contrast"**

![Aerial forest road, before and after: the dull, hazy original becomes crisp, with saturated pink and orange trees and a bright road](docs/images/before-after-road.jpg)

**"enhance it, boost the vibrance, make it sharper and add a soft vignette"**

![Grey cat in grass, before and after: brighter fur, sharper whiskers and eyes, deeper green grass and a soft dark edge](docs/images/before-after-cat.jpg)

## See it in action

A run on an Android phone with the on-device assistant: type a request, watch the steps run, compare with the original, accept, check the layers and export.

![Lumikeep demo: describe an edit to an aerial forest photo, compare with the original, accept and export](docs/media/lumikeep-demo.gif)

▶ [Watch the full-quality MP4](docs/media/lumikeep-demo.mp4) (the on-device processing is shown at 5x speed).

## Why Lumikeep?

Most "AI photo editors" upload your picture to a server. That is a poor fit for family photos, documents, work images or anything you would rather keep to yourself.

Lumikeep splits the job differently:

1. **Your device reads the photo.** Exposure, colour, faces (with the bundled YuNet face model), the likely subject and the scene are measured locally and written down as plain text.
2. **The AI plans; it does not see.** The model gets your request, that text summary and the list of editing tools. It answers with tool calls such as `adjust_exposure {stops: 0.4}` or `replace_background {mode: "blur"}`.
3. **Your device edits.** Every call is validated (types, ranges, layer ids) and run locally. Nothing is applied until you tap **Accept**, and every step can be undone.

A **What the AI sees** button in the chat shows the exact text that was sent, so you can check for yourself. A privacy guard inspects every outgoing request and blocks image bytes, base64 data, data/file/content URIs and local file paths before anything reaches the network.

## Engineering highlights

- **Privacy by design, enforced in code.** One method, `ChatTransportBase.PostJsonAsync`, makes every AI request, and it runs a privacy guard first that rejects anything image-like. The self-hosted gateway runs the same check on the server. Tests send forged base64, data URIs, file paths and fake image blocks and expect each one to be refused.
- **The AI is limited to a validated tool interface.** A catalog of 39 typed editor commands, with ranges, enums and layer ids, is the only way the model can change anything. Each call is validated, runs on the device, can be undone, and waits for the user to accept it. The buttons in the UI go through the same commands, so manual and AI edits behave the same.
- **Several providers, one interface.** Native transports for OpenAI, Anthropic (Messages API), Gemini, OpenRouter (free-model failover with cooldowns), any OpenAI-compatible server, a self-hosted ASP.NET Core gateway, and an offline keyword planner that takes over when the network fails.
- **On-device computer vision.** A SkiaSharp image engine: tone, colour, nine styles including a cel-anime look, subject segmentation (k-means and Otsu), inpainting, EXIF orientation. Faces are detected by the YuNet face model running on ONNX Runtime.
- **One shared core.** Engine, commands, AI and storage live in a plain `net10.0` library, and the .NET MAUI app is a thin UI over it, with a phone and a desktop layout.
- **Tested the way people use it.** [352 tests, 99.5 % line coverage](docs/COVERAGE.md): typed chat requests, editing sessions, damaged and rotated photo files, the face model on drawn faces, and the gateway hosted in-process over HTTP. Writing these tests found and fixed five real bugs. [CI](.github/workflows/ci.yml) runs them on every push.
- **Spec-first workflow.** Every module has a spec with entry points, data flows, edge cases and a change history ([specs/index.md](specs/index.md)), and each code change updates its spec.

## Features

- **Chat editing:** describe changes in your own words; follow-ups build on the previous result.
- **Your choice of AI:** OpenAI, Anthropic (Claude), Google Gemini, OpenRouter, any OpenAI-compatible API (Groq, Mistral, DeepSeek, Ollama on your network…), a self-hosted gateway, or fully on-device.
- **Light:** brightness, exposure, contrast, highlights and shadows, for the whole photo, only the subject, or only the background.
- **Colour:** warmth, tint, saturation, vibrance, 12 looks (vivid, cinematic, noir, golden hour…) and auto enhance.
- **Effects:** sharpen, blur, noise reduction, vignette, text, and 9 artistic styles (anime painting, sketch, watercolor, cartoon, oil painting, pop art, pixel art, coloured pencil, duotone).
- **Smart tools, on device:** select the subject, remove, blur or replace the background, and erase an object by drawing a box.
- **Crop and rotate:** aspect ratios, 90° turns, straighten, flip and resize.
- **Layers:** your original is protected; edits and styles go on layers you can hide, fade, reorder, duplicate or delete.
- **Projects and export:** projects save privately on the device; export JPEG, PNG or WebP to `Pictures/Lumikeep`.
- **Made for phone and desktop:** a bottom tool dock on phones, a three-column layout on wide windows, light and dark themes, screen-reader names on every control.

## Screenshots

Screenshots show the Android 17 emulator and Windows 11, editing public-domain (CC0) photos; see [photo credits](#photo-credits).

### Connect the AI you already use

| Pick a service | Add your key and model |
| --- | --- |
| ![Settings: OpenAI, Anthropic, Google Gemini, OpenRouter, other provider, self-hosted gateway, on-device only](docs/images/android-settings.png) | ![Anthropic key field, Claude model chips and a free model ID box](docs/images/android-settings-key.png) |

If you paste a key into the wrong provider (for example an OpenRouter key under Anthropic), Lumikeep recognises the key type and offers to file it under the right one.

### Hands-on tools and full transparency

| Effects | Layers | What the AI sees |
| --- | --- | --- |
| ![Effects panel: sharpen, blur, reduce noise, below the edited cat photo](docs/images/android-effects.png) | ![Layers: the AI's edits on their own layer above the protected original](docs/images/android-layers.png) | ![On-device understanding text and the exact request text, with zero images attached](docs/images/android-ai-sees.png) |

### Dark mode

| Home | Editor |
| --- | --- |
| ![Home in dark mode with recent projects](docs/images/android-home-dark.png) | ![Editor in dark mode with the Light panel](docs/images/android-editor-dark.png) |

### Windows

![Lumikeep on Windows: tools on the left, the edited forest photo in the centre, layers and the assistant on the right](docs/images/windows-editor.png)

## Download and install

### Android 7.0 (API 24) or newer

1. Download **[Lumikeep-1.0.1-Android.apk](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/releases/download/v1.0.1/Lumikeep-1.0.1-Android.apk)** on your phone.
2. Open it and allow your browser or file manager to install unknown apps when Android asks.
3. Open **Lumikeep** and tap **Try a sample** or **Open photo**.

The APK is not on Google Play and is signed with a development key, so Play Protect may show a warning. If you prefer, build it yourself from source (below).

### Windows 10 (1809) or Windows 11, x64

1. Download **[Lumikeep-1.0.1-Windows-x64.zip](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/releases/download/v1.0.1/Lumikeep-1.0.1-Windows-x64.zip)**.
2. Extract **the whole folder** to a place you will keep.
3. Run **Lumikeep.App.exe**.

The package is self-contained: you do not need .NET installed. It is unsigned, so Windows SmartScreen may ask you to confirm with **More info → Run anyway**.

Compare file hashes with [Lumikeep-1.0.1-SHA256.txt](https://github.com/Anantha-Gokula-Raman-J/Lumikeep/releases/download/v1.0.1/Lumikeep-1.0.1-SHA256.txt):

~~~powershell
Get-FileHash .\Lumikeep-1.0.1-Windows-x64.zip -Algorithm SHA256
~~~

## Connect an AI service

Open **Settings → AI service**, pick a provider, paste your API key and choose a model. Keys are stored in Android Keystore or Windows DPAPI secure storage, are never shown again after saving, and are sent only to the provider you picked.

| Service | Where to get a key | Notes |
| --- | --- | --- |
| **OpenAI** | [platform.openai.com/api-keys](https://platform.openai.com/api-keys) | Suggested models are listed; type any model ID your account can use. Billed to your OpenAI account. |
| **Anthropic (Claude)** | [console.anthropic.com/settings/keys](https://console.anthropic.com/settings/keys) | Uses the native Messages API. Defaults to Claude Opus 5.5; Sonnet 5.5 and Haiku 5.5 are one tap away. |
| **Google Gemini** | [aistudio.google.com/apikey](https://aistudio.google.com/apikey) | Uses Gemini's OpenAI-compatible endpoint. |
| **OpenRouter** | [openrouter.ai/keys](https://openrouter.ai/keys) | Free models only, with automatic failover to the next free model. |
| **Other provider** | your provider | Any OpenAI-compatible base URL (HTTPS, or HTTP to a local address such as Ollama on `localhost`). |
| **Self-hosted gateway** | the `gateway/` folder | Keeps the key on your own server; accepts text only. |
| **On-device only** | none | Handles common edits with no network. The **Never use online AI** switch locks the app to this mode. |

If a service is not set up yet, the request never leaves the device and the on-device assistant answers instead.

## Privacy

- Photos, thumbnails, masks and file paths are never sent anywhere. Only text goes to the AI service you choose, and only when you send a message.
- No account, analytics, ads or telemetry.
- Projects are stored in the app's private storage; exports go to `Pictures/Lumikeep`.
- Your API provider's own terms apply to the text you send them. Avoid typing information you would not share with that provider.

## Build from source

### Prerequisites

- **.NET 10 SDK** with the MAUI workload: `dotnet workload install maui`
- **Android:** the Android SDK (API 36) via Visual Studio or Android Studio, and an emulator or a phone with USB debugging.
- **Windows:** Windows 10 1809+ with the Windows App SDK (installed with the MAUI workload).

### Clone, test, run

~~~powershell
git clone https://github.com/Anantha-Gokula-Raman-J/Lumikeep.git
cd Lumikeep
dotnet test tests/Lumikeep.Core.Tests
dotnet build src/Lumikeep.App -f net10.0-android -t:Run
dotnet build src/Lumikeep.App -f net10.0-windows10.0.19041.0 -t:Run
~~~

### Release builds

~~~powershell
# Android APK (signed with the debug key unless you configure your own keystore)
dotnet publish src/Lumikeep.App -f net10.0-android -c Release -p:AndroidPackageFormat=apk -o dist/android

# Windows, unpackaged and self-contained
dotnet publish src/Lumikeep.App -f net10.0-windows10.0.19041.0 -c Release -p:RuntimeIdentifierOverride=win-x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -o dist/windows
~~~

### Optional gateway

~~~powershell
$env:Gateway__Mode = "Mock"
dotnet run --project gateway/src/AiImageStudio.Gateway --launch-profile http
dotnet test gateway/tests/AiImageStudio.Gateway.Tests
~~~

For live models, set `Gateway:OpenRouterApiKey` and `Gateway:Mode=Live` with `dotnet user-secrets`. The Android emulator reaches the gateway at `http://10.0.2.2:5296`.

## Tests

**352 xUnit tests** (283 core, 69 gateway) give **99.5 % line coverage** of the core library, the face detector and the gateway. 32 of 37 files are at 100 %. The [coverage report](docs/COVERAGE.md) lists every file, the bugs the tests found, and why each of the 23 remaining lines is unreachable from a real scenario.

The tests act like a user rather than poking at internals. They cover:

- 52 everyday chat requests through the full loop, from typed text to an accepted edit;
- editing sessions: every slider, look, crop, rotation, layer action and export format, with undo and redo;
- real-world files: all eight EXIF orientations, huge, truncated and damaged images;
- the privacy guard against image bytes, base64, URIs, paths and forged content blocks;
- each AI transport's request shape, error mapping, timeouts and failover, using a fake HTTP handler, so no network or key is needed;
- the self-hosted gateway, running in-process, with the app talking to it over HTTP.

~~~powershell
dotnet test tests/Lumikeep.Core.Tests --settings coverage.runsettings --collect:"XPlat Code Coverage"
dotnet test gateway/tests/AiImageStudio.Gateway.Tests --settings coverage.runsettings --collect:"XPlat Code Coverage"
~~~

Optional live tests against real models only call a model when you set `LUMIKEEP_LIVE=1` and configure a key.

## Project structure

~~~text
src/
  Lumikeep.Core/     Engine (SkiaSharp ops), Analysis, Document, Commands, Ai (transports, planner, privacy guard), Storage, Settings
  Lumikeep.Vision/   YuNet face detector on ONNX Runtime
  Lumikeep.App/      .NET MAUI app: Home, Editor, Chat, Settings, theme and platform services
tests/               xUnit scenario and unit tests for Lumikeep.Core and Lumikeep.Vision
gateway/             Optional ASP.NET Core text-only gateway and its tests
specs/               Module specs: entry points, data flows, edge cases, history
docs/                Coverage report, README images and demo video
.github/workflows/   CI: tests and coverage on every push
.claude/             Agents and skills used to design, build, audit and test the app
~~~

## How it works under the hood

~~~text
 Photo (stays on device)
   │  ImageAnalyzer + YuNet faces          DocumentState.DescribeForAi()
   ▼                                        ▼
 "size 1200x900; landscape; exposure balanced; warm cast; subject 4% middle left; …"  + layer list
   │
   ├─► PrivacyGuard: blocks image bytes, base64, data/file/content URIs, local paths, image content blocks
   ▼
 AI service (text only): OpenAI │ Claude │ Gemini │ OpenRouter │ OpenAI-compatible │ gateway │ on-device planner
   │  tool calls, e.g. adjust_exposure{stops:0.4}, replace_background{mode:"blur"}
   ▼
 CommandRegistry.Validate ─► EditorController.ExecuteAsync (on device) ─► "Keep the AI changes?"  Accept / Reject
~~~

Before changing code, read [CLAUDE.md](CLAUDE.md) and the [specification index](specs/index.md).

## Current scope and limitations

- Android and Windows only; no iOS, macOS or web build yet.
- Styles, subject selection and object erase are on-device image processing, not generative AI. Light and colour edits work well on real photos. Subject selection works best on plain backgrounds and can cut into the subject on busy ones, and the artistic styles suit some photos far better than others. Lumikeep does not generate new images.
- The on-device scene summary is heuristic. It only reports people when the face model finds a face, but its other guesses (landscape, object, general photo) can be off. It only guides the assistant's choice of values; nothing is applied until you accept.
- Online assistant quality depends on the model you choose. The on-device assistant understands common requests only.
- Release builds are not store-signed; see the install notes above.

## Contributing

Bug reports, documentation fixes and focused pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md). Never include API keys or personal photos in issues or screenshots.

## License

Lumikeep is available under the [MIT License](LICENSE). It uses only MIT and Apache-2.0 components: .NET MAUI, SkiaSharp, ONNX Runtime, the YuNet face model (MIT) and Open Sans (Apache-2.0). Design tokens are adapted from Astryx (MIT). See [third-party notices](THIRD_PARTY_NOTICES.md).

### Photo credits

The photos in the screenshots, before-and-after images and demo are public domain (CC0 1.0), from Wikimedia Commons. They are not part of the app.

- [Road by a colorful forest](https://commons.wikimedia.org/wiki/File:Road_by_a_colorful_forest_(Unsplash).jpg) by Blake Wheeler (blakesox), via Unsplash.
- [Domestic shorthair cat portrait in grass](https://commons.wikimedia.org/wiki/File:Domestic_shorthair_cat_portrait_in_grass.jpg) by Marko Milivojevic, via Pixnio.
- [Yangdong Village 02](https://commons.wikimedia.org/wiki/File:Yangdong_Village_02.jpg) by Bernard Gagnon (a recent-project thumbnail in the dark-mode home screenshot).
