using System.Drawing;
using System.IO;
using System.Media;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisionFlow.Capture;

namespace VisionFlow.Actions;

internal static class MediaActions
{
    public static async Task PlayAsync(SoundStep step, CancellationToken stop)
    {
        using var player = new SoundPlayer(step.Path);
        player.Load();
        stop.ThrowIfCancellationRequested();
        if (!step.Wait) { player.Play(); return; }
        using var registration = stop.Register(player.Stop);
        await Task.Run(player.PlaySync, stop);
        stop.ThrowIfCancellationRequested();
    }

    public static void Save(CaptureFrame frame, ScreenshotStep step, Rectangle? search)
    {
        var size = frame.Coordinates.ClientBounds.Size;
        var region = step.Area switch
        {
            CaptureArea.Window => new Rectangle(0, 0, frame.Width, frame.Height),
            CaptureArea.Search => search ?? new Rectangle(Point.Empty, size),
            CaptureArea.Custom => step.Custom ?? throw new ArgumentException("저장 영역을 지정하세요."),
            _ => throw new ArgumentOutOfRangeException(nameof(step))
        };
        if (step.Area != CaptureArea.Window)
        {
            if (region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0 ||
                region.X > size.Width - region.Width || region.Y > size.Height - region.Height)
                throw new ArgumentOutOfRangeException(nameof(step));
            region.Location = frame.Coordinates.ClientToFrame(region.Location);
        }
        int stride = checked(region.Width * 4);
        byte[] pixels = new byte[checked(region.Height * stride)];
        for (int y = 0; y < region.Height; y++)
            frame.Pixels.Span.Slice((region.Y + y) * frame.Stride + region.X * 4, stride)
                .CopyTo(pixels.AsSpan(y * stride));
        var bitmap = BitmapSource.Create(region.Width, region.Height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Open(step.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }
}
