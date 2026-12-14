using System.Drawing;

namespace VisionFlow.Actions;

internal enum InputMode { Background, Foreground }
internal enum Anchor { Center, TopLeft, Client, RegisteredCenter }
internal enum MouseOperation { Move, Click, DoubleClick, Down, Up, Drag, Wheel }
internal enum MouseButton { Left = 1, Right = 2, Middle = 4 }
internal enum KeyOperation { Press, Down, Up }
internal enum Control { Stop, Pause, EndSequence, Jump }
internal enum Condition { Found, Missing, ImageEnabled, ImageDisabled, GroupEnabled, GroupDisabled, RepeatIndex }
internal enum CaptureArea { Window, Search, Custom }

internal readonly record struct Position(Anchor Origin, int X = 0, int Y = 0, int RandomX = 0, int RandomY = 0);
internal abstract record ActionDefinition;
internal sealed record MouseStep(MouseOperation Operation, Position Start = default, MouseButton Button = MouseButton.Left,
    Position? End = null, int DurationMs = 0, int Count = 1, int HoldMs = 50, int IntervalMs = 100,
    int WheelTicks = 1) : ActionDefinition;
internal sealed record KeyStep(int Key, KeyOperation Operation = KeyOperation.Press, int[]? Modifiers = null,
    int Count = 1, int HoldMs = 50, int IntervalMs = 100) : ActionDefinition;
internal sealed record TextStep(string Value, int IntervalMs = 100) : ActionDefinition
{
    public override string ToString() => nameof(TextStep);
}
internal sealed record DelayStep(int MinMs, int? MaxMs = null) : ActionDefinition;
internal sealed record EnableStep(Guid Id, bool Enabled, bool Group = false) : ActionDefinition;
internal sealed record ControlStep(Control Command, Guid? Destination = null) : ActionDefinition;
internal sealed record WaitStep(Guid Image, bool Present, int? TimeoutMs = null, ControlStep? OnTimeout = null,
    int PollMs = 100) : ActionDefinition;
internal sealed record BranchStep(Condition Test, Guid Id, ActionDefinition[] Yes, ActionDefinition[] No,
    int Index = 1) : ActionDefinition;
internal sealed record RepeatStep(int? Count, ActionDefinition[] Body, BranchStep? While = null) : ActionDefinition;
internal sealed record SoundStep(string Path, bool Wait) : ActionDefinition;
internal sealed record ScreenshotStep(string Path, CaptureArea Area = CaptureArea.Window,
    Rectangle? Custom = null) : ActionDefinition;
