using OpenCvSharp;
using VisionFlow.Capture;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace VisionFlow.Vision;

// One sequential worker owns the score buffer. Native exceptions and cancellation propagate.
internal sealed class ImageMatcher : IDisposable
{
    private readonly Mat scores = new();

    public MatchResult Match(VisionFrame frame, ImageTemplate template, Rectangle? region = null,
        double threshold = 0.90, bool allowBrightness = true, bool edge = false,
        CancellationToken cancellationToken = default, int? stripRows = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!double.IsFinite(threshold) || threshold is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(threshold));
        if (stripRows <= 0) throw new ArgumentOutOfRangeException(nameof(stripRows));

        CaptureFrame source = frame.Source;
        MatchResult Failure(MatchStatus status) => new(status, source.Generation, source.Sequence);
        if (source.IsDisposed) return Failure(MatchStatus.InvalidFrame);
        var coordinates = source.Coordinates;
        var size = coordinates.ClientBounds.Size;
        var roi = region ?? new Rectangle(Point.Empty, size);
        if (roi.Width <= 0 || roi.Height <= 0 || roi.X < 0 || roi.Y < 0 ||
            roi.X > size.Width - roi.Width || roi.Y > size.Height - roi.Height)
            return Failure(MatchStatus.InvalidRegion);
        if (template.Color.IsDisposed || template.Color.Width > roi.Width || template.Color.Height > roi.Height)
            return Failure(MatchStatus.InvalidTemplate);

        var method = edge ? (allowBrightness ? Comparison.EnhancedEdge : Comparison.Edge)
            : allowBrightness && !template.IsFlat ? Comparison.Brightness : Comparison.Color;
        var needle = edge ? template.GetEdges(allowBrightness) : template.Color;
        var mask = edge ? template.EdgeMask : template.Mask;
        InputArray coverage = mask == null ? default : (InputArray)mask;
        double scale = 255.0 * 255 * 3 * template.Count;
        if (edge)
        {
            scale = Cv2.Norm(needle, NormTypes.L2SQR, coverage);
            if (scale == 0) return Failure(MatchStatus.InvalidTemplate);
        }

        var mode = method == Comparison.Brightness ? TemplateMatchModes.CCoeffNormed : TemplateMatchModes.SqDiff;
        var start = coordinates.ClientToFrame(roi.Location);
        int rows = roi.Height - needle.Height + 1;
        double best = double.NegativeInfinity;
        using var search = frame.GetRegion(new Rect(start.X, start.Y, roi.Width, roi.Height), method);
        for (int offset = 0; offset < rows;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(stripRows ?? rows, rows - offset);
            // Overlap source strips by h-1 so each candidate origin is evaluated once.
            using var area = search.SubMat(new Rect(0, offset, roi.Width, count + needle.Height - 1));
            Cv2.MatchTemplate(area, needle, scores, mode, coverage);
            cancellationToken.ThrowIfCancellationRequested();

            // A maximum below the threshold rules out the entire strip. For hits,
            // keep scanning in display order so the first qualifying location wins.
            if (method == Comparison.Brightness && mask == null && scores.Total() > 1)
            {
                Cv2.MinMaxLoc(scores, out double _, out double maximum);
                if (maximum >= -1 && maximum < threshold)
                {
                    best = Math.Max(best, maximum);
                    offset += count;
                    continue;
                }
            }

            for (int y = 0; y < scores.Rows; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = scores.RowSpan<float>(y);
                for (int x = 0; x < row.Length; x++)
                {
                    double raw = row[x];
                    // Masked correlation can be undefined on uniform patches.
                    // Permit float rounding at +/-1, never promote an outlier to a hit.
                    if (!double.IsFinite(raw) || (method == Comparison.Brightness && Math.Abs(raw) > 1.00001))
                        continue;
                    // Convert squared error to similarity. Edge error is relative to active contours.
                    double score = method == Comparison.Brightness ? Math.Clamp(raw, -1, 1) :
                        Math.Max(0, 1 - Math.Sqrt(Math.Max(0, raw) / scale));
                    best = Math.Max(best, score);
                    if (score < threshold) continue;

                    var location = coordinates.RoiToFrame(roi, new Point(x, y + offset));
                    var extent = new System.Drawing.Size(needle.Width, needle.Height);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (source.IsDisposed) return Failure(MatchStatus.InvalidFrame);
                    return new(MatchStatus.Matched, source.Generation, source.Sequence, method, score,
                        new(coordinates.FrameToClient(location), extent), new(location, extent));
                }
            }
            offset += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (source.IsDisposed) return Failure(MatchStatus.InvalidFrame);
        return new(MatchStatus.NotFound, source.Generation, source.Sequence, method,
            double.IsFinite(best) ? best : null);
    }

    public void Dispose() => scores.Dispose();
}
