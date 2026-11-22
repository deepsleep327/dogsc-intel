using System.Text.Json.Serialization;

namespace DogSC.Core.Editor;

/// <summary>
/// 主录屏中保留下来的一个片段。数组顺序就是输出顺序；
/// 输出起点由前序片段累加得出，不单独持久化，避免裁切后出现两份互相矛盾的时间。
/// 字段名与 macOS 版 RecordingSegment 保持一致。
/// </summary>
public sealed record RecordingSegment
{
    /// <summary>编辑器允许的最大压缩倍率，与 macOS 版一致。</summary>
    public const double MinimumPlaybackRate = 1;

    public const double MaximumPlaybackRate = 100;

    [JsonConstructor]
    public RecordingSegment(
        Guid id,
        double sourceStart,
        double sourceDuration,
        double playbackRate = 1)
    {
        Id = id;
        SourceStart = sourceStart;
        SourceDuration = sourceDuration;
        PlaybackRate = double.IsFinite(playbackRate) && playbackRate > 0
            ? playbackRate
            : 1;
    }

    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("sourceStart")]
    public double SourceStart { get; init; }

    [JsonPropertyName("sourceDuration")]
    public double SourceDuration { get; init; }

    /// <summary>源素材秒数 / 输出秒数；1 表示原速。</summary>
    [JsonPropertyName("playbackRate")]
    public double PlaybackRate { get; init; }

    [JsonIgnore]
    public double SourceEnd => SourceStart + SourceDuration;

    [JsonIgnore]
    public double OutputDuration => SourceDuration / PlaybackRate;
}
