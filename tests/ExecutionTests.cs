using VisionFlow.Actions;
using VisionFlow.Configuration;
using VisionFlow.Engine;
using VisionFlow.ViewModels;
using VisionFlow.Vision;
using Xunit;

namespace VisionFlow.Tests;

public sealed class ExecutionTests : IDisposable
{
    private readonly TestWindow window = new();
    private readonly TemplateCache cache = new();
    private readonly GroupRule group = new(Guid.NewGuid(), IntervalMs: 350, Threshold: .75);

    private ExecutionPlan Plan(ImageRule image) =>
        new(window.Target, cache, [image], [group]);

    public void Dispose()
    {
        cache.Dispose();
        window.Dispose();
    }

    [Theory]
    [InlineData(true, true, 350, .75)]
    [InlineData(true, false, 350, .9)]
    [InlineData(false, true, 1000, .75)]
    [InlineData(false, false, 1000, .9)]
    public void GroupInheritance_AgreesWithDisplayedValues(bool time, bool score, int ms, double threshold)
    {
        var rule = new ImageRule(Guid.NewGuid(), group.Id, InheritInterval: time, InheritThreshold: score);
        var row = new ImageItemViewModel(new ProjectImage("버튼", "button.png", rule), null)
        {
            Parent = new ImageItemViewModel(new ProjectGroup("그룹", group))
        };
        var effective = Plan(rule).Snapshot().Images.Single();
        Assert.Equal((ms, threshold), (effective.IntervalMs, effective.Threshold));
        Assert.Equal((ms, threshold), (row.IntervalMs, row.Threshold));
        Assert.Equal((1000, .9), (rule.IntervalMs, rule.Threshold));
    }

    [Fact]
    public void DisabledGroup_PreservesChildFlagsUntilReset()
    {
        var rule = new ImageRule(Guid.NewGuid(), group.Id);
        var plan = Plan(rule);
        var gate = new object();
        using var clock = new ExecutionClock(gate, default);
        var state = new ExecutionContextState(plan, gate, clock, default);
        state.SetGroup(group.Id, false);
        Assert.False(state.Enabled(rule));
        Assert.True(state.ImageEnabled(rule.Id));
        state.SetImage(rule.Id, false);
        state.SetGroup(group.Id, true);
        Assert.False(state.Enabled(rule));
        state.Reset();
        state.SetImage(rule.Id, false);
        Assert.True(state.Enabled(rule));
        Assert.True(rule.Enabled);
    }

    [Fact]
    public void Scheduler_SeparatesScanTimeFromActionInterval()
    {
        var rule = new ImageRule(Guid.NewGuid(), group.Id);
        var plan = Plan(rule).Snapshot();
        var gate = new object();
        using var clock = new ExecutionClock(gate, default);
        var scheduler = new ImageScheduler(plan, new ExecutionContextState(plan, gate, clock, default));
        scheduler.ScanCompleted(TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromMilliseconds(100), scheduler.Next(0));
        scheduler.ActionStarted(0, TimeSpan.FromMilliseconds(100));
        Assert.False(scheduler.Ready(0, TimeSpan.FromMilliseconds(449)));
        Assert.True(scheduler.Ready(0, TimeSpan.FromMilliseconds(450)));
    }

    [Fact]
    public void Snapshot_IsolatesKeyModifiersFromEdits()
    {
        int[] keys = [17];
        var rule = new ImageRule(Guid.NewGuid(), Success: [new KeyStep(65, Modifiers: keys)]);
        var copy = Plan(rule).Snapshot();
        keys[0] = 18;
        Assert.Equal(17, Assert.IsType<KeyStep>(copy.Images[0].Success![0]).Modifiers![0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActionTest_SelectsOnlyRequestedBranchAndStep(bool failure)
    {
        var image = new ImageRule(Guid.NewGuid(), Success: [new HighlightStep(), new DelayStep(42)],
            Failure: [new ControlStep(Control.Stop), new DelayStep(87)]);
        var plan = Plan(image) with { Test = (image.Id, failure, 1), ForegroundOnly = true };
        var snapshot = plan.Snapshot();
        var selected = snapshot.Images.Single();
        Assert.Equal(1, snapshot.CycleLimit);
        Assert.False(snapshot.ForegroundOnly);
        Assert.Equal(failure, selected.OnMiss);
        Assert.Empty((failure ? selected.Success : selected.Failure)!);
        Assert.Equal(new DelayStep(failure ? 87 : 42), Assert.Single((failure ? selected.Failure : selected.Success)!));
        Assert.Equal(2, image.Success!.Length);
        Assert.Equal(2, image.Failure!.Length);
    }

    [Fact]
    public void MissingTestStep_NeverFallsBackToFullSequence()
    {
        var image = ImageRule.ForRegistration(null, null);
        var plan = Plan(image) with { Test = (image.Id, false, -1) };
        Assert.Throws<InvalidOperationException>(() => plan.Snapshot());
    }

    [Fact]
    public void DuplicateImageId_RejectsRun()
    {
        var image = new ImageRule(Guid.NewGuid());
        var plan = Plan(image) with { Images = [image, image] };
        Assert.Throws<ArgumentException>(() => plan.Snapshot());
    }
}
