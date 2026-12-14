using VisionFlow.Vision;

namespace VisionFlow.Actions;

internal static class ImageWait
{
    public static async Task<bool> TestAsync(ActionTarget target, Guid id, bool present)
    {
        await target.RefreshAsync();
        return (target.Inspect(id).Status == MatchStatus.Matched) == present;
    }

    public static async Task<bool> UntilAsync(ActionTarget target, WaitStep step)
    {
        var start = target.Context.Elapsed;
        if (step.PollMs <= 0 || step.TimeoutMs < 0) throw new ArgumentOutOfRangeException(nameof(step));
        TimeSpan? deadline = step.TimeoutMs is int ms ? start + TimeSpan.FromMilliseconds(ms) : null;
        while (true)
        {
            if (!await target.TryRefreshAsync(deadline)) return false;
            bool found = (target.Inspect(step.Image).Status == MatchStatus.Matched) == step.Present;
            var remaining = step.TimeoutMs - (target.Context.Elapsed - start).TotalMilliseconds;
            if (remaining <= 0) return false;
            if (found) return true;
            await target.DelayAsync((int)Math.Ceiling(Math.Min(step.PollMs, remaining ?? step.PollMs)));
        }
    }
}
