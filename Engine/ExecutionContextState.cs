namespace VisionFlow.Engine;

// Each execution overlays its own flags. A stopped run cannot mutate a later run or the project.
internal sealed class ExecutionContextState
{
    private readonly object gate;
    private readonly ExecutionClock clock;
    private readonly Dictionary<Guid, bool> images, groups;
    private readonly Dictionary<Guid, bool> imageOverrides = new(), groupOverrides = new();
    private bool stopped;

    internal ExecutionContextState(ExecutionPlan plan, object gate, ExecutionClock clock, CancellationToken stop)
    {
        this.gate = gate;
        this.clock = clock;
        Stop = stop;
        images = plan.Images.ToDictionary(i => i.Id, i => i.Enabled);
        groups = plan.Groups.ToDictionary(g => g.Id, g => g.Enabled);
    }

    internal long RunId { get; init; }
    internal Action RequestPause { get; set; } = null!;
    internal CancellationToken Interval => clock.Interval;
    internal TimeSpan Elapsed => clock.Now;
    internal Func<Task>? OnResume { set => clock.OnResume = value; }
    internal Action? OnHold { set => clock.OnHold = value; }

    public CancellationToken Stop { get; }
    public Task WaitAsync(TimeSpan delay) => clock.WaitAsync(delay);
    public bool ImageEnabled(Guid id) { lock (gate) return imageOverrides.GetValueOrDefault(id, images[id]); }
    public bool GroupEnabled(Guid id) { lock (gate) return groupOverrides.GetValueOrDefault(id, groups[id]); }
    internal bool Enabled(ImageRule image) => ImageEnabled(image.Id) &&
        (image.GroupId is not Guid group || GroupEnabled(group));

    public void SetImage(Guid id, bool enabled) => Set(id, enabled, images, imageOverrides);
    public void SetGroup(Guid id, bool enabled) => Set(id, enabled, groups, groupOverrides);

    private void Set(Guid id, bool enabled, Dictionary<Guid, bool> original, Dictionary<Guid, bool> changes)
    {
        lock (gate)
        {
            if (stopped) return;
            if (!original.ContainsKey(id)) throw new KeyNotFoundException(id.ToString());
            changes[id] = enabled;
        }
    }

    internal void Reset()
    {
        lock (gate)
        {
            stopped = true;
            imageOverrides.Clear();
            groupOverrides.Clear();
        }
    }
}
