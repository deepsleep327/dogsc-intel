using DogSC.Core.Editor;
using Xunit;

namespace DogSC.Core.Tests;

public class TimelineStructureEditingTests
{
    [Fact]
    public void 移动片段改变输出顺序()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2), (8, 2));
        Guid moved = edited.AuthoredSegments[0].Id;

        SourceSequence result = TimelineEditing.MoveSegment(edited, moved, 2, 10);

        Assert.Equal(3, result.AuthoredSegments.Count);
        Assert.Equal(moved, result.AuthoredSegments[2].Id);
        Assert.Equal(0, result.AuthoredSegments[2].SourceStart);
        Assert.Equal(6, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 移动到相同位置原样返回()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2));
        Guid id = edited.AuthoredSegments[1].Id;

        Assert.Same(edited, TimelineEditing.MoveSegment(edited, id, 1, 10));
    }

    [Fact]
    public void 越界移动索引被钳制()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2));
        Guid id = edited.AuthoredSegments[0].Id;

        SourceSequence result = TimelineEditing.MoveSegment(edited, id, 99, 10);

        Assert.Equal(id, result.AuthoredSegments[^1].Id);
    }

    [Fact]
    public void 不存在的片段拒绝移动()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2));

        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.MoveSegment(edited, Guid.NewGuid(), 0, 10));
        Assert.Equal(TimelineEditingErrorKind.SegmentNotFound, error.Kind);
    }

    [Fact]
    public void 还原中间被删除的源素材()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2));
        Guid previous = edited.AuthoredSegments[0].Id;
        Guid next = edited.AuthoredSegments[1].Id;
        Guid restored = Guid.NewGuid();

        SourceSequence result = TimelineEditing.RestoreGap(
            edited, previous, next, restored, 10);

        Assert.Equal(3, result.AuthoredSegments.Count);
        RecordingSegment middle = result.AuthoredSegments[1];
        Assert.Equal(restored, middle.Id);
        Assert.Equal(2, middle.SourceStart);
        Assert.Equal(2, middle.SourceDuration);
        Assert.Equal(6, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 源素材连续的片段没有可还原间隙()
    {
        Guid rightId = Guid.NewGuid();
        SourceSequence split = TimelineEditing.Split(
            SourceSequence.CreateFullRecording(),
            4,
            rightId,
            10);

        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.RestoreGap(
                split,
                split.AuthoredSegments[0].Id,
                rightId,
                Guid.NewGuid(),
                10));
        Assert.Equal(TimelineEditingErrorKind.NoRestorableSourceGap, error.Kind);
    }

    [Fact]
    public void 还原开头被剪掉的源素材()
    {
        SourceSequence edited = TimelineMapTests.Sequence((2, 6));
        Guid restored = Guid.NewGuid();

        SourceSequence result = TimelineEditing.RestoreLeadingGap(edited, restored, 10);

        RecordingSegment first = result.AuthoredSegments[0];
        Assert.Equal(restored, first.Id);
        Assert.Equal(0, first.SourceStart);
        Assert.Equal(2, first.SourceDuration);
        // 还原开头 0..2 与保留片段 2..8：输出时长 8（8..10 的尾部剪切仍在）。
        Assert.Equal(8, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 开头没有删除素材时拒绝还原()
    {
        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.RestoreLeadingGap(
                SourceSequence.CreateFullRecording(),
                Guid.NewGuid(),
                10));
        Assert.Equal(TimelineEditingErrorKind.NoRestorableSourceGap, error.Kind);
    }

    [Fact]
    public void 重排后开头间隙被其他片段占用时拒绝还原()
    {
        // A=[0,2] B=[4,6]；把 B 移到最前 → 输出 [B, A]。
        // 此时开头 0..4 的源间隙被 A 占用，不能整体还原。
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2));
        Guid second = edited.AuthoredSegments[1].Id;
        SourceSequence moved = TimelineEditing.MoveSegment(edited, second, 0, 10);

        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.RestoreLeadingGap(moved, Guid.NewGuid(), 10));
        Assert.Equal(TimelineEditingErrorKind.NoRestorableSourceGap, error.Kind);
    }

    [Fact]
    public void 重排后中间间隙被其他片段占用时拒绝还原()
    {
        // A=[0,2] B=[4,6]；把 B 移到最前 → 输出 [B, A]。
        // 输出相邻的 B、A 之间源区间 2..4 被谁都没有占用，可以还原；
        // 但 A 之前 0..2 被 B 占用 → RestoreGap 语义上无空隙可用，应拒绝而非抛越界异常。
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2));
        Guid second = edited.AuthoredSegments[1].Id;
        SourceSequence moved = TimelineEditing.MoveSegment(edited, second, 0, 10);

        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.RestoreGap(
                moved,
                moved.AuthoredSegments[0].Id,
                moved.AuthoredSegments[1].Id,
                Guid.NewGuid(),
                10));
        Assert.Equal(TimelineEditingErrorKind.NoRestorableSourceGap, error.Kind);
    }

    [Fact]
    public void 还原结尾被剪掉的源素材()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 6));
        Guid restored = Guid.NewGuid();

        SourceSequence result = TimelineEditing.RestoreTrailingGap(edited, restored, 10);

        RecordingSegment last = result.AuthoredSegments[^1];
        Assert.Equal(restored, last.Id);
        Assert.Equal(6, last.SourceStart);
        Assert.Equal(4, last.SourceDuration);
        Assert.Equal(10, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 交接点不存在时拒绝还原()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2), (8, 2));

        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.RestoreGap(
                edited,
                edited.AuthoredSegments[0].Id,
                edited.AuthoredSegments[2].Id,
                Guid.NewGuid(),
                10));
        Assert.Equal(TimelineEditingErrorKind.RestoreJunctionNotFound, error.Kind);
    }

    [Fact]
    public void 合并源素材连续且倍率一致的相邻片段()
    {
        Guid rightId = Guid.NewGuid();
        SourceSequence split = TimelineEditing.Split(
            SourceSequence.CreateFullRecording(),
            4,
            rightId,
            10);

        SourceSequence result = TimelineEditing.MergeAdjacent(
            split,
            split.AuthoredSegments[0].Id,
            rightId,
            10);

        RecordingSegment merged = Assert.Single(result.AuthoredSegments);
        Assert.Equal(0, merged.SourceStart);
        Assert.Equal(10, merged.SourceDuration);
        Assert.Equal(10, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 存在删除间隙的片段拒绝合并()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2));

        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.MergeAdjacent(
                edited,
                edited.AuthoredSegments[0].Id,
                edited.AuthoredSegments[1].Id,
                10));
        Assert.Equal(TimelineEditingErrorKind.CannotMergeDeletedGap, error.Kind);
    }

    [Fact]
    public void 倍率不同的相邻片段拒绝合并()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 2, 1), (2, 2, 2));

        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.MergeAdjacent(
                edited,
                edited.AuthoredSegments[0].Id,
                edited.AuthoredSegments[1].Id,
                10));
        Assert.Equal(TimelineEditingErrorKind.CannotMergeDifferentPlaybackRates, error.Kind);
    }

    [Fact]
    public void 合并与还原都保持缩放片段经重映射不丢失()
    {
        Guid rightId = Guid.NewGuid();
        SourceSequence split = TimelineEditing.Split(
            SourceSequence.CreateFullRecording(),
            4,
            rightId,
            10);
        TimelineMap oldMap = TimelineMap.Create(split, 10);
        var clips = new List<ZoomClip>
        {
            new(Guid.NewGuid(), 2, 4, 2, 0.5, 0.5),
        };

        SourceSequence merged = TimelineEditing.MergeAdjacent(
            split,
            split.AuthoredSegments[0].Id,
            rightId,
            10);
        TimelineMap newMap = TimelineMap.Create(merged, 10);
        IReadOnlyList<ZoomClip> remapped = ZoomClipTransforms.Remap(clips, oldMap, newMap);

        ZoomClip clip = Assert.Single(remapped);
        Assert.Equal(2, clip.StartTime, precision: 6);
        Assert.Equal(4, clip.Duration, precision: 6);
        Assert.Equal(clips[0].Id, clip.Id);
    }
}
