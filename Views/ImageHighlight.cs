using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VisionFlow.Capture;
using VisionFlow.Themes;
using RectI = System.Drawing.Rectangle;

namespace VisionFlow.Views;

internal sealed class ImageHighlight : Window
{
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint h, int index);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint h, int index, nint value);
    private readonly DispatcherTimer timeout = new();
    private readonly Border outline = new() { BorderBrush = Brushes.Red, BorderThickness = new Thickness(2) };

    internal ImageHighlight()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = ShowInTaskbar = IsHitTestVisible = false;
        Topmost = AllowsTransparency = true;
        Background = Brushes.Transparent;
        Content = outline;
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLongPtrW(h, -20, GetWindowLongPtrW(h, -20) | 0x08000020);
        };
        timeout.Tick += (_, _) => Clear();
        Closed += (_, _) => timeout.Stop();
    }

    internal void Clear()
    {
        timeout.Stop();
        if (IsVisible) Hide();
    }

    internal void Display(WindowTarget target, RectI area, int ms)
    {
        Clear();
        if (!target.IsValid() || target.IsMinimized) return;
        var coords = CaptureCoordinates.Read(target);
        area.Offset(coords.ClientBounds.Location);
        new WindowInteropHelper(this).EnsureHandle();
        WindowAppearance.Place(this, area);
        Show();
        timeout.Interval = TimeSpan.FromMilliseconds(ms);
        timeout.Start();
    }
}
