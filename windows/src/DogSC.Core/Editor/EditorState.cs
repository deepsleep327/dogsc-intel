namespace DogSC.Core.Editor;

/// <summary>
/// 一次可撤销的编辑状态：主录屏序列 + 缩放片段。
/// 主轨编辑会同步重映射缩放，撤销时必须一起恢复。
/// </summary>
public sealed class EditorState : IEquatable<EditorState>
{
    public EditorState(
        SourceSequence sequence,
        IReadOnlyList<ZoomClip>? zoomClips = null)
    {
        Sequence = sequence ?? throw new ArgumentNullException(nameof(sequence));
        ZoomClips = zoomClips?.ToArray() ?? [];
    }

    public SourceSequence Sequence { get; }

    public IReadOnlyList<ZoomClip> ZoomClips { get; }

    public bool Equals(EditorState? other)
    {
        return other is not null
            && Sequence.Equals(other.Sequence)
            && ZoomClip.DeepEquals(ZoomClips, other.ZoomClips);
    }

    public override bool Equals(object? obj) => Equals(obj as EditorState);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Sequence);
        foreach (ZoomClip clip in ZoomClips)
        {
            hash.Add(clip);
        }

        return hash.ToHashCode();
    }
}
