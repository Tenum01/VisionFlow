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
    bool OnMiss = false, int CooldownMs = 0, Point? RegisteredCenter = null,
    ActionDefinition[]? Success = null, ActionDefinition[]? Failure = null, ScoreOutput Output = ScoreOutput.Success, Rectangle? RegisteredArea = null);

// Rules are supplied in display order. The project owns the cache and freezes edits until completion.
internal sealed record ExecutionPlan(WindowTarget Target, TemplateCache Templates, IReadOnlyList<ImageRule> Images,
    IReadOnlyList<GroupRule> Groups, bool ForegroundOnly = false, int? CycleLimit = null,
    InputMode Input = InputMode.Background)
{
    // A one-step test restricts scheduling without changing condition-visible activation flags.
    internal Guid? TestImage { get; init; }

    public ExecutionPlan Snapshot()
    {
        ArgumentNullException.ThrowIfNull(Target);
        ArgumentNullException.ThrowIfNull(Templates);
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
            if (!ids.Add(image.Id) || image.CooldownMs < 0)
                throw new ArgumentException($"이미지 ID 중복 또는 잘못된 제한 시간: {image.Id}");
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
