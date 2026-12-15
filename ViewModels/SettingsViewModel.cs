using System.Windows.Input;
using VisionFlow.Configuration;

namespace VisionFlow.ViewModels;

internal sealed class SettingsViewModel : ViewModelBase
{
    public static string Label(Hotkey key)
    {
        var parts = new List<string>();
        if ((key.Modifiers & 2) != 0) parts.Add("Ctrl");
        if ((key.Modifiers & 1) != 0) parts.Add("Alt");
        if ((key.Modifiers & 4) != 0) parts.Add("Shift");
        if ((key.Modifiers & 8) != 0) parts.Add("Win");
        parts.Add(KeyInterop.KeyFromVirtualKey(key.Key).ToString());
        return string.Join("+", parts);
    }

    public HotkeySettings Shortcuts { get; private set; }
    public string Start => Label(Shortcuts.Start);
    public string Stop => Label(Shortcuts.Stop);
    public string Pause => Label(Shortcuts.Pause);

    public SettingsViewModel(HotkeySettings keys) => Shortcuts = keys;

    public void Change(string field, Hotkey key)
    {
        Shortcuts = field switch
        {
            "Start" => Shortcuts with { Start = key },
            "Stop" => Shortcuts with { Stop = key },
            _ => Shortcuts with { Pause = key }
        };
        Notify(string.Empty);
    }
}
