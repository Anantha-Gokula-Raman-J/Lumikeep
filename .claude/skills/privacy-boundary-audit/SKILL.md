---
name: privacy-boundary-audit
description: Checklist and script to prove Lumikeep never sends image data off the device (pixels, base64, masks, thumbnails, file/content paths). Use after changes to AI transports, the assistant loop, on-device image analysis, the document description, export or logging.
---
# Privacy boundary audit

Read `specs/core/ai.md` and `specs/core/analysis.md` first; open source only for the methods they name.

Lumikeep's promise: the AI receives only text - the user's instruction, tool schemas, layer metadata and the on-device analysis summary (numbers and words). Run `scripts/audit.ps1`, then check by reading:

1. **One network path.** Every outbound HTTP call goes through `ChatTransportBase.PostJsonAsync`, which calls `PrivacyGuard.AssertTextOnly` first. Grep for HTTP send calls in `src/` (the audit script does this); any caller outside `ChatTransport.cs` is a finding.
2. **Document description.** `DocumentState.DescribeForAi` and `ImageAnalysis.ToAiText` output only ids, names, sizes, numbers and words. No byte arrays, no paths, no file names of the user's photo.
3. **Tool results.** `CommandResult.ToJson` never includes raster data or full paths (export returns a bare file name).
4. **Logging.** Prompts and request bodies are not logged.
5. **Tests.** `tests/Lumikeep.Core.Tests/AiTests.cs` (Privacy_guard_*) cover data URIs, base64 blobs, image magic bytes, file/content URIs, image paths and multi-part content.

A finding states file:line, the leak path, and a fix.
