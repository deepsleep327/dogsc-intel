using System.Text.Json.Serialization;

namespace DogSC.Core.Editor;

/// <summary>
/// 工程中所有随时间变化的剪辑决策的唯一持有者。
/// Windows 编辑器首版只持久化主录屏序列，视觉轨道后续按同一结构扩展。
/// </summary>
public sealed record ProjectTimeline
{
    [JsonConstructor]
    public ProjectTimeline(
        SourceSequence? sourceSequence = null,
        IReadOnlyList<ZoomClip>? zoomClips = null)
    {
        SourceSequence = sourceSequence ?? SourceSequence.CreateFullRecording();
        ZoomClips = zoomClips ?? [];
    }

    [JsonPropertyName("sourceSequence")]
    public SourceSequence SourceSequence { get; init; }

    [JsonPropertyName("zoomClips")]
    public IReadOnlyList<ZoomClip> ZoomClips { get; init; } = [];
}
