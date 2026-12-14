namespace VisionFlow.Engine;

// Single worker. Deadlines use active elapsed time and never accumulate missed intervals.
internal sealed class ImageScheduler(ExecutionPlan plan, ExecutionContextState context)
{
    private readonly TimeSpan[] due = new TimeSpan[plan.Images.Count];
    private readonly TimeSpan[] allowed = new TimeSpan[plan.Images.Count];

    public TimeSpan? Next(int start)
    {
        TimeSpan? next = null;
        for (int i = start; i < due.Length; i++)
            if (context.Enabled(plan.Images[i]) && (next == null || due[i] < next)) next = due[i];
        return next;
    }

    public bool Ready(int i, TimeSpan now) => due[i] <= now && context.Enabled(plan.Images[i]);

    public bool Inspected(int i, TimeSpan now)
    {
        due[i] = now + TimeSpan.FromMilliseconds(plan.Images[i].IntervalMs);
        return now >= allowed[i];
    }

    public void ActionStarted(int i, TimeSpan now) =>
        allowed[i] = now + TimeSpan.FromMilliseconds(plan.Images[i].CooldownMs);
}
