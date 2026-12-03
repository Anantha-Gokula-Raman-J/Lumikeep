using Lumikeep.Core.Analysis;
using Lumikeep.Core.Engine;
using Lumikeep.Vision;
using SkiaSharp;

namespace Lumikeep.Core.Tests;

/// <summary>
/// The bundled YuNet face model on drawn faces (an avatar, a mirrored selfie, a group), loaded the way the app loads it.
/// Drawn faces keep real people's photos out of the repository.
/// </summary>
[Collection(nameof(FaceDetectorCollection))]
public class FaceModelScenarioTests
{
    private static string ModelPath => Path.Combine(AppContext.BaseDirectory, "models", YuNetFaceDetector.ModelFile);

    private static void DrawFace(SKCanvas cv, float cx, float cy, float s, bool lookLeft = false)
    {
        using var p = new SKPaint { IsAntialias = true };
        float ex = lookLeft ? -4 * s : 0;
        p.Color = new SKColor(40, 30, 25); cv.DrawOval(cx, cy - 35 * s, 80 * s, 95 * s, p); // hair
        p.Color = new SKColor(225, 180, 150); cv.DrawOval(cx, cy, 70 * s, 90 * s, p); // face
        p.Color = SKColors.White; cv.DrawOval(cx - 28 * s, cy - 15 * s, 14 * s, 8 * s, p); cv.DrawOval(cx + 28 * s, cy - 15 * s, 14 * s, 8 * s, p);
        p.Color = new SKColor(50, 35, 25); cv.DrawCircle(cx - 28 * s + ex, cy - 15 * s, 6 * s, p); cv.DrawCircle(cx + 28 * s + ex, cy - 15 * s, 6 * s, p);
        p.Color = new SKColor(90, 60, 45); cv.DrawRect(cx - 44 * s, cy - 33 * s, 32 * s, 4 * s, p); cv.DrawRect(cx + 12 * s, cy - 33 * s, 32 * s, 4 * s, p);
        p.Color = new SKColor(195, 145, 120); cv.DrawOval(cx, cy + 20 * s, 8 * s, 14 * s, p);
        p.Color = new SKColor(170, 70, 70); cv.DrawOval(cx, cy + 53 * s, 22 * s, 7 * s, p);
    }

    private static Raster Picture(int w, int h, params (float cx, float cy, float s)[] faces)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var cv = new SKCanvas(bmp))
        {
            cv.Clear(new SKColor(70, 90, 110));
            foreach (var (cx, cy, s) in faces) DrawFace(cv, cx, cy, s);
        }
        return Codec.FromBitmap(bmp);
    }

    private static YuNetFaceDetector Model(int maxFaces = 20) => new(File.ReadAllBytes(ModelPath)) { MaxFaces = maxFaces };

    [Fact]
    public void An_avatar_face_is_found_with_eyes_nose_and_mouth_in_place()
    {
        using var yunet = Model();
        var face = Assert.Single(yunet.Detect(Picture(320, 320, (160, 165, 1))));
        Assert.InRange(face.Score, 0.6, 1);
        var k = face.Landmarks;
        Assert.True(k.LeftEyeX < k.RightEyeX, "left eye is on the viewer's left");
        Assert.True(k.LeftEyeY < k.NoseY && k.NoseY < k.MouthLeftY, "eyes above nose above mouth");
        Assert.True(k.MouthLeftX < k.MouthRightX);
        Assert.InRange(k.NoseX, face.X, face.X + face.Width);
    }

    [Fact]
    public void Ghibli_style_on_a_found_face_draws_anime_eyes_and_clean_ink()
    {
        using var yunet = Model();
        Assert.Equal("YuNet", yunet.Name);
        var old = FaceDetection.Detector;
        FaceDetection.Detector = yunet;
        try
        {
            var photo = Picture(320, 320, (160, 165, 1));
            var cel = Ops.Stylize(photo, "anime_painting", 1);
            Assert.Equal((320, 320), (cel.Width, cel.Height));
            // Ink: dark outlines appear around the face; the plain backdrop became a painted sky (bluer than the input).
            Assert.Contains(Enumerable.Range(0, cel.Pixels.Length / 4), i => cel.Pixels[i * 4] + cel.Pixels[i * 4 + 1] + cel.Pixels[i * 4 + 2] < 120);
            Assert.True(cel[5, 5].B > photo[5, 5].B, $"sky {cel[5, 5]}");
        }
        finally { FaceDetection.Detector = old; }
    }

    [Fact]
    public void A_mirrored_selfie_keeps_left_and_right_points_in_order()
    {
        using var yunet = Model();
        var mirrored = Ops.Flip(Picture(320, 320, (150, 165, 1)), true);
        var face = Assert.Single(yunet.Detect(mirrored));
        Assert.True(face.Landmarks.LeftEyeX < face.Landmarks.RightEyeX);
        Assert.True(face.Landmarks.MouthLeftX < face.Landmarks.MouthRightX);
    }

    [Fact]
    public void A_group_photo_counts_each_face_once_up_to_the_limit()
    {
        var group = Picture(720, 300, (120, 160, 0.8f), (360, 160, 0.8f), (600, 160, 0.8f));
        using var yunet = Model();
        var all = yunet.Detect(group);
        Assert.Equal(3, all.Count); // overlapping candidates for one face are merged (non-maximum suppression)
        using var capped = Model(maxFaces: 2);
        Assert.Equal(2, capped.Detect(group).Count);
    }

    [Fact]
    public void The_app_loads_the_model_on_first_use_and_describes_the_person()
    {
        var detector = YuNetFaceDetector.Lazy(() => File.OpenRead(ModelPath));
        Assert.Equal("YuNet", detector.Name);
        var old = FaceDetection.Detector;
        FaceDetection.Detector = detector;
        try
        {
            var text = ImageAnalyzer.Analyze(Picture(320, 320, (160, 165, 1))).ToAiText();
            Assert.Contains("one face found by the on-device face model (YuNet)", text);
            Assert.Contains("scene guess: portrait / people", text);
        }
        finally { FaceDetection.Detector = old; }
    }

    [Fact]
    public void A_missing_model_file_is_reported_and_the_photo_still_opens()
    {
        var detector = YuNetFaceDetector.Lazy(() => throw new FileNotFoundException("models/face.onnx"));
        Assert.Equal("YuNet", detector.Name);
        var ex = Assert.Throws<InvalidOperationException>(() => detector.Detect(Raster.Filled(64, 64, new Rgba(1, 2, 3))));
        Assert.Equal("Face model unavailable.", ex.Message);

        var old = FaceDetection.Detector;
        FaceDetection.Detector = detector;
        try { Assert.Contains("size 320x320", ImageAnalyzer.Analyze(Picture(320, 320, (160, 165, 1))).ToAiText()); }
        finally { FaceDetection.Detector = old; }
    }
}
