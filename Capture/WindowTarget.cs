using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using static VisionFlow.Capture.CaptureInterop;

namespace VisionFlow.Capture;

internal sealed class WindowTarget
{
    private readonly uint threadId;
    public nint Handle { get; }
    public uint ProcessId { get; }
    public string Title { get; }
    public bool IsMinimized => IsIconic(Handle);
    public bool IsForeground => GetForegroundWindow() == Handle;

    private WindowTarget(nint handle, uint thread, uint process)
    {
        Handle = handle;
        threadId = thread;
        ProcessId = process;
        var title = new StringBuilder(512);
        GetWindowText(handle, title, title.Capacity);
        Title = title.ToString();
    }

    public bool IsCloaked => GetCloaked(Handle, 14, out int value, sizeof(int)) == 0 && value != 0;

    public bool IsTaskWindow
    {
        get
        {
            const int extendedStyle = -20, noActivate = 0x08000000, toolWindow = 0x80, appWindow = 0x40000;
            int flags = GetWindowLongW(Handle, extendedStyle);
            return (flags & noActivate) == 0 && ((flags & toolWindow) == 0 || (flags & appWindow) != 0);
        }
    }

    public bool IsValid() =>
        GetWindowThreadProcessId(Handle, out var process) == threadId && process == ProcessId;

    public static WindowTarget? FromHandle(nint handle)
    {
        var thread = GetWindowThreadProcessId(handle, out var process);
        return thread == 0 || GetAncestor(handle, 2) != handle ? null : new(handle, thread, process);
    }

    public static WindowTarget? FromPoint(Point screenPixel)
    {
        using var scope = new PhysicalPixels();
        return FromHandle(GetAncestor(WindowFromPoint(screenPixel), 2));
    }

    public static IReadOnlyList<WindowTarget> EnumerateWindows()
    {
        var windows = new List<WindowTarget>();
        if (!EnumWindows((handle, _) =>
        {
            if (IsWindowVisible(handle) && FromHandle(handle) is { Title.Length: > 0 } target)
                windows.Add(target);
            return true;
        }, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return windows;
    }

    internal readonly ref struct PhysicalPixels
    {
        private readonly nint previous;

        public PhysicalPixels()
        {
            previous = SetThreadDpiAwarenessContext(-4); // Per-monitor v2, scoped to synchronous queries.
            if (previous == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Dispose()
        {
            if (SetThreadDpiAwarenessContext(previous) == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
