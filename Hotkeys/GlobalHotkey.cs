using System.Runtime.InteropServices;
using System.Windows.Interop;
using VisionFlow.Configuration;
using VisionFlow.ViewModels;

namespace VisionFlow.Hotkeys;

internal sealed class GlobalHotkey : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);

    private readonly HwndSource source;
    private readonly Action<string> pressed;
    private readonly Dictionary<Hotkey, int> ids = [];
    private readonly Dictionary<int, string> actions = [];
    private int serial = 100;

    internal GlobalHotkey(nint handle, Action<string> pressed)
    {
        source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("창을 찾을 수 없습니다.");
        this.pressed = pressed;
        source.AddHook(Receive);
    }

    public int Apply(HotkeySettings settings, Action<string> report)
    {
        Hotkey[] keys = [settings.Start, settings.Pause, settings.Stop];
        string[] names = ["Start", "Pause", "Stop"];
        if (keys.Distinct().Count() != keys.Length) throw new ArgumentException("단축키가 중복되었습니다.");
        foreach (var entry in ids.Keys.Except(keys).ToArray()) Remove(entry);
        actions.Clear();
        int mask = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            if (!ids.TryGetValue(key, out int id))
            {
                id = ++serial;
                if (!RegisterHotKey(source.Handle, id, (uint)key.Modifiers | 0x4000, (uint)key.Key))
                {
                    int error = Marshal.GetLastWin32Error();
                    var reason = error == 1409 ? "다른 프로그램에서 사용 중입니다." : $"Windows 오류 {error}";
                    report($"{SettingsViewModel.Label(key)} 등록 실패 · {reason} 환경설정에서 단축키를 변경하세요.");
                    continue;
                }
                ids.Add(key, id);
            }
            actions.Add(id, names[i]);
            mask |= 1 << i;
        }
        return mask;
    }

    private nint Receive(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && actions.TryGetValue((int)wParam, out var name))
        {
            handled = true;
            pressed(name);
        }
        return 0;
    }

    private void Remove(Hotkey key)
    {
        if (ids.Remove(key, out int id)) UnregisterHotKey(source.Handle, id);
    }

    public void Dispose()
    {
        foreach (var key in ids.Keys.ToArray()) Remove(key);
        actions.Clear();
        source.RemoveHook(Receive);
    }
}
