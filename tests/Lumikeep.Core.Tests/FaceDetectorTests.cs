using Lumikeep.Core.Analysis;
using Lumikeep.Core.Engine;
using Lumikeep.Vision;

namespace Lumikeep.Core.Tests;

/// <summary><see cref="FaceDetection.Detector"/> is process-wide, so these tests run alone (not alongside other classes).</summary>
[CollectionDefinition(nameof(FaceDetectorCollection), DisableParallelization = true)]
public class FaceDetectorCollection;

/// <summary>On-device face model: YuNet through ONNX Runtime, and how its faces reach the portrait parse and the AI text.</summary>
[Collection(nameof(FaceDetectorCollection))]
public class FaceDetectorTests
{
    private sealed class FakeDetector(Func<Raster, IReadOnlyList<DetectedFace>> detect) : IFaceDetector
    {
        public string Name => "Fake";
        public IReadOnlyList<DetectedFace> Detect(Raster image) => detect(image);
    }

    private static DetectedFace Face(double x, double y, double w, double h)
    {
        double ex = w * 0.3, ey = y + h * 0.4;
        return new DetectedFace(x, y, w, h, 0.95, new FaceLandmarks(
            x + ex, ey, x + w - ex, ey, x + w / 2, y + h * 0.6, x + w * 0.35, y + h * 0.78, x + w * 0.65, y + h * 0.78));
    }

    private static T With<T>(IFaceDetector? detector, Func<T> run)
    {
        var old = FaceDetection.Detector;
        FaceDetection.Detector = detector;
        try { return run(); }
        finally { FaceDetection.Detector = old; }
    }

    private static string ModelPath => Path.Combine(AppContext.BaseDirectory, "models", YuNetFaceDetector.ModelFile);

    [Fact]
    public void YuNet_model_loads_on_device_and_finds_no_face_in_a_landscape()
    {
        Assert.True(File.Exists(ModelPath), "YuNet model is copied next to the tests");
        using var yunet = new YuNetFaceDetector(File.ReadAllBytes(ModelPath));
        var sky = Ops.LinearGradient(320, 200, new Rgba(90, 140, 210), new Rgba(40, 120, 60));
        Assert.Empty(yunet.Detect(sky));
        // Odd sizes and transparency are letterboxed without errors.
        var odd = Raster.Filled(37, 911, new Rgba(200, 180, 160, 0));
        Assert.Empty(yunet.Detect(odd));
    }

    [Fact]
    public void Model_face_points_replace_the_estimate_and_are_described_in_words()
    {
        var src = PortraitTests.GreyPortrait();
        var face = Face(0.32, 0.12, 0.36, 0.28);
        var (parse, text) = With(new FakeDetector(_ => [face]), () =>
            (Ops.ParsePortrait(src), ImageAnalyzer.Analyze(src).ToAiText()));
        Assert.Equal("Fake", parse.FaceModel);
        Assert.Equal(face.Landmarks, parse.Face);
        Assert.Single(parse.Faces);
        Assert.Contains("one face found by the on-device face model (Fake)", text);
        Assert.Contains("large face at top centre", text);
        Assert.Contains("facing the camera", text);
        Assert.DoesNotContain("(estimated)", text);
    }

    [Fact]
    public void Several_faces_are_counted_and_make_the_scene_people()
    {
        var src = Ops.LinearGradient(400, 260, new Rgba(120, 110, 100), new Rgba(60, 70, 80));
        DetectedFace[] faces = [Face(0.10, 0.30, 0.14, 0.22), Face(0.43, 0.28, 0.13, 0.21), Face(0.76, 0.32, 0.12, 0.2)];
        var text = With(new FakeDetector(_ => faces), () => ImageAnalyzer.Analyze(src).ToAiText());
        Assert.Contains("3 faces found by the on-device face model", text);
        Assert.Contains("face at middle left", text);
        Assert.Contains("face at middle right", text);
        Assert.Contains("scene guess: portrait / people", text);
    }

    [Fact]
    public void A_model_with_no_faces_is_trusted_and_a_failing_model_falls_back_to_the_estimate()
    {
        var src = PortraitTests.GreyPortrait();
        var (none, noneText) = With(new FakeDetector(_ => []), () => (Ops.ParsePortrait(src), ImageAnalyzer.Analyze(src).ToAiText()));
        Assert.Null(none.Face);
        Assert.Contains("no faces found by the on-device face model", noneText);

        var broken = With(new FakeDetector(_ => throw new InvalidOperationException("model missing")), () => Ops.ParsePortrait(src));
        Assert.NotNull(broken.Face);      // silhouette estimate
        Assert.Null(broken.FaceModel);
    }

    [Fact]
    public void When_the_model_finds_no_face_a_silhouette_or_skin_colours_do_not_make_people()
    {
        // Head-and-shoulders silhouette with a skin-coloured head, but the face model ran and found nobody
        // (an animal, a statue, a house): not a person.
        var shape = With(new FakeDetector(_ => []), () => ImageAnalyzer.Analyze(PortraitTests.ColorPortrait(new Rgba(214, 168, 140))).ToAiText());
        Assert.DoesNotContain("portrait / people", shape);
        Assert.DoesNotContain("head-and-shoulders portrait", shape);
        Assert.DoesNotContain("(estimated)", shape);
        Assert.Contains("no faces found by the on-device face model", shape);

        // Mostly skin-coloured pixels (wood, coffee, autumn leaves) with a subject in the middle and no face: not people.
        var wood = Ops.LinearGradient(400, 300, new Rgba(205, 150, 115), new Rgba(170, 115, 85));
        var px = wood.Pixels;
        for (int y = 70; y < 230; y++) for (int x = 110; x < 290; x++) { int i = (y * 400 + x) * 4; px[i] = 60; px[i + 1] = 40; px[i + 2] = 30; }
        // Without a model this exact image is still guessed as people from skin colour alone (no better signal there).
        Assert.Contains("portrait / people", ImageAnalyzer.Analyze(wood).ToAiText());
        var woodText = With(new FakeDetector(_ => []), () => ImageAnalyzer.Analyze(wood).ToAiText());
        Assert.DoesNotContain("portrait / people", woodText);
    }

    [Fact]
    public void A_tiny_low_confidence_face_is_not_reported()
    {
        // A 2 %-wide hit at score 0.65 in an aerial photo of flowers is texture, not a person.
        var src = Ops.LinearGradient(400, 300, new Rgba(90, 120, 60), new Rgba(200, 120, 130));
        var weak = new DetectedFace(0.2, 0.5, 0.02, 0.04, 0.65, new FaceLandmarks(0.205, 0.51, 0.215, 0.51, 0.21, 0.52, 0.206, 0.53, 0.214, 0.53));
        var text = With(new FakeDetector(_ => [weak]), () => ImageAnalyzer.Analyze(src).ToAiText());
        Assert.Contains("no faces found by the on-device face model", text);
        Assert.DoesNotContain("portrait / people", text);
        Assert.DoesNotContain("small face", text);
    }

    [Fact]
    public void Turned_and_tilted_faces_are_described()
    {
        var src = Ops.LinearGradient(400, 400, new Rgba(200, 200, 200), new Rgba(150, 150, 150));
        // Nose well to the right of the eye midpoint; right eye lower than the left (clockwise tilt).
        var turned = new DetectedFace(0.3, 0.3, 0.3, 0.3, 0.9, new FaceLandmarks(0.38, 0.40, 0.50, 0.44, 0.50, 0.50, 0.40, 0.55, 0.52, 0.57));
        var text = With(new FakeDetector(_ => [turned]), () => ImageAnalyzer.Analyze(src).ToAiText());
        Assert.Contains("turned toward the viewer's right", text);
        Assert.Contains("tilted", text);
        Assert.Contains("clockwise", text);
    }
}
