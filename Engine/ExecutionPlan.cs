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
    internal Guid? TestImage { get; init; }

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
            var image = images[i] = images[i] with
            {
                Success = ActionFlow.Snapshot(images[i].Success),
                Failure = ActionFlow.Snapshot(images[i].Failure)
            };
            if (!ids.Add(image.Id))
                throw new ArgumentException($"이미지 ID 중복: {image.Id}");
            Validate(image.IntervalMs, image.Threshold);
            if (image.GroupId is not Guid id) continue;
            var group = groups[id];
            images[i] = image with
            {
                IntervalMs = image.InheritInterval ? group.IntervalMs : image.IntervalMs,
                Threshold = image.InheritThreshold ? group.Threshold : image.Threshold
            };
        }
        return this with { Images = images, Groups = groups.Values.ToArray() };
    }

    private static void Validate(int interval, double threshold)
    {
        if (interval < 0 || !double.IsFinite(threshold) || threshold is < 0 or > 1)
            throw new ArgumentException("인식 간격 또는 유사도가 올바르지 않습니다.");
    }
}
