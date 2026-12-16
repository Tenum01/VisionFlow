using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VisionFlow.Actions;
using VisionFlow.Capture;
using VisionFlow.Engine;

namespace VisionFlow.Configuration;

internal sealed record TargetSettings(string ProcessName, string Title, string? ClassName = null)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint handle, StringBuilder buffer, int length);

    public static TargetSettings? Identify(WindowTarget target)
    {
        if (!target.IsValid()) return null;
        var buffer = new StringBuilder(256);
        if (GetClassName(target.Handle, buffer, buffer.Capacity) == 0) return null;
        try
        {
            using var process = Process.GetProcessById((int)target.ProcessId);
            var name = process.ProcessName;
            return target.IsValid() ? new(name, target.Title, buffer.ToString()) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException)
        {
            // An inaccessible or closed process cannot be positively identified.
            return null;
        }
    }

    public WindowTarget? FindUnique()
    {
        WindowTarget? result = null;
        foreach (var window in WindowTarget.EnumerateWindows().Where(w => w.Title == Title))
        {
            var candidate = Identify(window);
            if (candidate == null) return null;
            if (!string.Equals(candidate.ProcessName, ProcessName, StringComparison.OrdinalIgnoreCase) ||
                ClassName != null && ClassName != candidate.ClassName) continue;
            if (result != null) return null;
            result = window;
        }
        return result;
    }
}

internal sealed record ExecutionSettings(bool ForegroundOnly = false, int? CycleLimit = null,
    InputMode InputMode = InputMode.Background, int ScanIntervalMs = 100);

// One bit per pixel, most significant bit first. Each row starts on a byte boundary.
internal sealed record ImageMask(int Width, int Height, byte[] Bits)
{
    internal bool Valid => Width > 0 && Height > 0 && Bits != null &&
        ((Width + 7L) / 8) * Height == Bits.LongLength;
}

internal sealed record ProjectImage(string Name, string Path, ImageRule Rule)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImageMask? Mask { get; init; }
}
internal sealed record ProjectGroup(string Name, GroupRule Rule, bool Collapsed = false, int? ListIndex = null);

// Images retain display order and their own values before group inheritance.
internal sealed record ProjectSettings(int SchemaVersion, string Name, ProjectImage[] Images, ProjectGroup[] Groups)
{
    public TargetSettings? Target { get; init; }
    public ExecutionSettings Execution { get; init; } = new();
}
