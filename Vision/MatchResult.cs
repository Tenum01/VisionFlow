using System.Drawing;

namespace VisionFlow.Vision;

internal enum MatchStatus { InvalidFrame, InvalidRegion, InvalidTemplate, InvalidScore, NotFound, Matched }
internal enum Comparison { Color, Brightness, Edge, EnhancedEdge }

internal sealed class RecognitionException(Guid imageId, MatchStatus status)
    : InvalidOperationException(Describe(status))
{
    public Guid ImageId { get; } = imageId;

    public static string Describe(MatchStatus status) => status switch
    {
        MatchStatus.InvalidFrame => "캡처 화면을 사용할 수 없습니다.",
        MatchStatus.InvalidRegion => "인식 범위가 비어 있거나 대상 창을 벗어났습니다.",
        MatchStatus.InvalidTemplate => "이미지 크기나 비교할 특징을 확인해 주세요.",
        MatchStatus.InvalidScore => "유사도를 계산할 수 없습니다.",
        _ => "이미지 검사를 완료할 수 없습니다."
    };
}

internal readonly record struct MatchResult(MatchStatus Status, long Generation, long Sequence,
    Comparison? Method = null, double? Score = null, Rectangle? ClientArea = null, Rectangle? FrameArea = null)
{
    public Point? ClientCenter => ClientArea is { } r ? new(r.X + r.Width / 2, r.Y + r.Height / 2) : null;
    public Point? FrameCenter => FrameArea is { } r ? new(r.X + r.Width / 2, r.Y + r.Height / 2) : null;
}
