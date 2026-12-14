using System.Drawing;

namespace VisionFlow.Vision;

internal enum MatchStatus { InvalidFrame, InvalidRegion, InvalidTemplate, InvalidScore, NotFound, Matched }
internal enum Comparison { Color, Brightness, Edge, EnhancedEdge }

internal readonly record struct MatchResult(MatchStatus Status, long Generation, long Sequence,
    Comparison? Method = null, double? Score = null, Rectangle? ClientArea = null, Rectangle? FrameArea = null)
{
    public Point? ClientCenter => ClientArea is { } r ? new(r.X + r.Width / 2, r.Y + r.Height / 2) : null;
    public Point? FrameCenter => FrameArea is { } r ? new(r.X + r.Width / 2, r.Y + r.Height / 2) : null;
}
