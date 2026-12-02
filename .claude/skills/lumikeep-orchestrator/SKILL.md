---
name: lumikeep-orchestrator
description: Orchestrates Lumikeep (on-device .NET MAUI AI photo editor) work end to end - design, implement, privacy audit, build and emulator QA. Use for any feature, fix, new editor command, UI change, AI/transport change or release build of Lumikeep, including follow-ups such as "re-run QA", "update the feature", "fix what the audit found", "only rebuild Android", "improve the previous result". Not for plain questions about the code (answer directly) or for harness retrospectives (use harness:evolve).
---
# Lumikeep orchestrator

**Execution mode:** subagent delegation, mixed with direct work. Each phase hands one result to the next and no agents need to talk to each other, so named persistent agents or workflows are not needed.

## Phase 0: context
- Read `specs/index.md`. If `_workspace/` exists and the request is a partial re-run ("only QA", "fix audit findings"), run only that phase. If it is a new request, move `_workspace/` to `_workspace_<yyyyMMdd-HHmm>/` and start over.

## Phase 1: design (maui-architect)
Skip for a change inside one method. Otherwise call `Agent(subagent_type: "maui-architect")` with the request. Output: `_workspace/01_architect_design.md`.

## Phase 2: implement (maui-engineer)
`Agent(subagent_type: "maui-engineer")` with the design path. The engineer runs `.claude/skills/maui-build-test/scripts/build.ps1 -Target core` before handing off. Output: code + `_workspace/02_engineer_changes.md`.

## Phase 3: verify (both in one message, in parallel)
- `Agent(subagent_type: "privacy-auditor")` -> `_workspace/03_privacy_audit.md`
- `Agent(subagent_type: "qa-tester")` -> `_workspace/04_qa_report.md`

## Phase 4: fix loop
If the audit has findings or QA has failures, send them back to the engineer (Phase 2) once, then re-run Phase 3. Stop after two loops and report what is still open.

## Data passing
Files in `_workspace/` named `{phase}_{agent}_{artifact}.md`. Final deliverables are the source tree and specs.

## Error handling
- Retry a failed agent once; then continue without it and state the gap in the final report.
- Do not retry quota, auth or permission failures; report them, with the time the limit resets if known.
- Never fill in an agent's judgement you did not see.

## Test scenarios
- Normal: "Add a vignette command" -> architect adds `apply_vignette` to the design -> engineer adds catalog entry, controller dispatch, offline planner rule, test, spec History -> audit clean -> QA shows the vignette in the Adjust panel and via chat "add a soft vignette".
- Error: emulator not booted -> qa-tester records the deploy failure; orchestrator runs `scripts/emulator.ps1 -Start` once, then re-runs QA; if it still fails, report it.
