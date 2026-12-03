# ai spec
Source: `src/Lumikeep.Core/Ai` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
Turns a chat message into validated local commands. Each round sends **text only**: system prompt + document metadata + on-device image understanding + trimmed conversation (with tool calls/results). The model can only answer with tool calls, which run through `EditorController`. Providers are listed in `AiProviders` and built by `TransportFactory`: `OpenAiCompatibleTransport` (OpenAI, Gemini `/v1beta/openai/`, any OpenAI-compatible base URL, user key), `AnthropicTransport` (native Messages API over raw HTTP, user key), `OpenRouterTransport` (user key, free models, failover), `GatewayTransport` (`/v1/chat`, key on server), `OfflinePlanner` (keyword planner, also last-resort fallback). `PrivacyGuard` inspects every outbound payload. Depends on `commands`, `analysis`, `document`.

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `AssistantService.SendAsync(text)` | `AssistantService.cs:113` | one user turn (≤ 6 rounds, ≤ 12 tool calls) |
| `BuildContextAsync()` | `AssistantService.cs:105` | exact system message (also shown in "What the AI sees") |
| `GetImageUnderstandingAsync()` | `AssistantService.cs:91` | cached per revision |
| `Entries`, `Running`, `SentPayloadLog`, `Cancel()`, `Clear()` | `AssistantService.cs:60`–`:65` | UI binding, audit |
| `ToolCallParser.Parse(message)` | `ToolCallParser.cs:14` | OpenAI tool_calls; tolerates object args and calls written in content |
| `OfflinePlanner.CompleteAsync` / `Plan(text)` | `OfflinePlanner.cs:15` / `:78` | offline mode, fallback |
| `OpenRouterTransport.CompleteAsync` | `ChatTransport.cs:132` | free-only, per-model timeout, failover |
| `GatewayTransport.CompleteAsync` / `HealthAsync` | `ChatTransport.cs:186` / `:202` | gateway mode, Settings test |
| `ChatTransportBase.PostJsonAsync` | `ChatTransport.cs:72` | **the only network POST**; runs `PrivacyGuard.AssertTextOnly` |
| `FailoverPolicy` | `ChatTransport.cs:38` | timeouts 30 s/100 s, 5 attempts, 2 min cooldown, retryable codes |
| `PrivacyGuard.AssertTextOnly` / `InspectString` | `PrivacyGuard.cs:45` / `:79` | privacy boundary |
| `AiModels.Defaults` | `AiModels.cs:18` | free model catalog (failover order) |
| `AiProviders.All` / `For` / `Detect` / `Allows` / `ChatEndpoint` | `AiProviders.cs:54`–`:74` | provider catalog, key-prefix detection, model ID rules, base URL rules |
| `TransportFactory.Current()` / `CurrentModel()` / `Label(s)` | `TransportFactory.cs:13` / `:25` / `:28` | pick the transport per mode; status label "{model} · {provider}" |
| `OpenAiCompatibleTransport.CompleteAsync` | `DirectTransports.cs:16` | OpenAI / Gemini / custom; Bearer key; `tool_choice: auto` only with tools |
| `AnthropicTransport.CompleteAsync` | `DirectTransports.cs:63` | Messages API, `max_tokens` 16000, server-side fallbacks on Opus 5.5/Sonnet 5.5/Fable, thinking blocks replayed unchanged |
| `AssistantService.SetupCodes` | `AssistantService.cs:47` | `api_key_missing`, `custom_endpoint_missing` → on-device answer, nothing sent |

## 3. Data Flows
- Turn: `ChatPanel.SendAsync -> AssistantService.SendAsync -> PrivacyGuard.InspectString -> BuildContextAsync -> TrimmedHistory -> IChatTransport.CompleteAsync -> ToolCallParser.Parse -> EditorController.BeginReview -> EditorController.ExecuteAsync(origin: Ai) -> history += tool result -> (repeat) -> final assistant text`
- Network failure: `CompleteAsync throws AiException(retryable|network) -> OfflinePlanner.CompleteAsync -> step "finishing with the on-device planner"`
- OpenRouter: `OpenRouterTransport.CompleteAsync -> FailoverPolicy.Order -> PostJsonAsync -> PrivacyGuard.AssertTextOnly -> HttpClient.SendAsync -> MapHttpError | ChatReply`
- Gateway: `GatewayTransport.CompleteAsync -> PostJsonAsync -> POST {base}/v1/chat -> ChatReply(attempts)`
- Direct key: `TransportFactory.Current -> OpenAiCompatibleTransport | AnthropicTransport -> PostJsonAsync(typedBlocks for Anthropic) -> PrivacyGuard.AssertTextOnly -> HttpClient.SendAsync -> MapHttpError | ChatReply`
- Not set up: `CompleteAsync throws AiException(api_key_missing | custom_endpoint_missing) before any request -> OfflinePlanner.CompleteAsync -> step "X is not set up yet"`
- Offline: `OfflinePlanner.CompleteAsync -> Plan (clause split, keyword rules) | Summarize (tool results)`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `SendAsync` | run a turn; never throws | `string text` |
| `CompleteAsync` (each transport) | one model round | `JsonArray messages, JsonArray tools, string model, CancellationToken` |
| `Plan` | phrase → tool list | `string input` |
| `Parse` | message → `ParsedToolCall[]` | `JsonObject message` |
| `AssertTextOnly` | throw on non-text payload | `JsonNode payload` |

## 5. Edge Cases
- Prompt containing image data → blocked before any request (test `Prompt_with_image_data_is_blocked_before_any_request`).
- Guard blocks: data URIs, base64 runs ≥ 100 chars mixing case+digits, base64 image signatures (`iVBORw0KGgo`, `/9j/`, `UklGR`…), image magic bytes, file/content/blob URIs, local paths, image paths with directories, multi-part `content` arrays, image-like keys. The 400-char threshold let a small PNG through; lowered after a failing test.
- Bare export names like `Lumikeep_….jpg` are allowed.
- Invalid tool calls (unknown tool, bad JSON, out of range) become failed tool results; nothing executes (test `Invalid_tool_calls_fail_safely_and_execute_nothing`).
- Paid model id → `paid_model_not_allowed` even if requested; fallbacks are free only.
- 403/404/429/5xx/timeout/empty reply → next model with **identical messages**; switched model is sticky for the turn and shown as a step.
- Bad key (401) / quota (402) are reported, not hidden by the fallback.
- History trimming never starts inside a tool exchange.
- "Ghibli", "Miyazaki", "anime", "hand-painted" → `apply_style anime_painting` (prompt rule + planner); the reply must call it an on-device approximation.
- Offline planner protects "black and white" / "teal and orange" before splitting on "and"; all planner output passes registry validation (theory test).
- Never log request bodies; `SentPayloadLog` is in-memory only (last 20) for the transparency page.
- Anthropic payloads use typed content blocks; the guard allows only text, tool_use, tool_result, thinking, redacted_thinking and blocks `image`, `document` and any `source` key. Provider-returned thinking blocks are skipped only by reference (`opaque` set), so a forged "thinking" block is still inspected.
- Anthropic `stop_reason: refusal` → `refused` (reported, not retried). Tool ids are sanitised to `[a-zA-Z0-9_-]`; consecutive tool results merge into one user turn.
- Direct providers use the model the user chose (any valid ID); free-only rules apply to OpenRouter and the gateway only.
- Offline planner reads "too X" the right way round: "too bright" darkens (sky -> highlights only), "too harsh / too much contrast" lowers contrast, "too saturated / too vivid" lowers saturation, "too warm / too orange" cools and "too cold / too blue" warms (52-phrase scenario theory in `ChatScenarioTests`).
- `ChatTransportBase.PostJsonAsync` reads the body that `SendAsync` already buffered (`ResponseContentRead`), so the per-model timeout covers the whole response; there is no separate read-timeout path.

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial assistant, transports, planner, guard | all |
| 2026-12-01 | no-vcs | Stricter base64 detection; health text reads `apiKeyConfigured` | `InspectString`, `HealthAsync` |
| 2026-12-01 | no-vcs | Live free-model verification via gateway (LiveTranscriptTests, LUMIKEEP_LIVE=1) | tests only |
| 2026-12-02 | no-vcs | Anime/Ghibli-like requests map to anime_painting (system prompt, planner) | `SystemPrompt`, `OfflinePlanner.Plan` |
| 2026-12-02 | no-vcs | Prompt describes the cel anime result honestly (no generative model; face keeps photo proportions) | `SystemPrompt` |
| 2026-12-03 | no-vcs | Direct API keys: OpenAI, Anthropic (native Messages API), Gemini and any OpenAI-compatible provider; provider catalog; transport factory; typed-block privacy guard; missing setup answers on device | `AiProviders`, `TransportFactory`, `OpenAiCompatibleTransport`, `AnthropicTransport`, `PrivacyGuard.AssertTextOnly`, `AssistantService.SendAsync`, `ChatTransportBase.UserMessage` |
| 2026-12-04 | no-vcs | Planner "too X" phrasing fixed; dead read-timeout branch and unused `ChatEntry.IsUser/IsInfo`, `AiModelInfo.Free` removed; summary reads tool results directly | `OfflinePlanner.Plan`, `OfflinePlanner.Summarize`, `ChatTransportBase.PostJsonAsync`, `ChatEntry` |
