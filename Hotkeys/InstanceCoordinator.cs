using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Interop;

namespace VisionFlow.Hotkeys;

internal sealed class InstanceCoordinator : IDisposable
{
    private static readonly string Scope = UserScope();

    private static string UserScope()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return @"Local\VisionFlow." + identity.User!.Value;
    }

    private readonly string marker;
    private readonly int message;
    private readonly HwndSource source;
    private readonly nint handle;
    private readonly Mutex owner;
    private readonly Action<string> receive;
    private readonly Action elected;
    private bool leader;
    private int state;
    internal bool Leader => leader;
    internal int Available { get; private set; }

    internal void Publish(int mask)
    {
        Available = mask;
        Send("Status");
    }

    private delegate bool EnumCallback(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, nint data);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetProp(nint window, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint RemoveProp(nint window, string name);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(nint window, int id, nint w, nint l);

    internal InstanceCoordinator(nint handle, string path, Action<string> receive, Action elected)
    {
        this.handle = handle;
        this.receive = receive;
        this.elected = elected;
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant()));
        marker = Scope + "." + Convert.ToHexString(hash);
        message = RegisterWindowMessage(marker);
        if (message == 0) throw new InvalidOperationException("공통 단축키 메시지 등록 실패");
        source = HwndSource.FromHwnd(handle)!;
        owner = new Mutex(false, marker);
        source.AddHook(Receive);
    }

    // UI thread owns the mutex until the registering window closes.
    internal void Tick(bool running, bool editing)
    {
        int next = 1 | (running ? 2 : 0) | (editing ? 4 : 0);
        bool first = state == 0;
        if (state != next)
        {
            if (!SetProp(handle, marker, next)) throw new Win32Exception();
            state = next;
        }
        if (leader) return;
        try { leader = owner.WaitOne(0); }
        catch (AbandonedMutexException) { leader = true; }
        if (leader) elected();
        else if (first) Send("Query");
    }

    internal static EventWaitHandle? TryForeground()
    {
        var lease = new EventWaitHandle(false, EventResetMode.ManualReset, Scope + ".Foreground", out bool acquired);
        if (acquired) return lease;
        lease.Dispose();
        return null;
    }

    private static readonly string[] Commands = ["Start", "Stop", "Pause", "Resume", "Settings", "Query", "Status"];

    internal void Send(string command)
    {
        var windows = new List<nint>();
        bool anyRunning = false;
        EnumWindows((window, _) =>
        {
            int flags = (int)GetProp(window, marker);
            if (flags != 0)
            {
                windows.Add(window);
                anyRunning |= (flags & 2) != 0;
            }
            return true;
        }, 0);
        var active = GetAncestor(GetForegroundWindow(), 3); // GA_ROOTOWNER
        bool capture = (command is "Start" or "Stop" or "Pause") && (GetProp(active, marker) & 4) != 0;
        if (!capture && command == "Pause" && !anyRunning) command = "Resume";
        int code = Array.IndexOf(Commands, command);
        if (command == "Status") code |= Available << 8;
        foreach (var window in windows)
        {
            if (capture && window != active) continue;
            if (!PostMessage(window, message, code, handle) && GetProp(window, marker) != 0)
                System.Diagnostics.Trace.TraceWarning($"단축키 전달 실패 {Marshal.GetLastWin32Error()}");
        }
    }

    private nint Receive(nint hwnd, int id, nint code, nint sender, ref bool handled)
    {
        int index = (int)code & 255;
        if (id == message && index < Commands.Length && GetProp(sender, marker) != 0)
        {
            handled = true;
            string command = Commands[index];
            if (command == "Query")
            {
                if (leader) Publish(Available);
            }
            else
            {
                if (command == "Status") Available = ((int)code >> 8) & 7;
                receive(command);
            }
        }
        return 0;
    }

    public void Dispose()
    {
        source.RemoveHook(Receive);
        RemoveProp(handle, marker);
        if (leader) owner.ReleaseMutex();
        owner.Dispose();
    }
}
