# chat spec
Source: `src/Lumikeep.App/Pages/ChatPanel.cs`, `Pages/AiContextPage.cs` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
Conversational editing. `ChatPanel`: header ("Assistant", status dot + "{model} · {provider}" label, **What the AI sees** link), setup banner when the chosen service has no key ("Add key" opens Settings), body grid holding the message list (user bubble, assistant bubble, compact ✓/✕ step card per local command, error bubble) or the scrollable start screen ("What should change?" + wrapped suggestion chips, toggled by `SyncEmpty`), review bar (**Keep the AI changes? Reject / Accept**), pill composer with Send/Stop. `AiContextPage` shows the on-device understanding text and the exact last request text (or the context that would be sent).

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `ChatPanel()` | `ChatPanel.cs:31` | build UI, bind `AssistantService.Entries` |
| `SendAsync(text)` | `ChatPanel.cs:144` | composer / chip → assistant turn |
| `Refresh` / `RefreshReview` | `ChatPanel.cs:134` / `:140` | mode label, review bar visibility |
| `ChatTemplateSelector.OnSelectTemplate` | `ChatPanel.cs:165` | bubble per role |
| `AiContextPage.OnAppearing` | `AiContextPage.cs:71` | load understanding + payload |

## 3. Data Flows
- Send: `Send/Completed/chip -> ChatPanel.SendAsync -> EditorController.AcceptReview (implicit) -> AssistantService.SendAsync -> Entries (CollectionView) -> TurnFinished -> RefreshReview`
- Review: `Reject -> EditorController.RejectReview -> toast` · `Accept -> EditorController.AcceptReview`
- Transparency: `What the AI sees -> GoToAsync("aicontext") -> AssistantService.GetImageUnderstandingAsync + SentPayloadLog | BuildContextAsync`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `SendAsync` | start a turn | `string? text` |
| `RefreshReview` | show bar only when document changed during the AI turn | — |
| `OnAppearing` (AiContextPage) | render transparency view | — |

## 5. Edge Cases
- While running: input and Send disabled, Stop visible (`AssistantService.Cancel`).
- The review bar appears only if the AI changed the document (`HasPendingReview`).
- Starting a new request implicitly accepts the previous pending turn.
- Long messages wrap with side gutters (48/40 px) — no horizontal overflow.
- Model switch notices are step cards (`ToolName == "model"`).
- Suggestion chips use `FlexLayout.SetShrink(chip, 0)` and no-wrap; the default shrink clipped labels on Android ("Fix the…"). Same rule in editor/layers button rows.
- Input is named "Message" (`SemanticProperties.Description`) so Narrator/TalkBack and UI Automation can find it.

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial chat panel and transparency page | all |
| 2026-12-02 | no-vcs | Chips no longer clipped on Android | `ChatPanel` ctor |
| 2026-12-03 | no-vcs | Header with status dot and model label; setup banner ("Add key"); start screen moved into its own ScrollView (fixes Android stretch overscroll / no scroll) | `ChatPanel` ctor, `Refresh`, `SyncEmpty` |
