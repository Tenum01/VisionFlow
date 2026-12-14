using System.ComponentModel;
using System.Runtime.InteropServices;
using static VisionFlow.Actions.InputInterop;

namespace VisionFlow.Actions;

internal static class InactiveInput
{
    public static void Send(InputEvent e, ActionTarget target, int buttons, bool cleanup)
    {
        uint message;
        nuint value;
        nint data;
        if (e.Kind is SignalKind.Key or SignalKind.Character)
        {
            if (e.Kind == SignalKind.Character && e.Up) return;
            message = e.Kind == SignalKind.Character ? 0x102u : e.Up ? 0x101u : 0x100u;
            value = (nuint)e.Code;
            uint flags = e.Kind == SignalKind.Character ? 0 : (MapVirtualKeyW((uint)e.Code, 0) & 255) << 16;
            if (e.Kind == SignalKind.Key && Extended(e.Code)) flags |= 1u << 24;
            if (e.Up) flags |= 0xc0000000;
            data = unchecked((int)(flags | 1));
        }
        else
        {
            var p = e.At!.Value;
            message = 0x200;
            value = (nuint)buttons;
            if (e.Kind == SignalKind.Button)
            {
                message = (MouseButton)e.Code switch
                {
                    MouseButton.Left => 0x201u, MouseButton.Right => 0x204u, MouseButton.Middle => 0x207u,
                    _ => throw new ArgumentOutOfRangeException(nameof(e))
                };
                if (e.Up) message++;
            }
            if (e.Kind == SignalKind.Wheel)
            {
                message = 0x20a;
                p = target.Coordinates.ClientToScreen(p);
                short delta = checked((short)(120 * e.Code));
                value |= (nuint)(ushort)delta << 16;
            }
            short x = checked((short)p.X), y = checked((short)p.Y);
            data = (ushort)x | (y << 16);
        }
        target.Check(cleanup);
        if (!PostMessageW(target.Window.Handle, message, value, data))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "비활성 입력 전송 실패");
    }
}
