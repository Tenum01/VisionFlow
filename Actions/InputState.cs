using System.Drawing;

namespace VisionFlow.Actions;

// Only successful downs belong to this sequence. Never release an unrelated key.
internal sealed class InputState(ActionTarget target, bool preview, Action<InputEvent, Delivery, bool> trace)
{
    private readonly List<InputEvent> held = new();
    private InputEvent[] resume = [];
    private Point? cursor;
    public bool NeedsRestore => resume.Length != 0;
    public bool InterruptedDrag { get; private set; }

    private int Buttons(InputEvent e)
    {
        int flags = 0;
        foreach (var down in held)
            if (down.Kind == SignalKind.Button) flags |= down.Code == 4 ? 16 : down.Code;
            else if (down.Code == 0x10) flags |= 4;
            else if (down.Code == 0x11) flags |= 8;
        if (e.Kind == SignalKind.Button)
        {
            int bit = e.Code == 4 ? 16 : e.Code;
            flags = e.Up ? flags & ~bit : flags | bit;
        }
        return flags;
    }

    public bool HasHeld => held.Count != 0;

    public void Send(InputEvent e, bool cleanup = false)
    {
        bool paired = e.Kind is SignalKind.Key or SignalKind.Button or SignalKind.Character;
        int index = held.FindIndex(k => k.Kind == e.Kind && k.Code == e.Code);
        if (paired && e.Up && index < 0) return;
        if (paired && !e.Up && index >= 0) throw new InvalidOperationException("중복 누름입니다.");
        target.Check(cleanup);
        if (e.At is Point p) InputCoordinates.EnsureInside(p, target.Coordinates.ClientBounds.Size);
        if (!preview)
        {
            try
            {
                if (target.Active) ActiveInput.Send(e, target, cleanup);
                else InactiveInput.Send(e, target, Buttons(e), cleanup);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // A failed native send is never retried, including during cleanup.
                if (paired && e.Up) held.RemoveAt(index);
                throw;
            }
        }
        if (paired && e.Up) held.RemoveAt(index);
        if (e.At != null) cursor = e.At;
        if (paired && !e.Up) held.Add(e);
        if (!target.Active && e.Kind == SignalKind.Character && e.Up) return;
        trace(e, preview ? Delivery.Planned : Delivery.Submitted, cleanup);
    }

    public void Suspend()
    {
        if (held.Count == 0) return;
        resume = held.Where(k => k.Kind == SignalKind.Key).ToArray();
        InterruptedDrag |= held.Any(k => k.Kind == SignalKind.Button);
        Release();
    }

    public void Restore()
    {
        if (InterruptedDrag) throw new InvalidOperationException("버튼 누름 중단으로 동작을 재실행하지 않습니다.");
        foreach (var key in resume) Send(key);
        resume = [];
    }

    public void Release()
    {
        List<Exception>? errors = null;
        for (int i = held.Count - 1; i >= 0; i--)
        {
            var down = held[i];
            try { Send(down with { Up = true, At = down.At == null ? null : cursor }, true); }
            catch (Exception ex) { (errors ??= []).Add(ex); }
        }
        held.Clear();
        if (errors != null) throw new AggregateException("입력 해제 실패", errors);
    }
}
