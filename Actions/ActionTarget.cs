using VisionFlow.Capture;
using VisionFlow.Engine;
using VisionFlow.Vision;

namespace VisionFlow.Actions;

internal sealed class InputInterruptedException(string reason) : Exception(reason);

// The engine lends the originating frame. A new capture invalidates the old sequence.
internal sealed class ActionTarget(ExecutionPlan plan, PlannedAction action, ExecutionContextState context,
    WindowCaptureSession session, ImageMatcher matcher, CaptureFrame source, Func<Task> focus) : IDisposable
{
    private CaptureFrame frame = source;
    private CancellationToken interval = context.Interval;
    private bool refresh;
    private bool requested;
    public MatchResult Match { get; private set; } = action.Match;

    public async Task EnsureFocusAsync()
    {
        if (!Active || Window.IsForeground) return;
        if (requested) throw new InputInterruptedException("포커스 변경");
        requested = true;
        await focus();
        await RefreshAsync();
        Check();
        Match = Inspect(action.ImageId);
        if (Match.Status != action.Match.Status) throw new InputInterruptedException("인식 조건 변경");
    }

    public WindowTarget Window => plan.Target;
    public CaptureCoordinates Coordinates => frame.Coordinates;
    public bool Active => plan.Input == InputMode.Foreground;
    public ExecutionContextState Context => context;
    public ImageRule Rule(Guid id) => plan.Images.First(x => x.Id == id);

    public void Check(bool cleanup = false)
    {
        if (cleanup && Active) return; // Only releases of previously submitted inputs.
        if (!cleanup)
        {
            context.Stop.ThrowIfCancellationRequested();
            if (Active && !Window.IsForeground) throw new InputInterruptedException("포커스 변경");
            if (interval.IsCancellationRequested || action.RunId != context.RunId ||
                action.Match.Generation != frame.Generation || frame.Sequence < action.Match.Sequence ||
                !session.IsCurrent(frame))
                throw new InvalidOperationException("실행 또는 캡처 프레임이 변경되었습니다.");
        }
        if (frame.Target != Window || !Window.IsValid())
            throw new InvalidOperationException("입력 대상 창 또는 포커스가 변경되었습니다.");
    }

    public async Task DelayAsync(int ms)
    {
        if (ms < 0) throw new ArgumentOutOfRangeException(nameof(ms));
        await context.WaitAsync(TimeSpan.FromMilliseconds(ms));
        refresh |= ms > 0;
    }

    public async Task ReadyAsync(bool input = false)
    {
        await context.WaitAsync(TimeSpan.Zero);
        if (input) await EnsureFocusAsync();
        if (interval.IsCancellationRequested || (input && refresh)) await RefreshAsync();
        context.Stop.ThrowIfCancellationRequested();
        if (input) Check();
    }

    public async Task RefreshAsync() => await TryRefreshAsync(null);

    public async Task<bool> TryRefreshAsync(TimeSpan? deadline)
    {
        while (true)
        {
            await context.WaitAsync(TimeSpan.Zero);
            interval = context.Interval;
            refresh = true;
            CaptureResult result;
            var left = deadline - context.Elapsed;
            if (left <= TimeSpan.Zero) return false;
            var timeout = left is TimeSpan limit && limit < TimeSpan.FromSeconds(1)
                ? limit : TimeSpan.FromSeconds(1);
            try { result = await session.GetNextFrameAsync(timeout, interval); }
            catch (OperationCanceledException) when (interval.IsCancellationRequested) { continue; }
            if (result.Frame != null)
            {
                frame.Dispose();
                frame = result.Frame;
                context.Stop.ThrowIfCancellationRequested();
                if (interval.IsCancellationRequested) continue;
                if (frame.Generation != action.Match.Generation || frame.Target != Window ||
                    frame.Coordinates.ClientBounds.Size != action.Coordinates.ClientBounds.Size ||
                    !session.IsCurrent(frame))
                    throw new InvalidOperationException("대상 창이나 크기가 변경되었습니다.");
                refresh = false;
                return true;
            }
            if (result.Status == CaptureStatus.TimedOut && deadline <= context.Elapsed) return false;
            if (result.Status is CaptureStatus.TargetClosed or CaptureStatus.Stopped)
                throw new InvalidOperationException($"액션 캡처 실패: {result.Status}");
            var remaining = (deadline - context.Elapsed)?.TotalMilliseconds ?? 100;
            if (remaining <= 0) return false;
            await DelayAsync((int)Math.Ceiling(Math.Min(100, remaining)));
        }
    }

    public MatchResult Inspect(Guid id)
    {
        var rule = Rule(id);
        using var vision = VisionFrame.Create(frame);
        var result = matcher.Match(vision, plan.Templates.Get(id), rule.Region, rule.Threshold,
            rule.AllowBrightness, rule.Edge, context.Stop);
        context.Stop.ThrowIfCancellationRequested();
        if (interval.IsCancellationRequested || !session.IsCurrent(frame))
            throw new RecognitionException(id, MatchStatus.InvalidFrame);
        if (result.Status is not (MatchStatus.Matched or MatchStatus.NotFound))
            throw new RecognitionException(id, result.Status);
        return result;
    }

    public System.Drawing.Point Resolve(Position position)
    {
        var match = Match;
        if ((position.Origin is Anchor.Center or Anchor.TopLeft) && frame.Sequence != match.Sequence)
        {
            if (match.Status != MatchStatus.Matched) throw new InvalidOperationException("검출 위치가 없습니다.");
            match = Inspect(action.ImageId);
        }
        return InputCoordinates.Resolve(position, match, Rule(action.ImageId).RegisteredCenter,
            Coordinates.ClientBounds.Size);
    }

    public CaptureFrame Current => frame;
    public void Dispose() => frame.Dispose();
}
