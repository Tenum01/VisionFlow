using System.Drawing;
using System.Runtime.InteropServices;
using OpenCvSharp;
using VisionFlow.Capture;
using VisionFlow.Vision;
using Xunit;

namespace VisionFlow.Tests;

public sealed class RecognitionTests : IDisposable
{
    private readonly TestWindow window = new();
    private readonly ImageMatcher matcher = new();
    private readonly CaptureFrame frame;
    private readonly byte[] pixels = new byte[8 * 8 * 4];

    public RecognitionTests()
    {
        var bounds = new Rectangle(0, 0, 24, 8);
        frame = new CaptureFrame(window.Target, new(bounds, bounds), TimeSpan.Zero, 1, 1);
        MemoryMarshal.AsMemory(frame.Pixels).Span.Clear();
        new Random(122).NextBytes(pixels);
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        pixels[3] = 0;
    }

    private MatchResult Inspect(Rectangle? region = null, double threshold = .9)
    {
        using var mat = Mat.WrapPixelData(8, 8, MatType.CV_8UC4, pixels);
        using var template = ImageTemplate.Create(mat);
        using var vision = VisionFrame.Create(frame);
        return matcher.Match(vision, template, region, threshold);
    }

    [Fact]
    public void MaskedUniformArea_IsMissEvenAtZeroThreshold()
    {
        var result = Inspect(new Rectangle(0, 0, 8, 8), 0);
        Assert.Equal(MatchStatus.NotFound, result.Status);
        Assert.Null(result.Score);
        Assert.Null(result.ClientCenter);
    }

    [Fact]
    public void TwoMatchesAfterUniformPixels_ReturnsFirstLocation()
    {
        var data = MemoryMarshal.AsMemory(frame.Pixels).Span;
        for (int y = 0; y < 8; y++)
        {
            var row = pixels.AsSpan(y * 32, 32);
            row.CopyTo(data[(y * frame.Stride + 32)..]);
            row.CopyTo(data[(y * frame.Stride + 64)..]);
        }
        var result = Inspect();
        Assert.Equal(MatchStatus.Matched, result.Status);
        Assert.Equal(new Rectangle(8, 0, 8, 8), result.ClientArea);
    }

    [Fact]
    public void BadRegion_IsAnErrorNotAMiss()
    {
        Assert.Equal(MatchStatus.InvalidRegion, Inspect(new Rectangle(1, 0, 24, 8)).Status);
        Assert.Equal(MatchStatus.InvalidTemplate, Inspect(new Rectangle(0, 0, 7, 8)).Status);
    }

    public void Dispose()
    {
        matcher.Dispose();
        frame.Dispose();
        window.Dispose();
    }
}
