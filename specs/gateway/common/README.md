# gateway — module spine
Source: `gateway/` (ASP.NET Core, namespace `AiImageStudio.Gateway`) | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## Responsibility
Optional text-only server that keeps the OpenRouter key off devices, enforces free-only models, per-client quotas and failover, and rejects any image-like payload (server-side privacy guard). Reused unchanged from the TomatoStudio reference project (same `/v1/chat` contract as Lumikeep's `GatewayTransport`). Tests: `gateway/tests` (69 xUnit tests, including scenario tests that validate mock plans against the app's command registry).

## Submodules
| Spec | Summary |
|---|---|
| `api.md` | endpoints, failover, mock/live upstream, privacy guard |

## Cross-module flows
`core/ai GatewayTransport.CompleteAsync -> POST /v1/chat -> PrivacyGuard.Inspect -> Failover.RunAsync -> IChatUpstream (Mock | OpenRouter)`.

## Calls into other modules
None (independent process). Shared contract only.
