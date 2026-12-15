namespace VisionFlow.Configuration;

internal enum Theme { System, Light, Dark }
internal sealed record WindowSettings(double Width = 1100, double Height = 760,
    double? Left = null, double? Top = null, double? LogHeight = null);
internal sealed record Hotkey(int Key, int Modifiers = 0);
internal sealed record HotkeySettings(Hotkey Start, Hotkey Pause, Hotkey Stop);

internal sealed record AppSettings(int SchemaVersion)
{
    public bool TestConfirmed { get; init; }
    public bool SkipTestConfirmation { get; init; }
    public Theme Theme { get; init; } = Theme.System;
    public WindowSettings Window { get; init; } = new();
    public HotkeySettings Hotkeys { get; init; } = new(new(118), new(120), new(119));
    public string? LastProjectPath { get; init; }
}
