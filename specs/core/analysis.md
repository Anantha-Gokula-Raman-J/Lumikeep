# analysis spec
Source: `src/Lumikeep.Core/Analysis/ImageAnalyzer.cs` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
The product's core idea: **the photo is understood on the device**. `ImageAnalyzer` reads pixels locally (downscaled to ≤ 384 px) and produces `ImageAnalysis`, whose `ToAiText()` is a short text summary (numbers and words). That text, plus layer metadata, is all the AI ever learns about the photo. Deterministic heuristics, no model download. Depends on `engine` (`FitWithin`, `SegmentSubject`, `ParsePortrait`).

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `ImageAnalyzer.Analyze(raster, docW, docH)` | `ImageAnalyzer.cs:67` | AI context each round; `analyze_image` tool; "What the AI sees" page |
| `ImageAnalysis.ToAiText()` | `ImageAnalyzer.cs:42` | text placed in the system message |
| `DescribeStructure` | `ImageAnalyzer.cs:193` | "Structure:" words — plain backdrop, confirmed head-and-shoulders layout, hair/clothing/skin shares, face found + eye height + light direction |
| `ConfirmedLayout` | `ImageAnalyzer.cs:275` | accepts the silhouette layout as a person only if the head is < 60 % of the frame and either the face model found a face (when it ran) or, with no model, the head box of a colour photo is ≥ 15 % skin-coloured |
| `DescribeFaces` | `ImageAnalyzer.cs:296` | face-model words (faces under 4 % wide need score ≥ 0.8): count, position (left/centre/right, top/middle/bottom), size, facing/turned, tilt; up to 4 faces then "plus N smaller faces" |

Measured: exposure (mean, std, clipping), saturation level, warm/cool bias, dominant named colours, focus (Laplacian variance), noise (MAD), skin/sky/greenery shares (skipped for B&W), subject coverage and position, scene guess, structure (layout, regions, face, light), and suggestions.

## 3. Data Flows
- AI context: `AssistantService.GetImageUnderstandingAsync -> EditorController.RenderCompositeAsync(512) -> ImageAnalyzer.Analyze -> AnalyzePixels -> (Hsv, IsSkin, ColorName, LaplacianVariance, NoiseEstimate, Ops.SegmentSubject, SubjectPosition) -> DescribeStructure -> Ops.ParsePortrait (-> FaceDetection.TryDetect) -> ConfirmedLayout -> DescribeFaces -> ImageAnalysis.ToAiText`
- Tool: `EditorController.DispatchAsync("analyze_image") -> RenderCompositeAsync(512) -> ImageAnalyzer.Analyze -> CommandResult{analysis}`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `Analyze` | analyse a (possibly downscaled) composite, report real document size | `Raster full, int? documentWidth, int? documentHeight` |
| `ToAiText` | serialise to compact text | — |

## 5. Edge Cases
- Analysis runs on a 512 px preview, so callers **must pass the real document size** or the summary reports the preview size (bug found on the emulator: "size 512x384" for a 1200×900 photo; fixed `ImageAnalyzer.cs:63`).
- Fully transparent image → "empty canvas" summary, no division by zero (`AnalyzePixels` n == 0 branch).
- Output must never contain pixel data, paths or file names; tests assert no base64 and < 1500 chars (`EngineTests.Analyzer_describes_dark_warm_photo_in_text_only`).
- Results are cached per document revision in `AssistantService` (`AssistantService.cs:89`), so repeated rounds do not re-analyse.
- Black-and-white photos (mean saturation < 0.1): colour tests for skin/sky/greenery are skipped. Before, a B&W portrait on a white wall was reported as "outdoor landscape, sky-like area 68%, skin 0%"; now "portrait / people (black-and-white)" with structure (test `PortraitTests.Analyzer_describes_a_black_and_white_portrait_in_words_only`).
- Structure is words and rounded percentages only (no coordinate lists, no face crops).
- With the YuNet model installed, any photo with a face of width ≥ 4 % counts as people (scene "portrait / people"), not only head-and-shoulders silhouettes; the text says "found by the on-device face model (YuNet)" or "no faces found by the on-device face model". The actor photo: eyes (292,219)/(395,226) by YuNet vs (290,210)/(392,212) measured by eye.
- People need evidence (fixed 2026-12-03). Before, 5 of 8 real CC0 test photos (coffee cup, cat, labrador, aerial forest road, village) were "portrait / people": a silhouette with a narrower top was taken for a head even when YuNet found no face, and skin-coloured pixels above 8 % (wood, coffee, fur, autumn leaves, roofs) triggered the people guess. Now the silhouette must pass `ConfirmedLayout`, the skin-colour guess applies only when no face model ran, and the stat reads "Skin-like colours … (colour only, not a person count)". Without a face model, a mostly skin-coloured photo can still be guessed as people (test `FaceDetectorTests.When_the_model_finds_no_face_a_silhouette_or_skin_colours_do_not_make_people`).
- A large subject on grass (coverage ≥ 25 %) is a "distinct main subject (object, animal or product)", not an "outdoor landscape"; sky above 35 % still means landscape.
- Scene guess is heuristic; wording says "guess"/"likely" so the model treats it as a hint.

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial on-device analyzer | all |
| 2026-12-01 | no-vcs | Report real document size instead of preview size | `Analyze` |
| 2026-12-02 | no-vcs | Structure description (layout, regions, face, light); monochrome handling; portrait subject coverage | `AnalyzePixels`, `DescribeStructure`, `ToAiText` |
| 2026-12-02 | no-vcs | Face-model description (count, position, size, pose); faces make the scene "people" | `DescribeStructure`, new `DescribeFaces` |
| 2026-12-03 | no-vcs | People only with a face-model face or a confirmed silhouette; skin-colour guess only without a model; tiny low-score faces ignored; "Skin-like colours" wording; big subject on grass is a subject | `AnalyzePixels`, `DescribeStructure`, new `ConfirmedLayout`, `DescribeFaces`, `ToAiText` |
