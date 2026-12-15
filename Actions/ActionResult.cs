using System.Drawing;

namespace VisionFlow.Actions;

internal enum Delivery { Planned, Submitted, Failed, Cancelled, Completed }
internal enum SignalKind { Move, Button, Key, Character, Wheel }
internal readonly record struct InputEvent(SignalKind Kind, int Code, bool Up = false, Point? At = null);

// Text and character codes never enter the trace. Submitted does not imply application receipt.
internal readonly record struct ActionResult(long RunId, Guid Image, int Step, string Operation,
    Delivery Status, nint Window, TimeSpan Elapsed, Point? Location = null, bool? Up = null,
    bool Cleanup = false, int? Value = null, Rectangle? Highlight = null,
    MouseStep? Mouse = null, Point? End = null, EnableStep? Change = null, ControlStep? Command = null);
