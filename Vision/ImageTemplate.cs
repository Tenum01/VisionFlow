using System.IO;
using OpenCvSharp;

namespace VisionFlow.Vision;

internal sealed class ImageTemplate : IDisposable
{
    internal Mat Color { get; } = new();
    internal Mat? Mask { get; private set; }
    internal int Count { get; private set; }
    internal bool IsFlat { get; private set; }
    private Mat? edges, enhanced;
    internal Mat? EdgeMask { get; private set; }

    private ImageTemplate() { }

    public static ImageTemplate Load(string path, Configuration.ImageMask? mask = null)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length == 0) throw new InvalidDataException("빈 이미지 파일입니다.");
        using var decoded = Cv2.ImDecode(data, ImreadModes.Unchanged);
        if (mask == null) return Create(decoded);
        if (!mask.Valid || decoded.Width != mask.Width || decoded.Height != mask.Height ||
            decoded.Depth() != MatType.CV_8U || decoded.Channels() is not (1 or 3 or 4))
            throw new InvalidDataException("마스킹과 원본 이미지의 크기 또는 형식을 확인하세요.");

        using var pixels = new Mat();
        if (decoded.Channels() == 4) decoded.CopyTo(pixels);
        else Cv2.CvtColor(decoded, pixels, decoded.Channels() == 1
            ? ColorConversionCodes.GRAY2BGRA : ColorConversionCodes.BGR2BGRA);
        int stride = (mask.Width + 7) / 8;
        for (int y = 0; y < mask.Height; y++)
        {
            var row = pixels.RowSpan<Vec4b>(y);
            for (int x = 0; x < mask.Width; x++)
                if ((mask.Bits[y * stride + x / 8] & (128 >> (x % 8))) != 0)
                    row[x].Item3 = 0;
        }
        return Create(pixels);
    }

    public static ImageTemplate Create(Mat pixels)
    {
        if (pixels.Empty() || pixels.Dims != 2 || pixels.Depth() != MatType.CV_8U ||
            pixels.Channels() is not (1 or 3 or 4))
            throw new InvalidDataException("8비트 Gray, BGR 또는 BGRA 이미지가 필요합니다.");

        var template = new ImageTemplate();
        try
        {
            template.Count = checked(pixels.Rows * pixels.Cols);
            switch (pixels.Channels())
            {
                case 1:
                    Cv2.CvtColor(pixels, template.Color, ColorConversionCodes.GRAY2BGR);
                    break;
                case 3:
                    pixels.CopyTo(template.Color);
                    break;
                case 4:
                {
                    Cv2.CvtColor(pixels, template.Color, ColorConversionCodes.BGRA2BGR);
                    using var alpha = new Mat();
                    Cv2.ExtractChannel(pixels, alpha, 3);
                    int visible = Cv2.CountNonZero(alpha);
                    if (visible == 0) throw new InvalidDataException("이미지 전체가 투명합니다.");
                    if (visible < template.Count)
                    {
                        template.Mask = new Mat();
                        Cv2.Threshold(alpha, template.Mask, 0, 255, ThresholdTypes.Binary);
                        template.Count = visible;
                        using var hidden = new Mat();
                        Cv2.BitwiseNot(template.Mask, hidden);
                        template.Color.SetTo(Scalar.Black, hidden);
                    }
                    break;
                }
            }

            Cv2.MeanStdDev(template.Color, out Scalar _, out Scalar sd,
                template.Mask == null ? default(InputArray) : template.Mask);
            template.IsFlat = Math.Max(sd.Val0, Math.Max(sd.Val1, sd.Val2)) < 0.0001;
            return template;
        }
        catch { template.Dispose(); throw; }
    }

    internal Mat GetEdges(bool enhance)
    {
        if (EdgeMask == null)
        {
            // The crop has no neighbours beyond its outermost pixels. Ignore that
            // boundary and gradients introduced by the transparent background.
            var valid = new Mat(Color.Size(), MatType.CV_8UC1, Scalar.White);
            try
            {
                if (Mask != null)
                {
                    using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
                    Cv2.Erode(Mask, valid, kernel, iterations: 2);
                }
                Cv2.Rectangle(valid, new Rect(0, 0, valid.Width, valid.Height), Scalar.Black);
                EdgeMask = valid;
            }
            catch { valid.Dispose(); throw; }
        }
        return enhance ? enhanced ??= VisionFrame.MakeEdges(Color, true) : edges ??= VisionFrame.MakeEdges(Color, false);
    }

    public void Dispose()
    {
        enhanced?.Dispose();
        edges?.Dispose();
        EdgeMask?.Dispose();
        Mask?.Dispose();
        Color.Dispose();
    }
}
