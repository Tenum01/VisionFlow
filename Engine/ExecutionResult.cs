using VisionFlow.Vision;
using VisionFlow.Capture;

namespace VisionFlow.Engine;

internal readonly record struct PlannedAction(long RunId, Guid ImageId, MatchResult Match,
    CaptureCoordinates Coordinates = default);

internal sealed record ExecutionResult(long RunId, EndReason Reason, long Cycles, long Inspections,
    long Actions, TimeSpan? StopRequested, TimeSpan? LastWork, TimeSpan CleanedUp, Exception? Error);
