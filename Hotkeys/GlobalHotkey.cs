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

    // Keep the old bindings until every new chord is acquired, including swaps.
    public void Apply(HotkeySettings settings)
    {
        Hotkey[] keys = [settings.Start, settings.Pause, settings.Stop];
        if (keys.Distinct().Count() != keys.Length) throw new ArgumentException("단축키가 중복되었습니다.");
        var added = new List<Hotkey>();
        foreach (var key in keys)
        {
            if (ids.ContainsKey(key)) continue;
            int id = ++serial;
            if (!RegisterHotKey(source.Handle, id, (uint)key.Modifiers | 0x4000, (uint)key.Key))
            {
                foreach (var entry in added) Remove(entry);
                throw new InvalidOperationException($"{SettingsViewModel.Label(key)} 단축키를 등록하지 못했습니다. 다른 키를 선택해 주세요.");
            }
            ids.Add(key, id);
            added.Add(key);
        }
        foreach (var entry in ids.Keys.Except(keys).ToArray()) Remove(entry);
        actions.Clear();
        actions.Add(ids[settings.Start], "Start");
        actions.Add(ids[settings.Pause], "Pause");
        actions.Add(ids[settings.Stop], "Stop");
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
