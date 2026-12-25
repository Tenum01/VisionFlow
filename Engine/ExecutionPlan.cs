using System.Drawing;
using VisionFlow.Actions;
using VisionFlow.Capture;
using VisionFlow.Vision;

namespace VisionFlow.Engine;

internal sealed record GroupRule(Guid Id, bool Enabled = true, int IntervalMs = 1000, double Threshold = .9);

internal enum ScoreOutput { None, Success, Failure, Always }

internal sealed record ImageRule(Guid Id, Guid? GroupId = null, bool Enabled = true,
    int IntervalMs = 1000, double Threshold = .9, bool InheritInterval = true, bool InheritThreshold = true,
    Rectangle? Region = null, bool AllowBrightness = true, bool Edge = false,
    bool OnMiss = false, Point? RegisteredCenter = null,
    ActionDefinition[]? Success = null, ActionDefinition[]? Failure = null, ScoreOutput Output = ScoreOutput.Success, Rectangle? RegisteredArea = null)
{
    public static ImageRule ForRegistration(Guid? groupId, Rectangle? area) =>
        new(Guid.NewGuid(), groupId, Region: area, RegisteredArea: area,
            RegisteredCenter: area is { } r ? new Point(r.X + r.Width / 2, r.Y + r.Height / 2) : null,
            Success: [new HighlightStep(), new MouseStep(MouseOperation.Click)]);

    public int EffectiveInterval(GroupRule? group) =>
        InheritInterval && group != null ? group.IntervalMs : IntervalMs;

    public double EffectiveThreshold(GroupRule? group) =>
        InheritThreshold && group != null ? group.Threshold : Threshold;

    // Accept old project files without applying or writing the retired setting.
    [System.Text.Json.Serialization.JsonIgnore]
    public int CooldownMs => 0;
}

// Rules are supplied in display order. The project owns the cache and freezes edits until completion.
internal sealed record ExecutionPlan(WindowTarget Target, TemplateCache Templates, IReadOnlyList<ImageRule> Images,
    IReadOnlyList<GroupRule> Groups, bool ForegroundOnly = false, int? CycleLimit = null,
    InputMode Input = InputMode.Background, int ScanIntervalMs = 100)
{
    // A one-step test restricts scheduling without changing condition-visible activation flags.
    internal (Guid ImageId, bool Failure, int Index)? Test { get; init; }

    public ExecutionPlan Snapshot()
    {
        ArgumentNullException.ThrowIfNull(Target);
        ArgumentNullException.ThrowIfNull(Templates);
        if (ScanIntervalMs < 0) throw new ArgumentOutOfRangeException(nameof(ScanIntervalMs));
        if (CycleLimit <= 0) throw new ArgumentOutOfRangeException(nameof(CycleLimit));
        var groups = Groups.ToDictionary(g => g.Id);
        var images = Images.ToArray();
        if (images.Length == 0) throw new ArgumentException("등록된 이미지가 없습니다.");
        var ids = new HashSet<Guid>();
        foreach (var group in groups.Values) Validate(group.IntervalMs, group.Threshold);
        for (int i = 0; i < images.Length; i++)
        {
            var image = images[i];
            if (!ids.Add(image.Id))
                throw new ArgumentException($"이미지 ID 중복: {image.Id}");
            Validate(image.IntervalMs, image.Threshold);
            var group = image.GroupId is Guid id ? groups[id] : null;
            if (Test is { } test && image.Id == test.ImageId)
            {
                var steps = test.Failure ? image.Failure : image.Success;
                if (steps == null || (uint)test.Index >= (uint)steps.Length)
                    throw new InvalidOperationException("테스트할 액션을 다시 선택하세요.");
                var step = steps[test.Index];
                image = image with { Success = test.Failure ? [] : [step],
                    Failure = test.Failure ? [step] : [], OnMiss = test.Failure };
            }
            images[i] = image with
            {
                Success = ActionFlow.Snapshot(image.Success),
                Failure = ActionFlow.Snapshot(image.Failure),
                IntervalMs = image.EffectiveInterval(group),
                Threshold = image.EffectiveThreshold(group)
            };
        }
        if (Test is { } selected && !ids.Contains(selected.ImageId))
            throw new InvalidOperationException("테스트할 이미지를 다시 선택하세요.");
        return this with
        {
            Images = images, Groups = groups.Values.ToArray(),
            CycleLimit = Test == null ? CycleLimit : 1,
            ForegroundOnly = Test == null ? ForegroundOnly : Input == InputMode.Foreground
        };
    }

    private static void Validate(int interval, double threshold)
    {
        if (interval < 0 || !double.IsFinite(threshold) || threshold is < 0 or > 1)
            throw new ArgumentException("인식 간격 또는 유사도가 올바르지 않습니다.");
    }
}
