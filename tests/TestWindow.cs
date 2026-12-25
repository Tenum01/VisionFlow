using System.Runtime.InteropServices;
using VisionFlow.Capture;

namespace VisionFlow.Tests;

// Owned by the synchronous test thread. Never shown or used to send input.
internal sealed class TestWindow : IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(int exStyle, string name, string title, int style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint window);

    private readonly nint handle = CreateWindowExW(0, "STATIC", "VisionFlow.Tests", 0, 0, 0, 100, 100, 0, 0, 0, 0);

    public WindowTarget Target => WindowTarget.FromHandle(handle)
        ?? throw new InvalidOperationException("Could not create test window.");

    public void Dispose() => DestroyWindow(handle);
}
