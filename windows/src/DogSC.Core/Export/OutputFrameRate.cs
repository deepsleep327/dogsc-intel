namespace DogSC.Core.Export;

/// <summary>
/// 输出帧率。数值与 macOS 版一致；90/120 仅用于兼容旧工程，不再出现在导出选项中。
/// </summary>
public enum OutputFrameRate
{
    Fps30 = 30,
    Fps60 = 60,
    Fps90 = 90,
    Fps120 = 120,
}

public static class OutputFrameRateValues
{
    public static IReadOnlyList<OutputFrameRate> ExportProductChoices { get; } =
    [
        OutputFrameRate.Fps30,
        OutputFrameRate.Fps60,
    ];

    public const OutputFrameRate CaptureEncodingQualityTarget = OutputFrameRate.Fps60;

    public static string Label(this OutputFrameRate frameRate) => $"{(int)frameRate} FPS";

    public static double FrameDuration(this OutputFrameRate frameRate) => 1.0 / (int)frameRate;
}
