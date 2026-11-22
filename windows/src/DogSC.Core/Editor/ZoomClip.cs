using System.Text.Json;
using System.Text.Json.Serialization;
using DogSC.Core.Media;

namespace DogSC.Core.Editor;

[JsonConverter(typeof(ZoomEasingConverter))]
public enum ZoomEasing
{
    Smooth,
    Linear,
    EaseIn,
    EaseOut,
    Quadratic,
    Cubic,
    Quintic,
    Spring,
}

public sealed class ZoomEasingConverter : JsonConverter<ZoomEasing>
{
    public override ZoomEasing Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("缩放缓动需要字符串形式。");
        }

        return reader.GetString() switch
        {
            "linear" => ZoomEasing.Linear,
            "easeIn" => ZoomEasing.EaseIn,
            "easeOut" => ZoomEasing.EaseOut,
            "quadratic" => ZoomEasing.Quadratic,
            "cubic" => ZoomEasing.Cubic,
            "quintic" => ZoomEasing.Quintic,
            "spring" => ZoomEasing.Spring,
            _ => ZoomEasing.Smooth,
        };
    }

    public override void Write(
        Utf8JsonWriter writer,
        ZoomEasing value,
        JsonSerializerOptions options)
    {
        writer.WriteStringValue(value switch
        {
            ZoomEasing.Linear => "linear",
            ZoomEasing.EaseIn => "easeIn",
            ZoomEasing.EaseOut => "easeOut",
            ZoomEasing.Quadratic => "quadratic",
            ZoomEasing.Cubic => "cubic",
            ZoomEasing.Quintic => "quintic",
            ZoomEasing.Spring => "spring",
            _ => "smooth",
        });
    }
}

/// <summary>缩放关键帧，时间相对于片段起点。</summary>
public sealed record ZoomKeyframe
{
    [JsonConstructor]
    public ZoomKeyframe(
        double time,
        double scale = 2,
        double focusX = 0.5,
        double focusY = 0.5)
    {
        Time = double.IsFinite(time) ? Math.Max(time, 0) : 0;
        Scale = Math.Clamp(
            double.IsFinite(scale) ? scale : 2,
            1,
            ZoomClip.MaximumScale);
        FocusX = Math.Clamp(double.IsFinite(focusX) ? focusX : 0.5, 0, 1);
        FocusY = Math.Clamp(double.IsFinite(focusY) ? focusY : 0.5, 0, 1);
    }

    [JsonPropertyName("time")]
    public double Time { get; init; }

    [JsonPropertyName("scale")]
    public double Scale { get; init; }

    [JsonPropertyName("focusX")]
    public double FocusX { get; init; }

    [JsonPropertyName("focusY")]
    public double FocusY { get; init; }

    [JsonIgnore]
    public NormalizedPoint Focus => new(FocusX, FocusY);
}

/// <summary>
/// 输出时间线上的一段缩放。时间以输出时钟为准，主轨编辑时会随涟漪一起重映射。
/// 焦点使用录制画面的归一化坐标；有关键帧时按关键帧插值，否则使用整段倍率与缓动。
/// </summary>
public sealed record ZoomClip
{
    public const double MinimumScale = 1;

    public const double MaximumScale = 8;

    /// <summary>用户手动创建或裁切时保留的最短时长。</summary>
    public const double MinimumDuration = 0.6;

    [JsonConstructor]
    public ZoomClip(
        Guid id,
        double startTime,
        double duration,
        double scale = 2,
        double focusX = 0.5,
        double focusY = 0.5,
        ZoomEasing easing = ZoomEasing.Smooth,
        IReadOnlyList<ZoomKeyframe>? keyframes = null)
    {
        Id = id;
        StartTime = double.IsFinite(startTime) ? Math.Max(startTime, 0) : 0;
        Duration = double.IsFinite(duration) ? Math.Max(duration, 0) : 0;
        Scale = Math.Clamp(
            double.IsFinite(scale) ? scale : 2,
            MinimumScale,
            MaximumScale);
        FocusX = Math.Clamp(double.IsFinite(focusX) ? focusX : 0.5, 0, 1);
        FocusY = Math.Clamp(double.IsFinite(focusY) ? focusY : 0.5, 0, 1);
        Easing = easing;
        Keyframes = keyframes is { Count: > 0 } ? keyframes : null;
    }

    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("startTime")]
    public double StartTime { get; init; }

    [JsonPropertyName("duration")]
    public double Duration { get; init; }

    [JsonPropertyName("scale")]
    public double Scale { get; init; }

    [JsonPropertyName("focusX")]
    public double FocusX { get; init; }

    [JsonPropertyName("focusY")]
    public double FocusY { get; init; }

    [JsonPropertyName("easing")]
    public ZoomEasing Easing { get; init; }

    [JsonPropertyName("keyframes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ZoomKeyframe>? Keyframes { get; init; }

    [JsonIgnore]
    public double EndTime => StartTime + Duration;

    [JsonIgnore]
    public NormalizedPoint Focus => new(FocusX, FocusY);

    [JsonIgnore]
    public bool HasKeyframes => Keyframes is { Count: > 0 };

    /// <summary>
    /// 按值比较两条缩放片段集合。record 生成的相等对 Keyframes 列表退化为
    /// 引用比较，内容相同但重建过列表的片段会被判为不等，撤销栈因此堆积
    /// 等价快照；需要语义相等时使用本方法。
    /// </summary>
    public static bool DeepEquals(
        IReadOnlyList<ZoomClip>? left,
        IReadOnlyList<ZoomClip>? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            ZoomClip a = left[index];
            ZoomClip b = right[index];
            if (a.Id != b.Id
                || a.StartTime != b.StartTime
                || a.Duration != b.Duration
                || a.Scale != b.Scale
                || a.FocusX != b.FocusX
                || a.FocusY != b.FocusY
                || a.Easing != b.Easing)
            {
                return false;
            }

            IReadOnlyList<ZoomKeyframe> aKeyframes = a.Keyframes ?? [];
            IReadOnlyList<ZoomKeyframe> bKeyframes = b.Keyframes ?? [];
            if (aKeyframes.Count != bKeyframes.Count)
            {
                return false;
            }

            for (int keyframe = 0; keyframe < aKeyframes.Count; keyframe++)
            {
                if (aKeyframes[keyframe] != bKeyframes[keyframe])
                {
                    return false;
                }
            }
        }

        return true;
    }
}

public readonly record struct ZoomState(double Scale, NormalizedPoint Focus)
{
    public static ZoomState Identity => new(1, new NormalizedPoint(0.5, 0.5));

    public bool IsIdentity => Scale <= 1.0001;
}
