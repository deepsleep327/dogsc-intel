using System.Text.Json;
using System.Text.Json.Serialization;
using DogSC.Core.Project;

namespace DogSC.Core.Export;

[JsonConverter(typeof(ExportQualityConverter))]
public enum ExportQuality
{
    Compact,
    Standard,
    High,
}

public sealed class ExportQualityConverter : JsonConverter<ExportQuality>
{
    public override ExportQuality Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("导出质量需要字符串形式。");
        }

        return reader.GetString() switch
        {
            "compact" => ExportQuality.Compact,
            "high" => ExportQuality.High,
            _ => ExportQuality.Standard,
        };
    }

    public override void Write(
        Utf8JsonWriter writer,
        ExportQuality value,
        JsonSerializerOptions options)
    {
        writer.WriteStringValue(value switch
        {
            ExportQuality.Compact => "compact",
            ExportQuality.High => "high",
            _ => "standard",
        });
    }
}

/// <summary>
/// 单个工程持久化的导出选项。
/// 采集配置与画布样式不持有这些值：切换导出预设不得改写录制参数，
/// 也不得在视觉模型中引入第二个输出分辨率来源。
/// </summary>
public sealed record ExportSettings
{
    public ExportSettings(
        OutputFrameRate frameRate = OutputFrameRate.Fps60,
        CanvasResolution resolution = CanvasResolution.Source,
        ExportQuality quality = ExportQuality.Standard)
    {
        FrameRate = frameRate;
        Resolution = resolution;
        Quality = quality;
    }

    [JsonPropertyName("frameRate")]
    public OutputFrameRate FrameRate { get; init; }

    [JsonPropertyName("resolution")]
    public CanvasResolution Resolution { get; init; }

    [JsonPropertyName("quality")]
    public ExportQuality Quality { get; init; }

    /// <summary>
    /// 按源画面比例换算目标像素尺寸。预设以短边为基准，
    /// 例如 16:9 素材选择 1080p 得到 1920×1080，竖屏则得到 1080×1920。
    /// </summary>
    public (int Width, int Height) ResolveSize(int sourceWidth, int sourceHeight)
    {
        int width = MakeEven(Math.Max(sourceWidth, 2));
        int height = MakeEven(Math.Max(sourceHeight, 2));
        if (Resolution == CanvasResolution.Source
            || Resolution.PresetEdges() is not { } edges)
        {
            return (width, height);
        }

        bool landscape = width >= height;
        int shortEdge = edges.Short;
        if (landscape)
        {
            int targetHeight = MakeEven(shortEdge);
            int targetWidth = MakeEven(
                (int)Math.Round(width * (targetHeight / (double)height)));
            return (Math.Max(targetWidth, 2), Math.Max(targetHeight, 2));
        }
        else
        {
            int targetWidth = MakeEven(shortEdge);
            int targetHeight = MakeEven(
                (int)Math.Round(height * (targetWidth / (double)width)));
            return (Math.Max(targetWidth, 2), Math.Max(targetHeight, 2));
        }
    }

    private static int MakeEven(int value) => Math.Max(value / 2 * 2, 2);

    /// <summary>按质量档位计算 H.264 目标码率（不含音频）。</summary>
    public int ResolveVideoBitrate(int width, int height, int frameRate)
    {
        double bitsPerPixel = Quality switch
        {
            ExportQuality.Compact => 0.05,
            ExportQuality.High => 0.30,
            _ => 0.12,
        };
        double bitsPerSecond = Math.Max(width, 2)
            * (double)Math.Max(height, 2)
            * Math.Clamp(frameRate, 1, 120)
            * bitsPerPixel;
        return (int)Math.Clamp(bitsPerSecond, 3_000_000, 120_000_000);
    }

    /// <summary>质量优先 VBR 的编码器质量等级（0–100）。</summary>
    public int ResolveEncoderQuality() => Quality switch
    {
        ExportQuality.Compact => 10,
        ExportQuality.High => 100,
        _ => 60,
    };
}
