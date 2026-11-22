using System.Text.Json.Serialization;

namespace DogSC.Core.Project;

/// <summary>
/// 锚定在原始录制时间上的剪辑标记，不是渲染轨道。
/// 按吸附编辑、变速与撤销共用同一个源时间。
/// </summary>
public sealed record RecordingMarker
{
    public RecordingMarker(Guid id, double sourceTime, int number)
    {
        Id = id;
        SourceTime = double.IsFinite(sourceTime) ? Math.Max(sourceTime, 0) : 0;
        Number = Math.Max(number, 1);
    }

    [JsonPropertyName("id")]
    public Guid Id { get; }

    [JsonPropertyName("sourceTime")]
    public double SourceTime { get; }

    [JsonPropertyName("number")]
    public int Number { get; }
}
