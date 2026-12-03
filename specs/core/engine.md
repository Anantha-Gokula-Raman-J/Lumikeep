# engine spec
Source: `src/Lumikeep.Core/Engine` | Language: C# | Commit: no-vcs | Generated: 2026-12-01

## 1. Overview
Pure pixel engine. `Raster` buffers are never mutated after creation; every `Ops` call returns a new buffer, which makes snapshot undo cheap and parallel work safe. Heavy loops use `Parallel.For`. `Codec` wraps SkiaSharp (MIT) for decode/encode and text rasterization. No MAUI dependency.

## 2. APIs and Use Cases
| API | Entry point (file:line) | Use case |
|---|---|---|
| `Codec.Decode(bytes, maxSide)` | `Codec.cs:14` | open photos (EXIF orientation, sampled decode, 20000 px limit) |
| `Codec.Encode(raster, format, quality)` | `Codec.cs:86` | export / project PNGs (JPEG flattened on white) |
| `Codec.RenderText(...)` | `Codec.cs:105` | `add_text` layers |
| `Codec.ToBitmap` / `FromBitmap` | `Codec.cs:78` / `:54` | canvas display / Skia interop |
| Tonal: `Brightness`, `Contrast`, `Exposure`, `Saturation`, `Vibrance`, `Warmth`, `Tint`, `ColorBalance`, `Shadows`, `Highlights` | `Ops.cs:57`–`:127` | adjust commands |
| `ColorGrade(r, preset, intensity)` | `Ops.cs:184` | 12 presets in `ColorGradePresets` |
| `AutoEnhance(r, strength)` | `Ops.cs:213` | percentile levels + grey-world WB + vibrance |
| `Blur`, `Sharpen`, `Denoise`, `Vignette` | `Ops.cs:257`, `:343`, `:364`, `:139` | detail/effects |
| Geometry: `CropNormalized`, `Resize`, `Rotate`, `Flip`, `FitWithin`, `AspectRect` | `Ops.Geometry.cs:6`, `:40`, `:111`, `:180`, `:102`, `:226` | transform commands, previews |
| `Composite(w, h, inputs, bg)` | `Ops.Composite.cs:8` | canvas, export, thumbnails |
| `BlendMasked`, `ApplyAlphaMask`, `LinearGradient`, `Flatten`, `FeatherMask` | `Ops.Composite.cs:57`, `:76`, `:84`, `:101`, `:104` | region edits, cut-outs, backgrounds |
| `SegmentSubject(r)` | `Ops.Smart.cs:11` | subject selection, background tools, analysis |
| `Inpaint(r, mask)` | `Ops.Smart.cs:188` | erase object, blur-background prefill |
| `Stylize(r, style, strength)` | `Ops.Smart.cs:279` | 9 on-device styles in `Styles` |
| `CelAnime(r, layout?, face?)` | `Ops.Ghibli.cs:37` | `anime_painting` style ("Ghibli-like" requests): cel regions, ink, anime eyes, painted sky |
| `ParsePortrait(r)` → `PortraitParse` | `Ops.Ghibli.cs:91` | on-device subject, plain-background test, layout, face points (face model first, else estimate), all model faces (`Faces`, `FaceModel`, `FaceModelRan` = the model ran, so an empty `Faces` means none), region map (style + analyzer) |
| `FaceDetection.Detector` / `TryDetect(r)` / `IFaceDetector` | `FaceDetection.cs:23` | optional on-device face model installed by the app (YuNet in `src/Lumikeep.Vision`); null result = not installed or failed |
| `PickMainFace(faces, layout)` | `Ops.Ghibli.cs:127` | face inside the portrait head, else the largest (width ≥ 4 %) |
| `DetectPortraitLayout(mask)` | `Ops.Ghibli.cs:142` | head-and-shoulders from silhouette width profile (needs a neck) |
| `EstimateFaceLandmarks(r, layout)` | `Ops.Face.cs:12` | heuristic 5 face points (eye valleys with position prior, mouth row); null when implausible |
| `PaintedSky(w, h)` / `DrawFace` | `Ops.Ghibli.cs:441` / `:601` | procedural sky with cumulus; anime eyes, brows, nose, mouth at face points |
| `AnimePainting(r)` | `Ops.Anime.cs:11` | soft painted gradient look; fallback for B&W photos that are not portraits |
| `Kuwahara(r, radius)` / `PosterizeLuma(r, levels)` | `Ops.Anime.cs:195` / `:179` | painterly smoothing / hue-preserving posterise |
| `PortraitSubjectMask(r)` | `Ops.Anime.cs:93` | flood-fill background mask for portraits that touch the frame |

## 3. Data Flows
- Open photo: `Codec.Decode -> Oriented -> Ops.FitWithin -> Ops.Resize -> BoxShrink`
- Region edit: `Ops.<op> -> Ops.BlendMasked -> Mask.Resized`
- Subject detection: `SegmentSubject -> FitWithin -> KMeans -> Otsu -> LargestComponent -> FillHoles -> Mask.Resized -> FeatherMask -> Blur`
- Erase: `Inpaint -> InpaintLevel (recursive coarse-to-fine, Jacobi diffusion)`
- Cartoon style: `Stylize -> Cartoon -> PosterizeLuma / Saturation / Denoise / Blur / Edges`
- Anime (cel): `Stylize("anime_painting") -> CelAnime -> FitWithin(1024) -> ParsePortrait (Kuwahara x2 -> PortraitSubjectMask -> BackgroundIsPlain -> DetectPortraitLayout -> FaceDetection.TryDetect (YuNet) -> PickMainFace | EstimateFaceLandmarks (no model) -> PortraitRegions -> ModeFilter) -> tone field (face oval simplified) -> CelMono | CelColor -> PaintedSky (plain or B&W background) -> InkLines (region borders + DoG, specks removed) -> DrawFace -> Resize -> keep source alpha`
- B&W non-portrait fallback: `CelAnime -> AnimePainting`
- Anime painting: `Stylize -> AnimePainting -> FitWithin(1024) -> Kuwahara -> Blur -> (mono) PortraitSubjectMask + Ramp/GradientMap | (colour) Vibrance/Saturation/Highlights/Warmth -> PosterizeLuma (45 %) -> highlight bloom -> DoG line art -> Resize -> keep source alpha`
- Export: `Ops.Composite -> Codec.Encode -> (Jpeg) Ops.Flatten`

## 4. Entry Points
| Entry point (method) | Usage summary | Input parameters |
|---|---|---|
| `Codec.Decode` | bytes → oriented raster ≤ maxSide | `byte[] bytes, int maxSide` |
| `Codec.Encode` | raster → file bytes | `Raster, ImageFormat, int quality` |
| `Ops.SegmentSubject` | heuristic subject mask | `Raster` |
| `Ops.Inpaint` | fill masked area from surroundings | `Raster, Mask` |
| `Ops.Composite` | source-over layer stack | `int w, int h, IEnumerable<CompositeInput>, Rgba? bg` |
| `Ops.Stylize` | artistic style | `Raster, string style, double strength` |
| `Ops.AutoEnhance` | statistics-driven fix | `Raster, double strength` |

## 5. Edge Cases
- Inputs are never mutated; test "Operations_never_mutate_their_input" (`tests/.../EngineTests.cs`).
- Corrupt/empty/>20000 px files → `EngineException` with a readable message (`Codec.cs:16`–`:22`).
- SkiaSharp cannot draw into unpremultiplied surfaces → `FromBitmap` converts via `PeekPixels().ReadPixels` (`Codec.cs:54`); drawing into an Unpremul canvas crashed the test host.
- Subject mask edges: upsample first, then contrast-sharpen (×4) and feather ≤ side/900 (`Ops.Smart.cs` end of `SegmentSubject`); feathering the 256 px mask before upsampling made subjects look blurred.
- Nothing distinct found (coverage < 1 %) → centred ellipse fallback (`Ops.Smart.cs:73`).
- Inpainting treats partly covered coarse pixels as holes (threshold 0) so hole colour cannot bleed.
- Masks of a different size are resized in `BlendMasked`, `ApplyAlphaMask`, `Composite`.
- Unknown preset/style → `EngineException` (registry rejects these first).
- Never posterise per channel on photos: near-grey JPEG pixels round to different levels per channel → purple/green blotches (seen on a B&W portrait). Use `PosterizeLuma`.
- Generic `SegmentSubject` models the background from all borders, so a portrait whose body touches the bottom/sides loses the body; `PortraitSubjectMask` floods from the top and upper sides instead (falls back when < 8 % is reachable).
- Cel anime regions are heuristic: hair = dark pixels flooded from the top of the head; clothes = dark pixels below a V-shaped collar line (the shadowed neck is not clothing); a 4-pass rim fix stops a skin-coloured halo around dark hair/clothes. Face points come from the YuNet face model when the app installed it, else from a heuristic; without a face the style falls back to photo lines (which looked like "goggles" on a stern portrait).
- When a face model is installed and ran, its answer is trusted: no face found means no anime face is drawn (the heuristic is only the fallback when no model is installed or it throws). `FaceDetection.Detector` is process-wide; tests that set it run in a non-parallel collection (`FaceDetectorTests`).
- `DetectPortraitLayout` requires a neck (narrower than the head) so ellipses and blobs are not called portraits.
- `AnimePainting` is an on-device approximation, not a generative model; B&W photos get an invented gentle palette (subject warm, background sky).
- 90° rotations are exact; other angles zoom slightly to avoid empty corners (`RotateFree` `Ops.Geometry.cs:150`).
- Removed as unused: per-channel `Ops.Posterize` (see the rule above), `Ops.Resize(Mask, ...)`, `Raster.Clone`. `Ramp` clamps its stop search instead of an unreachable fallback.

## 6. History
| Date | Commit | Change | Affected methods |
|---|---|---|---|
| 2026-12-01 | no-vcs | Initial engine, ported design from TomatoStudio ENGINE spec to C# | all |
| 2026-12-01 | no-vcs | Fixed premul conversion crash; crisper subject mask edges; stackalloc moved out of loop | `FromBitmap`, `SegmentSubject`, `InpaintLevel` |
| 2026-12-02 | no-vcs | anime_painting style, Kuwahara, PosterizeLuma, PortraitSubjectMask; cartoon/watercolor/pop/oil use luma posterise | `Stylize`, `Cartoon`, `Watercolor`, new Ops.Anime.cs |
| 2026-12-02 | no-vcs | anime_painting now CelAnime (regions, cel tones, ink, anime eyes, painted sky); ParsePortrait, DetectPortraitLayout, EstimateFaceLandmarks | new Ops.Ghibli.cs, Ops.Face.cs, `Stylize` |
| 2026-12-02 | no-vcs | Optional on-device face model hook (`IFaceDetector`, `FaceDetection`); ParsePortrait uses model faces first, exposes `Faces`/`FaceModel` | new FaceDetection.cs, `ParsePortrait`, `PickMainFace` |
| 2026-12-03 | no-vcs | `PortraitParse.FaceModelRan`, so the analyzer can tell "model found no face" from "no model" | `ParsePortrait` |
| 2026-12-04 | no-vcs | Dead code removed (per-channel Posterize, mask Resize, Raster.Clone, Ramp fallback) after coverage review | `Ops.Smart`, `Ops.Geometry`, `Ops.Anime.Ramp`, `Raster` |
