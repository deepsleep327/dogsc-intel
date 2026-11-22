using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC.Core.Project;

/// <summary>
/// 画布比例。持久化值沿用 macOS 版的中文字面量，保证工程文件互通。
/// </summary>
[JsonConverter(typeof(CanvasAspectRatioJsonConverter))]
public enum CanvasAspectRatio
{
    Adaptive,
    Landscape,
    Standard,
    Portrait,
    Square,
    StandardPortrait,
    Cinema,
    CinemaPortrait,
    Custom,
}

public static class CanvasAspectRatioValues
{
    public static IReadOnlyList<CanvasAspectRatio> All { get; } =
    [
        CanvasAspectRatio.Adaptive,
        CanvasAspectRatio.Landscape,
        CanvasAspectRatio.Standard,
        CanvasAspectRatio.Portrait,
        CanvasAspectRatio.Square,
        CanvasAspectRatio.StandardPortrait,
        CanvasAspectRatio.Cinema,
        CanvasAspectRatio.CinemaPortrait,
        CanvasAspectRatio.Custom,
    ];

    public static string ToRawValue(this CanvasAspectRatio ratio) => ratio switch
    {
        CanvasAspectRatio.Adaptive => "适应",
        CanvasAspectRatio.Landscape => "16:9",
        CanvasAspectRatio.Standard => "4:3",
        CanvasAspectRatio.Portrait => "9:16",
        CanvasAspectRatio.Square => "1:1",
        CanvasAspectRatio.StandardPortrait => "3:4",
        CanvasAspectRatio.Cinema => "2.39:1",
        CanvasAspectRatio.CinemaPortrait => "1:2.39",
        CanvasAspectRatio.Custom => "自定义",
        _ => throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "未知的画布比例。"),
    };

    public static bool TryParse(string? rawValue, out CanvasAspectRatio ratio)
    {
        foreach (CanvasAspectRatio candidate in All)
        {
            if (candidate.ToRawValue() == rawValue)
            {
                ratio = candidate;
                return true;
            }
        }

        ratio = default;
        return false;
    }
}

public sealed class CanvasAspectRatioJsonConverter : JsonConverter<CanvasAspectRatio>
{
    public override CanvasAspectRatio Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("画布比例需要字符串形式。");
        }

        string? rawValue = reader.GetString();
        if (!CanvasAspectRatioValues.TryParse(rawValue, out CanvasAspectRatio ratio))
        {
            throw new JsonException($"未知的画布比例：{rawValue}。");
        }

        return ratio;
    }

    public override void Write(Utf8JsonWriter writer, CanvasAspectRatio value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToRawValue());
    }
}
