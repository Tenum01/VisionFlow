using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace VisionFlow.Capture;

// Screen bounds are physical pixels, including negative monitor origins.
internal readonly record struct CaptureCoordinates(Rectangle FrameBounds, Rectangle ClientBounds)
{
    public static CaptureCoordinates Read(WindowTarget target)
    {
        using var scope = new WindowTarget.PhysicalPixels();
        var origin = Point.Empty;
        if (!CaptureInterop.GetClientRect(target.Handle, out var client) ||
            !CaptureInterop.ClientToScreen(target.Handle, ref origin))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        const uint ExtendedFrameBounds = 9;
        Marshal.ThrowExceptionForHR(CaptureInterop.DwmGetWindowAttribute(target.Handle,
            ExtendedFrameBounds, out var bounds, Marshal.SizeOf<CaptureInterop.Rect>()));
        return new(Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom),
            new Rectangle(origin.X, origin.Y, client.Right, client.Bottom));
    }

    public Point ClientToScreen(Point point) => point + (Size)ClientBounds.Location;
    public Point ScreenToClient(Point point) => point - (Size)ClientBounds.Location;
    public Point ClientToFrame(Point point) => ClientToScreen(point) - (Size)FrameBounds.Location;
    public Point FrameToClient(Point point) => ScreenToClient(point + (Size)FrameBounds.Location);

    public Point RoiToFrame(Rectangle clientRoi, Point relative)
    {
        if (!new Rectangle(Point.Empty, ClientBounds.Size).Contains(clientRoi) ||
            !new Rectangle(Point.Empty, clientRoi.Size).Contains(relative))
            throw new ArgumentOutOfRangeException(nameof(clientRoi));
        return ClientToFrame(relative + (Size)clientRoi.Location);
    }

    // Use the displaying WPF visual's DPI, not the captured window's DPI.
    public static int DipToPixel(double dip, double dpi) =>
        dpi > 0 ? checked((int)Math.Round(dip * dpi / 96)) : throw new ArgumentOutOfRangeException(nameof(dpi));

    public static double PixelToDip(int pixel, double dpi) =>
        dpi > 0 ? pixel * 96.0 / dpi : throw new ArgumentOutOfRangeException(nameof(dpi));
}
