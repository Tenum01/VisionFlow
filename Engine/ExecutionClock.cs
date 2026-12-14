using System.Diagnostics;

namespace VisionFlow.Engine;

// Hold changes and work admission are serialized by the engine gate.
internal sealed class ExecutionClock(object gate, CancellationToken stop) : IDisposable
{
    private readonly Stopwatch active = Stopwatch.StartNew();
    private CancellationTokenSource interval = CancellationTokenSource.CreateLinkedTokenSource(stop);
    private TaskCompletionSource? release;
    private TaskCompletionSource? acknowledged;

    internal Action? OnHold { get; set; }
    internal Func<Task>? OnResume { get; set; }
    public TimeSpan Now { get { lock (gate) return active.Elapsed; } }
    public CancellationToken Interval { get { lock (gate) return interval.Token; } }

    public Task Hold()
    {
        lock (gate)
        {
            if (release == null)
            {
                active.Stop();
                release = new(TaskCreationOptions.RunContinuationsAsynchronously);
                acknowledged = new(TaskCreationOptions.RunContinuationsAsynchronously);
                interval.Cancel();
            }
            return acknowledged!.Task;
        }
    }

    public void Resume()
    {
        lock (gate)
        {
            if (release == null) return;
            interval.Dispose();
            interval = CancellationTokenSource.CreateLinkedTokenSource(stop);
            active.Start();
            acknowledged!.TrySetResult();
            release.SetResult();
            release = null;
        }
    }

    public async Task WaitAsync(TimeSpan delay)
    {
        var until = Now + delay;
        while (true)
        {
            Task? held;
            CancellationToken slice;
            lock (gate)
            {
                stop.ThrowIfCancellationRequested();
                held = release?.Task;
                slice = interval.Token;
            }
            if (held != null)
            {
                OnHold?.Invoke();
                lock (gate)
                    if (held == release?.Task) acknowledged!.TrySetResult();
                await held.WaitAsync(stop).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                if (OnResume != null) await OnResume().ConfigureAwait(false);
                continue;
            }
            var remaining = until - Now;
            if (remaining <= TimeSpan.Zero) return;
            try
            {
                await Task.Delay((int)Math.Clamp(Math.Ceiling(remaining.TotalMilliseconds), 1, int.MaxValue), slice)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (slice.IsCancellationRequested) { stop.ThrowIfCancellationRequested(); }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            acknowledged?.TrySetResult();
            interval.Dispose();
        }
    }
}
