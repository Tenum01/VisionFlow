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
                    input.MouseFlags = 0xC001;
                    input.X = Absolute(screen.X, 76, 78);
                    input.Y = Absolute(screen.Y, 77, 79);
                    break;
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
            if (!cleanup && e.Kind != SignalKind.Move && (!GetCursorPos(out var cursor) || cursor != screen))
                throw new InvalidOperationException("마우스 위치가 변경되었습니다.");
        }
        target.Check(cleanup);
        if (SendInput(1, in input, Marshal.SizeOf<Input>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "활성 입력 전송 실패");
    }

    private static int Absolute(int value, int origin, int extent)
    {
        int offset = value - GetSystemMetrics(origin), size = GetSystemMetrics(extent);
        if (offset < 0 || offset >= size) throw new ArgumentOutOfRangeException(nameof(value));
        return (int)((offset + .5) * 65536 / size);
    }
}
