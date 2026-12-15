using System.ComponentModel;
using System.Runtime.InteropServices;
using VisionFlow.Capture;
using static VisionFlow.Actions.InputInterop;

namespace VisionFlow.Actions;

internal static class ActiveInput
{
    public static void Send(InputEvent e, ActionTarget target, bool cleanup)
    {
        using var scope = new WindowTarget.PhysicalPixels();
        var input = new Input();
        if (e.Kind is SignalKind.Key or SignalKind.Character)
        {
            input.Type = 1;
            if (e.Kind == SignalKind.Character)
            {
                input.Scan = (ushort)e.Code;
                input.KeyFlags = 4;
            }
            else
            {
                input.VirtualKey = (ushort)e.Code;
                if (Extended(e.Code)) input.KeyFlags = 1;
            }
            if (e.Up) input.KeyFlags |= 2;
        }
        else
        {
            var screen = target.Coordinates.ClientToScreen(e.At!.Value);
            if (!cleanup && WindowTarget.FromPoint(screen)?.Handle != target.Window.Handle)
                throw new InvalidOperationException("입력 위치에 다른 창이 있습니다.");
            switch (e.Kind)
            {
                case SignalKind.Move:
                    target.Check();
                    if (!SetCursorPos(screen.X, screen.Y))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "커서 이동 실패");
                    return;
                case SignalKind.Button:
                    input.MouseFlags = (MouseButton)e.Code switch
                    {
                        MouseButton.Left => 2u, MouseButton.Right => 8u, MouseButton.Middle => 32u,
                        _ => throw new ArgumentOutOfRangeException(nameof(e))
                    };
                    if (e.Up) input.MouseFlags <<= 1;
                    break;
                case SignalKind.Wheel:
                    input.MouseFlags = 0x800;
                    input.Data = checked(e.Code * 120);
                    break;
            }
            if (!cleanup && !e.Up)
            {
                target.Check();
                if (!GetCursorPos(out var cursor)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (cursor != screen && !SetCursorPos(screen.X, screen.Y))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "커서 이동 실패");
            }
        }
        target.Check(cleanup);
        if (SendInput(1, in input, Marshal.SizeOf<Input>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "활성 입력 전송 실패");
    }
}
