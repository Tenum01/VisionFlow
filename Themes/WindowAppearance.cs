using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using VisionFlow.Capture;

namespace VisionFlow.Themes;

internal static class WindowAppearance
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);

    public static void Apply(Window window)
    {
        if (WindowChrome.GetWindowChrome(window) == null)
            WindowChrome.SetWindowChrome(window, new WindowChrome
            {
                CaptionHeight = 42, GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(window.ResizeMode == ResizeMode.NoResize ? 0 : 5),
                UseAeroCaptionButtons = false
            });
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            int rounded = 2;
            DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 33, ref rounded, sizeof(int));
        }
    }

    // Hide the HWND without ending a WPF ShowDialog loop or changing its owner.
    public static bool ShowSelection(Window dialog, Window owner)
    {
        var hidden = new Stack<nint>();
        try
        {
            for (Window? current = owner; current != null; current = current.Owner)
            {
                var hwnd = new WindowInteropHelper(current).Handle;
                if (!CaptureInterop.IsWindowVisible(hwnd)) continue;
                SetVisible(hwnd, false);
                hidden.Push(hwnd);
            }
            return dialog.ShowDialog() == true;
        }
        finally
        {
            while (hidden.TryPop(out var hwnd)) SetVisible(hwnd, true);
            if (owner.IsVisible && owner.IsEnabled) owner.Activate();
        }
    }

    private static void SetVisible(nint hwnd, bool show)
    {
        const uint keepBoundsAndOrder = 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0200;
        if (!SetWindowPos(hwnd, 0, 0, 0, 0, 0, keepBoundsAndOrder | (show ? 0x0040u : 0x0080u)))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    public static void Place(Window window, System.Drawing.Rectangle bounds)
    {
        using var pixels = new WindowTarget.PhysicalPixels();
        if (!SetWindowPos(new WindowInteropHelper(window).Handle, 0, bounds.X, bounds.Y,
            bounds.Width, bounds.Height, 0x0014))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
}
