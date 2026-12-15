using System.Drawing;
using VisionFlow.Engine;
using VisionFlow.Vision;

namespace VisionFlow.Actions;

internal sealed class ActionExecutor
{
    private readonly ActionTarget target;
    private readonly PlannedAction planned;
    private readonly ExecutionContextState context;
    private readonly InputState input;
    private readonly bool preview;
    private readonly Action<ActionResult>? report;
    private int number;

    public ActionExecutor(ActionTarget target, PlannedAction planned, bool preview, Action<ActionResult>? report)
    {
        this.target = target;
        this.planned = planned;
        this.preview = preview;
        this.report = report;
        context = target.Context;
        input = new(target, preview, (e, status, cleanup) =>
            Trace(e.Kind.ToString(), status, e.At, e.Up, cleanup, e.Kind == SignalKind.Character ? null : e.Code));
    }

    private void Trace(string name, Delivery status, Point? location = null, bool? up = null,
        bool cleanup = false, int? value = null) =>
        report?.Invoke(new(planned.RunId, planned.ImageId, number, name, status, target.Window.Handle,
            context.Elapsed, location, up, cleanup, value));

    // Keep raw input events for diagnostics, but report a logical action only after it runs.
    private void Completed(ActionDefinition step, Point? start = null, Point? end = null, int? duration = null)
    {
        if (preview) return;
        report?.Invoke(new(planned.RunId, planned.ImageId, number, step.GetType().Name, Delivery.Completed,
            target.Window.Handle, context.Elapsed, start, Value: duration, Mouse: step as MouseStep,
            End: end, Change: step as EnableStep, Command: step as ControlStep));
    }

    public async Task<ControlStep?> ExecuteAsync()
    {
        var image = target.Rule(planned.ImageId);
        var actions = planned.Match.Status == MatchStatus.Matched ? image.Success : image.Failure;
        context.OnHold = input.Suspend;
        context.OnResume = () => input.NeedsRestore ? ReadyAsync() : Task.CompletedTask;
        Exception? original = null;
        try
        {
            if (!preview && actions is { Length: > 0 }) await target.EnsureFocusAsync();
            return await SequenceAsync(actions ?? []);
        }
        catch (InputInterruptedException interrupted)
        {
            Trace(interrupted.Message, Delivery.Cancelled);
            return null;
        }
        catch (Exception error)
        {
            original = error;
            Trace("Sequence", context.Stop.IsCancellationRequested ? Delivery.Cancelled : Delivery.Failed);
            throw;
        }
        finally
        {
            context.OnHold = null;
            context.OnResume = null;
            try { input.Release(); }
            catch (Exception cleanup) when (original != null) { throw new AggregateException(original, cleanup); }
        }
    }

    private async Task ReadyAsync()
    {
        if (input.HasHeld && target.Active && !target.Window.IsForeground)
            throw new InputInterruptedException("포커스 변경");
        await target.ReadyAsync(true);
        input.Restore();
    }

    private async Task<ControlStep?> SequenceAsync(ActionDefinition[] actions)
    {
        foreach (var step in actions)
        {
            await target.ReadyAsync();
            number++;
            Trace(step.GetType().Name, Delivery.Planned);
            switch (step)
            {
                case MouseStep mouse:
                    await MouseAsync(mouse);
                    continue;
                case KeyStep key:
                    await KeyAsync(key);
                    continue;
                case TextStep text:
                    if (text.IntervalMs < 0) throw new ArgumentOutOfRangeException(nameof(text.IntervalMs));
                    bool first = true;
                    foreach (var rune in text.Value.EnumerateRunes())
                    {
                        if (!first) await target.DelayAsync(text.IntervalMs);
                        first = false;
                        await ReadyAsync();
                        foreach (char unit in rune.ToString())
                        {
                            input.Send(new(SignalKind.Character, unit));
                            input.Send(new(SignalKind.Character, unit, true));
                        }
                    }
                    break;
                case DelayStep delay:
                    int max = delay.MaxMs ?? delay.MinMs;
                    if (delay.MinMs < 0 || max < delay.MinMs) throw new ArgumentOutOfRangeException(nameof(delay));
                    int ms = (int)Random.Shared.NextInt64(delay.MinMs, (long)max + 1);
                    Trace("Wait", Delivery.Planned, value: ms);
                    await target.DelayAsync(ms);
                    Completed(delay, duration: ms);
                    continue;
                case EnableStep change:
                    if (change.Group) context.SetGroup(change.Id, change.Enabled);
                    else context.SetImage(change.Id, change.Enabled);
                    break;
                case ControlStep control:
                    if (control.Command != Control.Pause)
                    {
                        Completed(control);
                        return control;
                    }
                    context.RequestPause();
                    Completed(control);
                    await target.ReadyAsync();
                    continue;
                case HighlightStep highlight:
                    if (!preview && target.Match.ClientArea is Rectangle area)
                        report?.Invoke(new(planned.RunId, planned.ImageId, number, nameof(HighlightStep),
                            Delivery.Submitted, target.Window.Handle, context.Elapsed,
                            Value: highlight.DurationMs, Highlight: area));
                    continue;
                case ScreenshotStep screenshot:
                    await target.RefreshAsync();
                    if (!preview) MediaActions.Save(target.Current, screenshot, target.Rule(planned.ImageId).Region);
                    break;
                case SoundStep sound:
                    if (!preview) await MediaActions.PlayAsync(sound, context.Stop);
                    if (sound.Wait) await target.RefreshAsync();
                    break;
                default: throw new ArgumentException("알 수 없는 액션입니다.");
            }
            Completed(step);
        }
        return null;
    }

    private async Task KeyAsync(KeyStep step)
    {
        int[] keys = [..step.Modifiers ?? [], step.Key];
        if (keys.Any(k => k < 8 || k > 254) || keys.Distinct().Count() != keys.Length ||
            step.Count < 1 || step.HoldMs < 0 || step.IntervalMs < 0 || !Enum.IsDefined(step.Operation))
            throw new ArgumentException("키 설정 오류");
        for (int n = 0; n < step.Count; n++)
        {
            if (n > 0) await target.DelayAsync(step.IntervalMs);
            await ReadyAsync();
            if (step.Operation != KeyOperation.Up)
                foreach (var k in keys) input.Send(new(SignalKind.Key, k));
            if (step.Operation == KeyOperation.Press)
            {
                await target.DelayAsync(step.HoldMs);
                await target.ReadyAsync();
                input.Restore();
            }
            if (step.Operation != KeyOperation.Down)
                for (int i = keys.Length - 1; i >= 0; i--) input.Send(new(SignalKind.Key, keys[i], true));
            Completed(step);
        }
    }

    private async Task MouseAsync(MouseStep step)
    {
        if (step.Count < 1 || step.HoldMs < 0 || step.DurationMs < 0 || step.IntervalMs < 0 ||
            !Enum.IsDefined(step.Operation) || !Enum.IsDefined(step.Button) ||
            step.Operation == MouseOperation.Drag && step.End == null)
            throw new ArgumentException("마우스 설정 오류");

        int count = checked(step.Count * (step.Operation == MouseOperation.DoubleClick ? 2 : 1));
        for (int n = 0; n < count; n++)
        {
            if (n > 0) await target.DelayAsync(step.IntervalMs);
            await ReadyAsync();
            var start = target.Resolve(step.Start);
            var end = step.End is Position p ? target.Resolve(p) : start;
            int button = (int)step.Button;
            input.Send(new(SignalKind.Move, 0, At: start));
            if (step.Operation == MouseOperation.Wheel)
            {
                input.Send(new(SignalKind.Wheel, step.WheelTicks, At: start));
                Completed(step, start);
                continue;
            }
            if (step.Operation is not (MouseOperation.Move or MouseOperation.Up))
                input.Send(new(SignalKind.Button, button, At: start));
            if (step.Operation == MouseOperation.Down)
            {
                Completed(step, start);
                continue;
            }
            if ((step.Operation is MouseOperation.Drag or MouseOperation.Move) && step.End != null)
            {
                int parts = Math.Max(1, (int)Math.Ceiling(step.DurationMs / 16.0));
                for (int i = 1; i <= parts; i++)
                {
                    int delta = (int)((long)step.DurationMs * i / parts - (long)step.DurationMs * (i - 1) / parts);
                    await target.DelayAsync(delta);
                    await target.ReadyAsync();
                    input.Restore();
                    Point at = new(start.X + (int)((long)(end.X - start.X) * i / parts),
                        start.Y + (int)((long)(end.Y - start.Y) * i / parts));
                    input.Send(new(SignalKind.Move, 0, At: at));
                }
            }
            if (step.Operation == MouseOperation.Move)
            {
                Completed(step, start, step.End == null ? null : end);
                continue;
            }
            if (step.Operation is MouseOperation.Click or MouseOperation.DoubleClick)
                await target.DelayAsync(step.HoldMs);
            await target.ReadyAsync();
            input.Restore();
            input.Send(new(SignalKind.Button, button, true, step.Operation == MouseOperation.Drag ? end : start));
            if (step.Operation != MouseOperation.DoubleClick || n % 2 == 1)
                Completed(step, start, step.Operation == MouseOperation.Drag ? end : null);
        }
    }
}
