using System.Runtime.InteropServices;
using System.Drawing;

namespace VisionFlow.Actions;

internal static class InputInterop
{
    // x64 INPUT: type, alignment padding, then the 32-byte mouse/keyboard union.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int Data;
        [FieldOffset(20)] public uint MouseFlags;
        [FieldOffset(8)] public ushort VirtualKey;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint KeyFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint SendInput(uint count, in Input input, int size);
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] internal static extern uint MapVirtualKeyW(uint key, uint type);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);

    internal static bool Extended(int vk) => vk is >= 0x21 and <= 0x2e or 0x6f or 0x90 or 0xa3 or 0xa5 or 0x5b or 0x5c;
}
