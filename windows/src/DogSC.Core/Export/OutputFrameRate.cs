using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC.Core.Export;

/// <summary>
/// 输出帧率。数值与 macOS 版一致；90/120 仅用于兼容旧工程，不再出现在导出选项中。
/// </summary>
[JsonConverter(typeof(OutputFrameRateJsonConverter))]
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

/// <summary>
/// 按数字读写并校验枚举域：25 或 0 这类未定义值在加载时直接拒绝，
/// 而不是静默接受、拖到导出阶段才暴露。
/// </summary>
public sealed class OutputFrameRateJsonConverter : JsonConverter<OutputFrameRate>
{
    public override OutputFrameRate Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        double value;
        if (reader.TokenType == JsonTokenType.Number)
        {
            value = reader.GetDouble();
        }
        else if (reader.TokenType == JsonTokenType.String
            && double.TryParse(
                reader.GetString(),
                System.Globalization.CultureInfo.InvariantCulture,
                out double parsed))
        {
            value = parsed;
        }
        else
        {
            throw new JsonException("输出帧率需要数字或字符串形式的数值。");
        }

        if (value != (int)value
            || !Enum.IsDefined(typeof(OutputFrameRate), (int)value))
        {
            throw new JsonException($"未定义的输出帧率：{value}。");
        }

        return (OutputFrameRate)(int)value;
    }

    public override void Write(
        Utf8JsonWriter writer,
        OutputFrameRate value,
        JsonSerializerOptions options)
    {
        writer.WriteNumberValue((int)value);
    }
}
