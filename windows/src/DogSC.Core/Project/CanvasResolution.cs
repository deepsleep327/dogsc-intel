using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC.Core.Project;

/// <summary>
/// 导出画布分辨率。持久化值沿用 macOS 版的中文字面量。
/// </summary>
[JsonConverter(typeof(CanvasResolutionJsonConverter))]
public enum CanvasResolution
{
    Source,
    FullHD,
    QuadHD,
    UltraHD,
}

public static class CanvasResolutionValues
{
    public static IReadOnlyList<CanvasResolution> All { get; } =
    [
        CanvasResolution.Source,
        CanvasResolution.FullHD,
        CanvasResolution.QuadHD,
        CanvasResolution.UltraHD,
    ];

    public static string ToRawValue(this CanvasResolution resolution) => resolution switch
    {
        CanvasResolution.Source => "原始素材",
        CanvasResolution.FullHD => "1080p",
        CanvasResolution.QuadHD => "1440p",
        CanvasResolution.UltraHD => "4K",
        _ => throw new ArgumentOutOfRangeException(nameof(resolution), resolution, "未知的导出分辨率。"),
    };

    /// <summary>返回短边与长边像素；原始素材没有固定预设。</summary>
    public static (int Short, int Long)? PresetEdges(this CanvasResolution resolution) => resolution switch
    {
        CanvasResolution.Source => null,
        CanvasResolution.FullHD => (1080, 1920),
        CanvasResolution.QuadHD => (1440, 2560),
        CanvasResolution.UltraHD => (2160, 3840),
        _ => throw new ArgumentOutOfRangeException(nameof(resolution), resolution, "未知的导出分辨率。"),
    };

    public static bool TryParse(string? rawValue, out CanvasResolution resolution)
    {
        foreach (CanvasResolution candidate in All)
        {
            if (candidate.ToRawValue() == rawValue)
            {
                resolution = candidate;
                return true;
            }
        }

        resolution = default;
        return false;
    }
}

public sealed class CanvasResolutionJsonConverter : JsonConverter<CanvasResolution>
{
    public override CanvasResolution Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? rawValue = reader.GetString();
        if (!CanvasResolutionValues.TryParse(rawValue, out CanvasResolution resolution))
        {
            throw new JsonException($"未知的导出分辨率：{rawValue}。");
        }

        return resolution;
    }

    public override void Write(Utf8JsonWriter writer, CanvasResolution value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToRawValue());
    }
}
