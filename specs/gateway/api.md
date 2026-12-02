# api spec
Source: `gateway/src/AiImageStudio.Gateway` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
Minimal API. `Mode=Mock` uses a deterministic keyword planner (no key, no network); `Mode=Live` forwards to OpenRouter. Config in `appsettings.json` (`Gateway` section); the key lives in user-secrets (`Gateway:OpenRouterApiKey`). Environment variables override (e.g. `Gateway__Mode=Mock`).

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `GET /health` | `Program.cs:26` | status, mode, `apiKeyConfigured`, `acceptsImages:false` |
| `GET /v1/models` | `Program.cs:47` | free catalog |
| `GET /v1/usage` | `Program.cs:53` | per-client usage (`X-Client-Id`) |
| `POST /v1/chat` | `Program.cs:70` | `{model, messages, tools}` → `{model, requestedModel, fallbackUsed, attempts, message, finishReason, usage}` |
| `Failover.RunAsync` | `Failover.cs:64` | per-model timeout, identical context, cooldown |
| `Failover.Candidates` | `Failover.cs:36` | free-only candidate order |
| `PrivacyGuard.Inspect` | `PrivacyGuard.cs:25` | server-side text-only check |
| `OpenRouterUpstream.CompleteAsync` / `MockUpstream.CompleteAsync` | `Upstream.cs:26` / `:102` | upstreams |

## 3. Data Flows
- Chat: `POST /v1/chat -> PrivacyGuard.Inspect -> UsageTracker.TryConsume -> Failover.Candidates -> Failover.RunAsync -> IChatUpstream.CompleteAsync -> response with attempts`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `POST /v1/chat` | one model round with failover | JSON body, headers `X-Client-Id`, optional bearer |
| `GET /health` | liveness + mode | — |

## 5. Edge Cases
- Error codes: `privacy_violation`, `payload_too_large`, `paid_model_not_allowed`, `quota_exhausted`, `rate_limited`, `invalid_api_key`, `model_timeout`, `empty_response`, `upstream_unavailable`, `unauthorized` (mapped by `ChatTransportBase.MapHttpError` in the app).
- Gateway total budget 100 s < app timeout 120 s.
- Run locally for the Android emulator at `http://10.0.2.2:5296`: `$env:Gateway__Mode="Mock"; dotnet run --project gateway/src/AiImageStudio.Gateway --launch-profile http`.
- Verified end to end with Lumikeep (`tests/.../GatewayE2ETests.cs`, set `LUMIKEEP_GATEWAY_URL`).

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Imported from TomatoStudio gateway; spec created | all |
