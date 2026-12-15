using System.Diagnostics;
using VisionFlow.Actions;
using VisionFlow.Capture;
using VisionFlow.Vision;

namespace VisionFlow.Engine;

internal sealed class MacroEngine : IAsyncDisposable
{
    private readonly object gate = new();
    private WindowCapture capture = new();
    private long nextId;
    private Run? current;
    private EngineState state;
    private Task? shutdown;

    public EngineState State { get { lock (gate) return state; } }
    public ExecutionContextState? Context { get { lock (gate) return current?.Context; } }

    public event Action<Guid, MatchResult>? Inspected;
    public bool WaitingForWindow { get { lock (gate) return current is { Unavailable: true } or { FocusWait: true }; } }
    public Guid? ActiveImage { get { lock (gate) return current?.ActiveImage; } }

    private sealed class Run
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly Stopwatch Wall = Stopwatch.StartNew();
        internal readonly ExecutionClock Clock;
        internal readonly ExecutionContextState Context;
        internal readonly ImageScheduler Scheduler;
        internal readonly long Id;
        internal Task<ExecutionResult> Completion = null!;
        internal Task Cancelling = Task.CompletedTask;
        internal Task? Pause;
        internal bool Unavailable;
        internal bool FocusWait;
        internal Guid? ActiveImage;
        internal EndReason? Reason;
        internal TimeSpan? Requested, LastWork;
        internal long Cycles, Inspections, Actions;

        internal Run(long id, ExecutionPlan plan, object gate)
        {
            Id = id;
            Clock = new(gate, Stop.Token);
            Context = new(plan, gate, Clock, Stop.Token) { RunId = id };
            Scheduler = new(plan, Context);
        }
    }

    // The returned task covers the entire run. One awaited callback represents one action sequence.
    public Task<ExecutionResult> StartAsync(ExecutionPlan plan,
        Func<PlannedAction, ExecutionContextState, Task> onAction)
    {
        ArgumentNullException.ThrowIfNull(onAction);
        return Start(plan, onAction, true, null);
    }

    public Task<ExecutionResult> StartActionsAsync(ExecutionPlan plan, bool preview = true,
        Action<ActionResult>? report = null) => Start(plan, null, preview, report);

    private Task<ExecutionResult> Start(ExecutionPlan plan,
        Func<PlannedAction, ExecutionContextState, Task>? callback, bool preview, Action<ActionResult>? report)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(shutdown != null, this);
            if (current != null) throw new InvalidOperationException("이전 실행이 종료되지 않았습니다.");
            var snapshot = plan.Snapshot();
            var run = new Run(++nextId, snapshot, gate);
            run.Context.RequestPause = () =>
            {
                lock (gate)
                    if (current == run) _ = PauseAsync();
            };
            current = run;
            state = EngineState.Starting;
            return run.Completion = Task.Run(() => RunAsync(run, snapshot, callback, preview, report));
        }
    }

    public Task PauseAsync()
    {
        lock (gate)
        {
            if (state != EngineState.Running) return Task.CompletedTask;
            var run = current!;
            return run.Pause ??= PauseCoreAsync(run);
        }
    }

    private async Task PauseCoreAsync(Run run)
    {
        await run.Clock.Hold().ConfigureAwait(false);
        lock (gate)
            if (current == run && state == EngineState.Running) state = EngineState.Paused;
    }

    public Task ResumeAsync()
    {
        lock (gate)
        {
            if (state == EngineState.Paused)
            {
                var run = current!;
                run.Pause = null;
                state = EngineState.Running;
                if (!run.Unavailable) run.Clock.Resume();
            }
            return Task.CompletedTask;
        }
    }

    public Task StopAsync()
    {
        lock (gate)
        {
            if (current == null)
            {
                if (state == EngineState.Faulted) state = EngineState.Idle;
                return Task.CompletedTask;
            }
            RequestStop(current, EndReason.Stopped);
            return current.Completion;
        }
    }

    private void RequestStop(Run run, EndReason reason)
    {
        lock (gate)
        {
            if (run.Reason != null) return;
            state = EngineState.Stopping;
            run.Reason = reason;
            run.Requested = run.Wall.Elapsed;
            run.Context.Reset();
            run.Cancelling = run.Stop.CancelAsync();
        }
    }

    private async Task FocusAsync(Run run, WindowTarget target, bool restore)
    {
        var stop = run.Stop.Token;
        lock (gate) run.FocusWait = true;
        try
        {
            bool requested = false;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                if (!target.IsValid())
                {
                    RequestStop(run, EndReason.TargetClosed);
                    stop.ThrowIfCancellationRequested();
                }
                if (target.IsMinimized)
                {
                    if (restore) InputInterop.ShowWindowAsync(target.Handle, 9); // SW_RESTORE
                    restore = false;
                }
                else if (CaptureInterop.IsWindowVisible(target.Handle) && !target.IsCloaked)
                {
                    if (target.IsForeground) return;
                    if (!requested)
                    {
                        requested = true;
                        InputInterop.SetForegroundWindow(target.Handle);
                        continue;
                    }
                }
                await run.Clock.WaitAsync(TimeSpan.FromMilliseconds(80)).ConfigureAwait(false);
            }
        }
        finally { lock (gate) run.FocusWait = false; }
    }

    private static bool Unavailable(ExecutionPlan plan) =>
        plan.Target.IsMinimized || (plan.ForegroundOnly && !plan.Target.IsForeground);

    // Also runs during pauses, long action delays and long inspection intervals.
    private async Task WatchAsync(Run run, ExecutionPlan plan)
    {
        var stop = run.Stop.Token;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (!plan.Target.IsValid())
                {
                    RequestStop(run, EndReason.TargetClosed);
                    return;
                }
                lock (gate)
                {
                    if (run.Reason != null) return;
                    bool hold = Unavailable(plan);
                    if (hold != run.Unavailable)
                    {
                        run.Unavailable = hold;
                        if (hold) _ = run.Clock.Hold();
                        else if (run.Pause == null) run.Clock.Resume();
                    }
                }
                await Task.Delay(100, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch
        {
            RequestStop(run, EndReason.Error);
            throw;
        }
    }

    private async Task<ExecutionResult> RunAsync(Run run, ExecutionPlan plan,
        Func<PlannedAction, ExecutionContextState, Task>? onAction, bool preview, Action<ActionResult>? report)
    {
        var stop = run.Stop.Token;
        WindowCaptureSession? session = null;
        Task watch = Task.CompletedTask;
        Exception? error = null;
        try
        {
            foreach (var image in plan.Images)
            {
                stop.ThrowIfCancellationRequested();
                if (plan.Templates.Get(image.Id).Color.IsDisposed)
                    throw new ObjectDisposedException(image.Id.ToString());
            }
            if (run.Scheduler.Next(0) == null) RequestStop(run, EndReason.NoEnabledImages);
            stop.ThrowIfCancellationRequested();
            if (!preview && plan.Input == InputMode.Foreground)
                await FocusAsync(run, plan.Target, true).ConfigureAwait(false);
            watch = WatchAsync(run, plan);
            await run.Clock.WaitAsync(TimeSpan.Zero).ConfigureAwait(false);
            session = await capture.StartAsync(plan.Target, plan.ForegroundOnly, stop).ConfigureAwait(false);
            lock (gate)
            {
                stop.ThrowIfCancellationRequested();
                state = EngineState.Running;
            }
            using var matcher = new ImageMatcher();
            var reason = await LoopAsync(run, plan, matcher, session, onAction, preview, report).ConfigureAwait(false);
            RequestStop(run, reason);
        }
        catch (OperationCanceledException ex) when (stop.IsCancellationRequested && ex.CancellationToken == stop) { }
        catch (Exception ex)
        {
            error = ex;
            RequestStop(run, EndReason.Error);
        }

        async Task Observe(Task task)
        {
            try { await task.ConfigureAwait(false); }
            catch (Exception ex) { error = error == null ? ex : new AggregateException(error, ex); }
        }

        await Observe(run.Cancelling).ConfigureAwait(false);
        await Observe(watch).ConfigureAwait(false);
        if (session != null) await Observe(session.StopAsync()).ConfigureAwait(false);
        if (error != null)
        {
            // A faulted capture completion is rethrown by the next StartAsync on that device.
            await Observe(capture.DisposeAsync().AsTask()).ConfigureAwait(false);
            capture = new();
        }
        lock (gate)
        {
            run.Clock.Dispose();
            run.Stop.Dispose();
            current = null;
            state = error == null ? EngineState.Idle : EngineState.Faulted;
            return new(run.Id, error == null ? run.Reason!.Value : EndReason.Error, run.Cycles,
                run.Inspections, run.Actions, run.Requested, run.LastWork, run.Wall.Elapsed, error);
        }
    }

    private async Task<EndReason> LoopAsync(Run run, ExecutionPlan plan, ImageMatcher matcher,
        WindowCaptureSession session, Func<PlannedAction, ExecutionContextState, Task>? onAction,
        bool preview, Action<ActionResult>? report)
    {
        var clock = run.Clock;
        var scheduler = run.Scheduler;
        var stop = run.Stop.Token;
        int cursor = 0;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            var next = scheduler.Next(cursor);
            if (next == null)
            {
                if (cursor == 0) return EndReason.NoEnabledImages;
                cursor = 0;
                continue;
            }
            await clock.WaitAsync(next.Value - clock.Now).ConfigureAwait(false);
            var slice = clock.Interval;
            if (slice.IsCancellationRequested) continue;
            CaptureResult result;
            try { result = await session.GetNextFrameAsync(TimeSpan.FromSeconds(1), slice).ConfigureAwait(false); }
            catch (OperationCanceledException ex) when (ex.CancellationToken == slice && slice.IsCancellationRequested)
            {
                continue;
            }

            PlannedAction? action = null;
            int nextCursor = 0;
            using var frame = result.Frame;
            {
                stop.ThrowIfCancellationRequested();
                if (slice.IsCancellationRequested) continue;
                if (result.Status == CaptureStatus.TargetClosed) return EndReason.TargetClosed;
                if (result.Status != CaptureStatus.Ready)
                {
                    if (result.Status == CaptureStatus.Stopped)
                    {
                        await session.Completion.ConfigureAwait(false);
                        throw new InvalidOperationException("캡처 세션이 종료되었습니다.");
                    }
                    await clock.WaitAsync(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
                    continue;
                }

                using var vision = VisionFrame.Create(frame!);
                var checkAt = clock.Now;
                while (cursor < plan.Images.Count)
                {
                    stop.ThrowIfCancellationRequested();
                    if (slice.IsCancellationRequested) break;
                    if (plan.TestImage is Guid test && plan.Images[cursor].Id != test) { cursor++; continue; }
                    if (!scheduler.Ready(cursor, checkAt)) { cursor++; continue; }
                    var image = plan.Images[cursor];
                    MatchResult match;
                    try
                    {
                        match = matcher.Match(vision, plan.Templates.Get(image.Id), image.Region, image.Threshold,
                            image.AllowBrightness, image.Edge, slice);
                    }
                    catch (OperationCanceledException ex) when (ex.CancellationToken == slice && slice.IsCancellationRequested)
                    {
                        break;
                    }
                    finally { run.LastWork = run.Wall.Elapsed; }
                    stop.ThrowIfCancellationRequested();
                    if (slice.IsCancellationRequested || !session.IsCurrent(frame!)) break;
                    if (match.Status is not (MatchStatus.Matched or MatchStatus.NotFound))
                        throw new InvalidOperationException($"인식 오류: {image.Id} ({match.Status})");
                    Inspected?.Invoke(image.Id, match);
                    lock (gate)
                    {
                        stop.ThrowIfCancellationRequested();
                        if (slice.IsCancellationRequested) break;
                        run.Inspections++;
                        bool allowed = scheduler.Inspected(cursor, clock.Now);
                        if (allowed && (match.Status == MatchStatus.Matched || image.OnMiss))
                        {
                            action = new(run.Id, image.Id, match, frame!.Coordinates);
                            break;
                        }
                        cursor++;
                    }
                }
                if (action != null && !session.IsCurrent(frame!)) continue;
            }

            if (action is { } scheduled)
            {
                // Reserve one sequence under the gate, but never run external work under it.
                lock (gate)
                {
                    stop.ThrowIfCancellationRequested();
                    if (slice.IsCancellationRequested || !plan.Target.IsValid() || Unavailable(plan)) continue;
                    scheduler.ActionStarted(cursor, clock.Now);
                    run.Actions++;
                    run.ActiveImage = scheduled.ImageId;
                }
                stop.ThrowIfCancellationRequested();
                try
                {
                    if (onAction != null)
                    {
                        frame!.Dispose();
                        await onAction(scheduled, run.Context).ConfigureAwait(false);
                    }
                    else
                    {
                        using var target = new ActionTarget(plan, scheduled, run.Context, session, matcher, frame!,
                            () => FocusAsync(run, plan.Target, false));
                        var executor = new ActionExecutor(target, scheduled, preview, report);
                        var control = await executor.ExecuteAsync().ConfigureAwait(false);
                        if (control?.Command == Control.Stop) return EndReason.Stopped;
                        if (control?.Command == Control.Jump)
                        {
                            nextCursor = Enumerable.Range(0, plan.Images.Count)
                                .First(i => plan.Images[i].Id == control.Destination);
                        }
                    }
                }
                finally
                {
                    lock (gate) run.ActiveImage = null;
                    run.LastWork = run.Wall.Elapsed;
                }
                stop.ThrowIfCancellationRequested();
            }
            else if (cursor < plan.Images.Count) continue;

            cursor = nextCursor;
            run.Cycles++;
            if (scheduler.Next(0) == null) return EndReason.NoEnabledImages;
            if (run.Cycles == plan.CycleLimit) return EndReason.Completed;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (current != null) RequestStop(current, EndReason.Shutdown);
            return new(shutdown ??= CloseAsync(current?.Completion));
        }
    }

    private async Task CloseAsync(Task? completion)
    {
        if (completion != null) await completion.ConfigureAwait(false);
        try { await capture.DisposeAsync().ConfigureAwait(false); }
        finally { lock (gate) state = EngineState.Disposed; }
    }
}
