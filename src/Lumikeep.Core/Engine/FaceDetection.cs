namespace Lumikeep.Core.Engine;

/// <summary>A face found by an on-device face model. Box and points are fractions of the image size.</summary>
public sealed record DetectedFace(double X, double Y, double Width, double Height, double Score, FaceLandmarks Landmarks);

/// <summary>On-device face detector (e.g. YuNet through ONNX Runtime). Pixels stay in process; nothing is sent anywhere.</summary>
public interface IFaceDetector
{
    /// <summary>Short name shown in the AI text, e.g. "YuNet".</summary>
    string Name { get; }

    /// <summary>Faces in <paramref name="image"/>, largest first. Must not throw for ordinary images.</summary>
    IReadOnlyList<DetectedFace> Detect(Raster image);
}

/// <summary>
/// Optional face model used by <see cref="Ops.ParsePortrait(Raster, PortraitLayout?, FaceLandmarks?)"/> and the image analyzer.
/// Core stays model-free: the app (or a test) installs a detector here. Without one, face points are estimated
/// from the portrait silhouette (<see cref="Ops.EstimateFaceLandmarks"/>).
/// </summary>
public static class FaceDetection
{
    public static IFaceDetector? Detector { get; set; }

    /// <summary>Faces from the installed detector; null when no detector is installed or it failed (callers fall back).</summary>
    public static IReadOnlyList<DetectedFace>? TryDetect(Raster image)
    {
        var d = Detector;
        if (d is null) return null;
        try { return d.Detect(image); }
        catch { return null; }
    }
}
