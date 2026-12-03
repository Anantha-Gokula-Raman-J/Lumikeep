# settings-ui spec
Source: `src/Lumikeep.App/Pages/SettingsPage.cs` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
Settings in a centred 680 px column with heading-level section labels. **AI service**: a list card of providers (OpenAI, Anthropic, Google Gemini, OpenRouter, Other provider, Self-hosted gateway, On-device only), each a radio row with a "Key saved" / "Set up" badge; under it a detail card for the selected provider: base URL (Custom/Gateway), API key (save/remove, key-type detection), model (suggested chips + free model ID entry), Test connection. **Privacy** (never use online AI switch + commitments), **Editing** (working resolution), **About** (licences). One primary button per card.

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `SettingsPage()` | `SettingsPage.cs:46` | build sections |
| `ProviderRow(p)` | `SettingsPage.cs:218` | one radio row with badge |
| `Select(mode)` | `SettingsPage.cs:254` | change provider, then sync |
| `SyncRows` / `SyncDetail` / `SyncModels` | `SettingsPage.cs:265` / `:280` / `:309` | badges, detail boxes, model chips |
| `SaveModel` / `SaveUrl` | `SettingsPage.cs:337` / `:347` | persist model ID / base URL |
| `SaveKeyAsync` / `UseDetectedAsync` | `SettingsPage.cs:356` / `:379` | store key; move a key pasted under the wrong provider |
| `TestAsync` | `SettingsPage.cs:390` | gateway `/health` or a one-message request |
| `Field(entry)` (internal) | `SettingsPage.cs:201` | bordered input, also used by the editor's text panel |

## 3. Data Flows
- Provider: `row tap -> Select -> AppSettings.Update(mode) -> SyncRows -> SyncDetail -> SyncModels`
- Key: `Save key -> AiProviders.Detect (mismatch -> "Use for X" box) -> AppSettings.SetKeyAsync -> SecureStorage -> field cleared -> badge "Key saved"`
- Model: `chip | Use model -> AiProviders.Allows -> AppSettings.Update(model)`
- Test: `Test connection -> AppServices.CurrentTransport -> GatewayTransport.HealthAsync | IChatTransport.CompleteAsync -> result label`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `Select` | switch provider | `AiMode mode` |
| `SaveKeyAsync` | validate + store key | — |
| `TestAsync` | verify the configured AI path | — |

## 5. Edge Cases
- `_loading` guard prevents events from overwriting settings while populating.
- "Never use online AI" disables provider rows and hides key/URL/model boxes.
- Keys are never displayed after saving.
- A key whose prefix belongs to another provider (`sk-ant-`, `sk-or-`, `AIza`, `sk-`) shows "This looks like a X key" with "Use for X".
- OpenRouter/Gateway: only free models are offered; direct providers accept any valid ID (note explains billing).
- Test shows which model answered and whether failover happened; gateway test shows mode, server key presence and "text only".

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial settings page; centred column | all |
| 2026-12-03 | no-vcs | Redesign: provider list + detail card, key detection, model chips/ID, base URL for other providers | all |
| 2026-12-03 | no-vcs | `Field` shared with the editor text panel | `Field` |
