using System.Text.Json.Serialization;

namespace DogSC.Core.Project;

/// <summary>以屏幕归一化坐标表示的区域，原点在左上。</summary>
public sealed record NormalizedRect
{
    [JsonConstructor]
    public NormalizedRect(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    [JsonPropertyName("x")]
    public double X { get; }

    [JsonPropertyName("y")]
    public double Y { get; }

    [JsonPropertyName("width")]
    public double Width { get; }

    [JsonPropertyName("height")]
    public double Height { get; }

    public NormalizedRect Constrained()
    {
        // 先把原点钳到「留出最小尺寸」的范围内，再夹宽高；
        // 否则 X 接近 1 时宽度的下限 0.02 与上限 1-safeX 会互相矛盾，产生零宽区域。
        const double minimumSize = 0.02;
        double safeX = Math.Clamp(X, 0, Math.Max(1 - minimumSize, 0));
        double safeY = Math.Clamp(Y, 0, Math.Max(1 - minimumSize, 0));
        return new NormalizedRect(
            safeX,
            safeY,
            Math.Clamp(Width, minimumSize, Math.Max(1 - safeX, minimumSize)),
            Math.Clamp(Height, minimumSize, Math.Max(1 - safeY, minimumSize)));
    }
}

/// <summary>摄像头采集分辨率。</summary>
public sealed record CameraCaptureResolution
{
    [JsonConstructor]
    public CameraCaptureResolution(int width, int height)
    {
        Width = width;
        Height = height;
    }

    [JsonPropertyName("width")]
    public int Width { get; }

    [JsonPropertyName("height")]
    public int Height { get; }

    [JsonIgnore]
    public string Id => $"{Width}x{Height}";

    [JsonIgnore]
    public string ResolutionLabel => (Width, Height) switch
    {
        (3840, 2160) or (4096, 2160) => "4K",
        (2560, 1440) => "1440p",
        (1920, 1080) => "1080p",
        (1280, 720) => "720p",
        _ => $"{Width}×{Height}",
    };

    [JsonIgnore]
    public string AspectRatioLabel
    {
        get
        {
            int divisor = GreatestCommonDivisor(Width, Height);
            return $"{Width / divisor}:{Height / divisor}";
        }
    }

    [JsonIgnore]
    public string Label => $"{ResolutionLabel} · {AspectRatioLabel} · {Width}×{Height}";

    private static int GreatestCommonDivisor(int lhs, int rhs)
    {
        int a = Math.Max(Math.Abs(lhs), 1);
        int b = Math.Max(Math.Abs(rhs), 1);
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return Math.Max(a, 1);
    }
}

public readonly record struct CaptureDimensions(int Width, int Height)
{
    /// <summary>把尺寸压到 H.264 友好的偶数列宽高范围内，且不放大。</summary>
    public static CaptureDimensions H264Compatible(
        int sourceWidth,
        int sourceHeight,
        int maximumWidth = 4096,
        int maximumHeight = 2304)
    {
        int safeWidth = Math.Max(sourceWidth, 2);
        int safeHeight = Math.Max(sourceHeight, 2);
        double scale = Math.Min(
            1,
            Math.Min((double)maximumWidth / safeWidth, (double)maximumHeight / safeHeight));
        int width = Math.Max((int)Math.Floor(safeWidth * scale) / 2 * 2, 2);
        int height = Math.Max((int)Math.Floor(safeHeight * scale) / 2 * 2, 2);
        return new CaptureDimensions(width, height);
    }

    public CaptureDimensions Applying(CaptureResolutionLimit limit)
    {
        if (limit == CaptureResolutionLimit.Native)
        {
            return this;
        }

        int longEdge = limit == CaptureResolutionLimit.Uhd ? 3840 : 1920;
        int shortEdge = limit == CaptureResolutionLimit.Uhd ? 2160 : 1080;
        bool landscape = Width >= Height;
        return H264Compatible(
            Width,
            Height,
            landscape ? longEdge : shortEdge,
            landscape ? shortEdge : longEdge);
    }
}
