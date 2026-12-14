using System.Buffers;
using System.Runtime.InteropServices;
using Windows.Graphics.DirectX;

namespace VisionFlow.Capture;

internal enum CaptureStatus
{
    Ready, TimedOut, Inactive, Minimized, TargetClosed, Resizing, BlackFrame, Stopped
}

internal readonly record struct CaptureResult(CaptureStatus Status, CaptureFrame? Frame = null);

// One owner per inspection cycle. Borrowers finish reading before the owner disposes.
internal sealed class CaptureFrame : IDisposable
{
    private IMemoryOwner<byte>? buffer;
    public WindowTarget Target { get; }
    public CaptureCoordinates Coordinates { get; }
    public int Width => Coordinates.FrameBounds.Width;
    public int Height => Coordinates.FrameBounds.Height;
    public int Stride => checked(Width * 4);
    public DirectXPixelFormat PixelFormat => DirectXPixelFormat.B8G8R8A8UIntNormalized;
    public TimeSpan Timestamp { get; }
    public long Sequence { get; }
    public long Generation { get; }
    internal bool IsDisposed => buffer == null;
    public ReadOnlyMemory<byte> Pixels => Storage;

    private Memory<byte> Storage =>
        (buffer ?? throw new ObjectDisposedException(nameof(CaptureFrame))).Memory[..checked(Stride * Height)];

    internal CaptureFrame(WindowTarget target, CaptureCoordinates coordinates,
        TimeSpan timestamp, long sequence, long generation)
    {
        Target = target;
        Coordinates = coordinates;
        Timestamp = timestamp;
        Sequence = sequence;
        Generation = generation;
        buffer = MemoryPool<byte>.Shared.Rent(checked(Stride * Height));
    }

    internal bool HasBlackClient()
    {
        var area = Coordinates.ClientBounds;
        var start = Coordinates.ClientToFrame(System.Drawing.Point.Empty);
        var pixels = MemoryMarshal.Cast<byte, uint>(Pixels.Span);
        // DWM can paint the rounded corners even on an entirely black client.
        // Ignore only the four corner squares, never the full perimeter.
        const int SizeFrame = 32, PaddedBorder = 92;
        var dpi = CaptureInterop.GetDpiForWindow(Target.Handle);
        int border = CaptureInterop.GetSystemMetricsForDpi(SizeFrame, dpi)
            + CaptureInterop.GetSystemMetricsForDpi(PaddedBorder, dpi);
        int corner = Math.Min(border, (Math.Min(area.Width, area.Height) - 1) / 2);
        for (int y = 0; y < area.Height; y++)
        {
            int inset = y < corner || y >= area.Height - corner ? corner : 0;
            var row = pixels.Slice((start.Y + y) * Width + start.X + inset, area.Width - 2 * inset);
            foreach (var pixel in row)
                if ((pixel & 0x00FFFFFF) != 0)
                    return false;
        }
        return true;
    }

    public void Dispose() => Interlocked.Exchange(ref buffer, null)?.Dispose();
}
