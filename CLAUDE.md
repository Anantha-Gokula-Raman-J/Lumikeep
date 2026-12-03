# Lumikeep

On-device AI photo editor in .NET MAUI (Android + Windows). Photos never leave the device; the AI receives only text and drives the editor through validated commands. Architecture: `ARCHITECTURE.md`. Specs: `specs/index.md`.

<!-- spec-builder:start -->
## Specs first
1. Before reading any source for a task, open `specs/index.md` and the matching spec's Entry Points and Data Flows.
2. Read source only for the methods those sections name, by line range.
3. When a source change affects a spec, update that spec's affected sections and append a History row in the same change.
<!-- spec-builder:end -->

## Harness: Lumikeep photo editor

**Goal:** design, build, privacy-audit and emulator-test Lumikeep changes with spec-first agents.

**Trigger:** for any Lumikeep feature, fix, command, UI, AI or build/test request, use the `lumikeep-orchestrator` skill. Simple questions can be answered directly.

**Change history:**
| Date | Change | Target | Reason |
| --- | --- | --- | --- |
| 2026-12-01 | First built with Harness v2 | all | - |
| 2026-12-01 | Specs wired into agents and skills; Windows UIA/DPI-aware QA scripts; audit regex narrowed to HTTP calls | agents, maui-build-test, privacy-boundary-audit | spec-builder integration; QA findings |
| 2026-12-02 | Stale-APK recovery, picker multi-select and phone AI tab notes | maui-build-test | QA: app ran an old Core library after a locked-file build failure |
| 2026-12-02 | winopen.ps1 (Win32 Open dialog), wintap prefers Buttons, YuNet face-model check | maui-build-test | Windows QA could not open a photo or press Back |
| 2026-12-03 | Direct API-key providers (OpenAI, Anthropic, Gemini, custom), UI redesign, Android scroll fix | specs core/ai, core/settings, app/* | user request: not OpenRouter-only; hierarchy redesign |
| 2026-12-04 | Gateway E2E tests run in-process (no env var); coverage runsettings and CI workflow | maui-build-test, .github/workflows | coverage work |
