using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VisionFlow.Capture;
using VisionFlow.Themes;
using RectI = System.Drawing.Rectangle;

namespace VisionFlow.Views;

internal sealed class WindowPicker : Window
{
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint GetTopWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    internal bool ShowAll { get; init; }
    internal static RectI Desktop => new(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
    private readonly Border edge = new() { BorderThickness = new Thickness(3), BorderBrush = Brushes.Gold };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    internal WindowTarget? Result { get; private set; }

    public WindowPicker()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = Topmost = true;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromArgb(2, 0, 0, 0));
        Cursor = Cursors.Cross;
        Content = new Canvas { Children = { edge } };
        Loaded += (_, _) =>
        {
            using var pixels = new WindowTarget.PhysicalPixels();
            WindowAppearance.Place(this, new(GetSystemMetrics(76), GetSystemMetrics(77),
                GetSystemMetrics(78), GetSystemMetrics(79)));
            timer.Start();
        };
        timer.Tick += Update;
        Closed += (_, _) => { timer.Stop(); timer.Tick -= Update; };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) DialogResult = false; };
        MouseRightButtonUp += (_, _) => DialogResult = false;
        MouseLeftButtonUp += (_, _) =>
        {
            Update(this, EventArgs.Empty);
            if (Result != null) DialogResult = true;
        };
    }

    private void Update(object? sender, EventArgs e)
    {
        Result = null;
        edge.Visibility = Visibility.Hidden;
        using var pixels = new WindowTarget.PhysicalPixels();
        if (!Actions.InputInterop.GetCursorPos(out var point)) return;
        var seen = new HashSet<nint>();
        for (var h = GetTopWindow(0); h != 0 && seen.Add(h); h = GetWindow(h, 2))
        {
            if (!CaptureInterop.IsWindowVisible(h) || WindowTarget.FromHandle(h) is not { } t ||
                t.ProcessId == Environment.ProcessId || t.IsMinimized ||
                t.IsCloaked || (!ShowAll && !t.IsTaskWindow)) continue;
            if (CaptureInterop.DwmGetWindowAttribute(h, 9, out var b, 16) != 0 ||
                !RectI.FromLTRB(b.Left, b.Top, b.Right, b.Bottom).Contains(point)) continue;
            if (string.IsNullOrWhiteSpace(t.Title)) continue;
            var a = PointFromScreen(new(b.Left, b.Top));
            var z = PointFromScreen(new(b.Right, b.Bottom));
            Canvas.SetLeft(edge, a.X);
            Canvas.SetTop(edge, a.Y);
            edge.Width = z.X - a.X;
            edge.Height = z.Y - a.Y;
            edge.Visibility = Visibility.Visible;
            Result = t;
            return;
        }
    }
}
