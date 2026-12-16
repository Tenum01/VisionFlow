namespace VisionFlow.Engine;

// Single worker. Deadlines use active elapsed time and never accumulate missed intervals.
internal sealed class ImageScheduler(ExecutionPlan plan, ExecutionContextState context)
{
    private readonly TimeSpan[] due = new TimeSpan[plan.Images.Count];
    private TimeSpan nextScan;

    public TimeSpan? Next(int start)
    {
        TimeSpan? next = null;
        for (int i = start; i < due.Length; i++)
            if (context.Enabled(plan.Images[i]) && (next == null || due[i] < next)) next = due[i];
        return next < nextScan ? nextScan : next;
    }

    public bool Ready(int i, TimeSpan now) => due[i] <= now && context.Enabled(plan.Images[i]);

    public void ActionStarted(int i, TimeSpan now) =>
        due[i] = now + TimeSpan.FromMilliseconds(plan.Images[i].IntervalMs);

    public void ScanCompleted(TimeSpan now) =>
        nextScan = now + TimeSpan.FromMilliseconds(plan.ScanIntervalMs);
}
