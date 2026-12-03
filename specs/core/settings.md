# settings spec
Source: `src/Lumikeep.Core/Settings/AppSettings.cs` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
`AppSettings` keeps non-secret preferences as JSON (`lumikeep.settings`) in an `IKeyValueStore` (MAUI Preferences in the app) and secrets in an `ISecretStore` (MAUI SecureStorage: Android Keystore / Windows DPAPI). One API key per provider (OpenAI, Anthropic, Gemini, OpenRouter, Custom) plus the gateway token, and one model per provider. The provider catalog is `Ai/AiProviders.cs` (`core/ai.md`). OpenRouter and the gateway are free-only; direct providers accept any well-formed model ID (billed to the user's own account). `MemoryStore` serves tests.

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `LoadAsync()` | `AppSettings.cs:87` | startup (`AppServices.InitAsync`); v1 migration |
| `Update(mode, localOnly, gatewayUrl, model, workingResolution, customBaseUrl)` | `AppSettings.cs:151` | Settings page; `model` applies to the current mode |
| `SecretName(mode)` | `AppSettings.cs:63` | `openrouter_api_key` (kept from v1), `gateway_token`, `{mode}_api_key` |
| `ModelFor(mode)` / `Model` | `AppSettings.cs:70` / `:50` | saved model or the provider default |
| `HasKey(mode)` / `IsReady(mode)` | `AppSettings.cs:76` / `:79` | badges, Home status, setup banner |
| `KeyAsync(mode)` / `SetKeyAsync(mode, key)` | `AppSettings.cs:126` / `:131` | transports read keys lazily; Settings saves them |
| `SetApiKeyAsync` / `SetGatewayTokenAsync` | `AppSettings.cs:141` / `:143` | current-mode shortcuts |
| `EffectiveMode`, `Provider`, `Models`, `CustomBaseUrl` | `AppSettings.cs:47`–`:48` | `LocalOnly` forces Offline |

## 3. Data Flows
- Startup: `HomePage.OnAppearing -> AppServices.InitAsync -> AppSettings.LoadAsync -> (migrate v1 "model" -> OpenRouter/Gateway) -> SafeSecret per provider -> Save`
- Change: `SettingsPage -> AppSettings.Update | SetKeyAsync -> Save -> PropertyChanged -> TransportFactory.Current (next request)`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `LoadAsync` | read prefs, drop paid models where free-only, detect stored keys | — |
| `Update` | change + persist | optional named values |
| `SetKeyAsync` | store/remove one provider's key | `AiMode mode, string? key` |
| `IsReady` | Custom needs endpoint + model; Gateway a valid URL; others a key | `AiMode mode` |

## 5. Edge Cases
- Saved paid or unknown model for OpenRouter/Gateway → reset to the first free default (test `Settings_keep_secrets_out_of_prefs_and_drop_paid_models`).
- Model IDs: non-empty, ≤ 120 chars, no whitespace (`AiProviders.Allows`); invalid IDs are ignored.
- Unknown saved mode name → ignored (`Enum.IsDefined`); corrupt JSON → defaults.
- Custom base URL must be https, or http only to localhost / 127.0.0.1 / 10.0.2.2 / ::1 (`AiProviders.ChatEndpoint`).
- Keys are never written to prefs or shown again; UI only shows whether one is stored.
- Secure storage failures (e.g. Windows without credentials) are caught → treated as "no key".
- Default gateway URL: `http://10.0.2.2:5296` on the Android emulator, `http://localhost:5296` otherwise; cleartext only for those hosts (`Platforms/Android/Resources/xml/network_security_config.xml`).
- Working resolution clamped to 1024–6000 px.
- The in-memory `MemoryStore` lives in the test project (`tests/Lumikeep.Core.Tests/TestUtil.cs`), not in the shipped library; `AppSettings.Models` removed as unused.

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial settings | all |
| 2026-12-03 | no-vcs | Direct providers (OpenAI, Anthropic, Gemini, Custom): per-provider keys and models, v1 migration, readiness | `LoadAsync`, `Update`, `SetKeyAsync`, `KeyAsync`, `ModelFor`, `HasKey`, `IsReady`, `SecretName` |
| 2026-12-04 | no-vcs | `MemoryStore` moved to tests; unused `Models` removed | `AppSettings` |
