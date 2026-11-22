using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC.Core.Editor;

/// <summary>
/// 主录屏的剪辑决策。新录制或未剪辑的工程保持 <c>fullRecording</c>，
/// 只有第一次破坏性编辑才写入 <c>edited</c>；两者持久化字面量与 macOS 版一致。
/// </summary>
public sealed class SourceSequence : IEquatable<SourceSequence>
{
    public const string FullRecordingKind = "fullRecording";

    public const string EditedKind = "edited";

    [JsonConstructor]
    public SourceSequence(string kind, IReadOnlyList<RecordingSegment>? segments = null)
    {
        switch (kind)
        {
            case FullRecordingKind:
                Kind = FullRecordingKind;
                Segments = null;
                break;
            case EditedKind:
                ArgumentNullException.ThrowIfNull(segments);
                Kind = EditedKind;
                Segments = segments;
                break;
            default:
                throw new JsonException($"未知的主录屏序列类型：{kind}");
        }
    }

    [JsonPropertyName("kind")]
    public string Kind { get; }

    [JsonPropertyName("segments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RecordingSegment>? Segments { get; }

    [JsonIgnore]
    public bool IsFullRecording => Kind == FullRecordingKind;

    /// <summary>按输出顺序排列的片段；整段录制返回空集合。</summary>
    [JsonIgnore]
    public IReadOnlyList<RecordingSegment> AuthoredSegments => Segments ?? [];

    public static SourceSequence CreateFullRecording() => new(FullRecordingKind);

    public static SourceSequence CreateEdited(IReadOnlyList<RecordingSegment> segments) =>
        new(EditedKind, segments);

    public bool Equals(SourceSequence? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (Kind != other.Kind)
        {
            return false;
        }

        if (IsFullRecording)
        {
            return true;
        }

        return AuthoredSegments.SequenceEqual(other.AuthoredSegments);
    }

    public override bool Equals(object? obj) => obj is SourceSequence other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        foreach (RecordingSegment segment in AuthoredSegments)
        {
            hash.Add(segment);
        }

        return hash.ToHashCode();
    }
}
