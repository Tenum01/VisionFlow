using System.Runtime.InteropServices;
using OpenCvSharp;
using VisionFlow.Capture;

namespace VisionFlow.Vision;

// One per inspection cycle. The caller retains the CaptureFrame through the last match.
internal sealed class VisionFrame : IDisposable
{
    internal CaptureFrame Source { get; }
    private readonly Mat color = new();
    private Mat? edges, enhanced;
    private Rect edgeRegion;

    private VisionFrame(CaptureFrame source) => Source = source;

    public static VisionFrame Create(CaptureFrame source)
    {
        if (!MemoryMarshal.TryGetArray(source.Pixels, out var bytes))
            throw new InvalidOperationException("캡처 배열에 접근할 수 없습니다.");

        // Pin just for conversion, respecting a possible offset in the rented buffer.
        var pin = GCHandle.Alloc(bytes.Array, GCHandleType.Pinned);
        try
        {
            using var bgra = Mat.WrapPixelData(source.Height, source.Width, MatType.CV_8UC4,
                pin.AddrOfPinnedObject() + bytes.Offset, source.Stride);
            var frame = new VisionFrame(source);
            try
            {
                Cv2.CvtColor(bgra, frame.color, ColorConversionCodes.BGRA2BGR);
                return frame;
            }
            catch { frame.Dispose(); throw; }
        }
        finally { pin.Free(); }
    }

    internal Mat GetRegion(Rect region, Comparison method)
    {
        if (method is not (Comparison.Edge or Comparison.EnhancedEdge))
            return color.SubMat(region);

        // Gradients must not depend on the title bar or pixels outside the search area.
        if (edgeRegion != region)
        {
            edges?.Dispose();
            enhanced?.Dispose();
            edges = enhanced = null;
            edgeRegion = region;
        }
        using var area = color.SubMat(region);
        var pixels = method == Comparison.Edge
            ? edges ??= MakeEdges(area, false)
            : enhanced ??= MakeEdges(area, true);
        return pixels.SubMat(new Rect(0, 0, region.Width, region.Height));
    }

    internal static Mat MakeEdges(Mat pixels, bool enhance)
    {
        using var gray = new Mat();
        Cv2.CvtColor(pixels, gray, ColorConversionCodes.BGR2GRAY);
        var result = new Mat();
        try
        {
            // Lower gradient thresholds retain dim contours without changing their positions.
            Cv2.Canny(gray, result, enhance ? 25 : 50, enhance ? 75 : 150);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public void Dispose()
    {
        enhanced?.Dispose();
        edges?.Dispose();
        color.Dispose();
    }
}
