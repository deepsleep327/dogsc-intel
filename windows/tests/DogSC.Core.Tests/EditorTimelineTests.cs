using DogSC.Core.Editor;
using Xunit;

namespace DogSC.Core.Tests;

public class TimelineMapTests
{
    [Fact]
    public void 整段录制按原速映射()
    {
        TimelineMap map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 10);

        Assert.Equal(10, map.OutputDuration);
        ResolvedRecordingSegment segment = Assert.Single(map.Segments);
        Assert.Equal(TimelineMap.FullRecordingSegmentId, segment.Id);
        Assert.Equal(3, map.SourceTimeAt(3));
        Assert.Equal(4, map.OutputTimeForSourceTime(4));
        Assert.Null(map.SegmentAtOutputTime(10));
        Assert.Null(map.SourceTimeAt(10));
    }

    [Fact]
    public void 剪切后输出与源时间双向映射()
    {
        SourceSequence sequence = Sequence((0, 2), (4, 2));
        TimelineMap map = TimelineMap.Create(sequence, 10);

        Assert.Equal(4, map.OutputDuration);
        Assert.Equal(4.5, map.SourceTimeAt(2.5));
        Assert.Equal(2.5, map.OutputTimeForSourceTime(4.5));
        Assert.Equal(5, map.SourceTimeAt(3));
        Assert.Null(map.OutputTimeForSourceTime(3));
    }

    [Fact]
    public void 变速片段按倍率压缩输出时长()
    {
        SourceSequence sequence = Sequence((0, 4, 2));
        TimelineMap map = TimelineMap.Create(sequence, 4);

        Assert.Equal(2, map.OutputDuration);
        Assert.Equal(2, map.SourceTimeAt(1));
        Assert.Equal(1, map.OutputTimeForSourceTime(2));
    }

    [Fact]
    public void 顺序重排仍按输出顺序累加()
    {
        SourceSequence sequence = Sequence((4, 2), (0, 2));
        TimelineMap map = TimelineMap.Create(sequence, 10);

        Assert.Equal(4, map.OutputDuration);
        Assert.Equal(4, map.Segments[0].SourceStart);
        Assert.Equal(0, map.Segments[1].SourceStart);
        Assert.Equal(4, map.SourceTimeAt(0));
        Assert.Equal(0, map.SourceTimeAt(2));
    }

    [Fact]
    public void 拒绝重叠源区间()
    {
        SourceSequence sequence = Sequence((0, 4), (3, 3));
        TimelineMapException error = Assert.Throws<TimelineMapException>(
            () => TimelineMap.Create(sequence, 10));
        Assert.Equal(TimelineMapErrorKind.NonMonotonicSegments, error.Kind);
    }

    [Fact]
    public void 拒绝超出源时长()
    {
        SourceSequence sequence = Sequence((8, 4));
        TimelineMapException error = Assert.Throws<TimelineMapException>(
            () => TimelineMap.Create(sequence, 10));
        Assert.Equal(TimelineMapErrorKind.SegmentOutsideSource, error.Kind);
    }

    [Fact]
    public void 拒绝空剪辑序列()
    {
        TimelineMapException error = Assert.Throws<TimelineMapException>(
            () => TimelineMap.Create(SourceSequence.CreateEdited([]), 10));
        Assert.Equal(TimelineMapErrorKind.EmptyEditedSequence, error.Kind);
    }

    [Fact]
    public void 拒绝重复片段标识()
    {
        Guid id = Guid.NewGuid();
        SourceSequence sequence = SourceSequence.CreateEdited(
        [
            new RecordingSegment(id, 0, 2),
            new RecordingSegment(id, 2, 2),
        ]);

        TimelineMapException error = Assert.Throws<TimelineMapException>(
            () => TimelineMap.Create(sequence, 10));
        Assert.Equal(TimelineMapErrorKind.DuplicateSegmentId, error.Kind);
    }

    [Fact]
    public void 拒绝非正的主录屏时长()
    {
        TimelineMapException error = Assert.Throws<TimelineMapException>(
            () => TimelineMap.Create(SourceSequence.CreateFullRecording(), 0));
        Assert.Equal(TimelineMapErrorKind.InvalidFullSourceDuration, error.Kind);
    }

    internal static SourceSequence Sequence(
        params (double Start, double Duration, double Rate)[] segments)
    {
        return SourceSequence.CreateEdited(
            segments
                .Select(item => new RecordingSegment(
                    Guid.NewGuid(),
                    item.Start,
                    item.Duration,
                    item.Rate == 0 ? 1 : item.Rate))
                .ToList());
    }

    internal static SourceSequence Sequence(params (double Start, double Duration)[] segments) =>
        Sequence(segments.Select(item => (item.Start, item.Duration, 1.0)).ToArray());
}

public class TimelineEditingTests
{
    [Fact]
    public void 拆分保持总时长并生成两段()
    {
        SourceSequence result = TimelineEditing.Split(
            SourceSequence.CreateFullRecording(),
            4,
            Guid.NewGuid(),
            10);

        Assert.False(result.IsFullRecording);
        Assert.Equal(2, result.AuthoredSegments.Count);
        Assert.Equal(0, result.AuthoredSegments[0].SourceStart);
        Assert.Equal(4, result.AuthoredSegments[0].SourceDuration);
        Assert.Equal(4, result.AuthoredSegments[1].SourceStart);
        Assert.Equal(6, result.AuthoredSegments[1].SourceDuration);
        Assert.Equal(10, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 拆分点位于边缘被拒绝()
    {
        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.Split(
                SourceSequence.CreateFullRecording(),
                0,
                Guid.NewGuid(),
                10));
        Assert.Equal(TimelineEditingErrorKind.SplitOutsideSegment, error.Kind);
    }

    [Fact]
    public void 左裁切删除片段开头()
    {
        SourceSequence result = TimelineEditing.TrimLeft(
            SourceSequence.CreateFullRecording(),
            TimelineMap.FullRecordingSegmentId,
            2,
            10);

        RecordingSegment segment = Assert.Single(result.AuthoredSegments);
        Assert.Equal(2, segment.SourceStart);
        Assert.Equal(8, segment.SourceDuration);
        Assert.Equal(8, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 左裁切向外还原已删除素材()
    {
        SourceSequence edited = TimelineMapTests.Sequence((2, 6));
        Guid id = edited.AuthoredSegments[0].Id;

        SourceSequence result = TimelineEditing.TrimLeft(edited, id, -1, 10);

        RecordingSegment segment = Assert.Single(result.AuthoredSegments);
        Assert.Equal(1, segment.SourceStart);
        Assert.Equal(7, segment.SourceDuration);
        Assert.Equal(7, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 右裁切向外还原已删除素材()
    {
        SourceSequence edited = TimelineMapTests.Sequence((2, 6));
        Guid id = edited.AuthoredSegments[0].Id;

        SourceSequence result = TimelineEditing.TrimRight(edited, id, 8, 10);

        RecordingSegment segment = Assert.Single(result.AuthoredSegments);
        Assert.Equal(2, segment.SourceStart);
        Assert.Equal(8, segment.SourceDuration);
        Assert.Equal(8, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 右裁切超过可用源素材被拒绝()
    {
        SourceSequence edited = TimelineMapTests.Sequence((2, 6));
        Guid id = edited.AuthoredSegments[0].Id;

        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.TrimRight(edited, id, 9, 10));
        Assert.Equal(TimelineEditingErrorKind.TrimOutsideSegment, error.Kind);
    }

    [Fact]
    public void 左裁切不能占用相邻片段素材()
    {
        SourceSequence edited = TimelineMapTests.Sequence((2, 2), (4, 2));
        Guid second = edited.AuthoredSegments[1].Id;

        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.TrimLeft(edited, second, 1, 10));
        Assert.Equal(TimelineEditingErrorKind.TrimOutsideSegment, error.Kind);
    }

    [Fact]
    public void 删除中间片段后输出时长收缩()
    {
        SourceSequence edited = TimelineMapTests.Sequence((0, 2), (4, 2), (8, 2));
        Guid middle = edited.AuthoredSegments[1].Id;

        SourceSequence result = TimelineEditing.Remove(edited, middle, 10);

        Assert.Equal(2, result.AuthoredSegments.Count);
        Assert.Equal(4, TimelineMap.Create(result, 10).OutputDuration);
        Assert.DoesNotContain(result.AuthoredSegments, segment => segment.Id == middle);
    }

    [Fact]
    public void 不能删除最后一个片段()
    {
        TimelineEditingException error = Assert.Throws<TimelineEditingException>(
            () => TimelineEditing.Remove(
                SourceSequence.CreateFullRecording(),
                TimelineMap.FullRecordingSegmentId,
                10));
        Assert.Equal(TimelineEditingErrorKind.CannotRemoveFinalSegment, error.Kind);
    }

    [Fact]
    public void 变速改变输出时长且保持源区间()
    {
        SourceSequence result = TimelineEditing.SetPlaybackRate(
            SourceSequence.CreateFullRecording(),
            TimelineMap.FullRecordingSegmentId,
            4,
            10);

        RecordingSegment segment = Assert.Single(result.AuthoredSegments);
        Assert.Equal(0, segment.SourceStart);
        Assert.Equal(10, segment.SourceDuration);
        Assert.Equal(4, segment.PlaybackRate);
        Assert.Equal(2.5, TimelineMap.Create(result, 10).OutputDuration);
    }

    [Fact]
    public void 变速被限制在一到一百倍()
    {
        SourceSequence tooSlow = TimelineEditing.SetPlaybackRate(
            SourceSequence.CreateFullRecording(),
            TimelineMap.FullRecordingSegmentId,
            0.2,
            10);
        Assert.Equal(
            1,
            TimelineMap.Create(tooSlow, 10).Segments[0].PlaybackRate);

        SourceSequence tooFast = TimelineEditing.SetPlaybackRate(
            SourceSequence.CreateFullRecording(),
            TimelineMap.FullRecordingSegmentId,
            500,
            10);
        Assert.Equal(
            100,
            TimelineMap.Create(tooFast, 10).Segments[0].PlaybackRate);
    }

    [Fact]
    public void 拆分后两段可分别变速()
    {
        Guid rightId = Guid.NewGuid();
        SourceSequence split = TimelineEditing.Split(
            SourceSequence.CreateFullRecording(),
            4,
            rightId,
            10);
        SourceSequence result = TimelineEditing.SetPlaybackRate(split, rightId, 2, 10);
        TimelineMap map = TimelineMap.Create(result, 10);

        Assert.Equal(2, map.Segments.Count);
        Assert.Equal(4, map.Segments[0].OutputDuration);
        Assert.Equal(3, map.Segments[1].OutputDuration);
        Assert.Equal(7, map.OutputDuration);
    }
}

public class TimelineMediaPlanTests
{
    [Fact]
    public void 主轨切片覆盖全部输出时间()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 2), (4, 2));
        TimelineMap map = TimelineMap.Create(sequence, 10);

        IReadOnlyList<TimelineMediaSlice> slices = TimelineMediaPlan.Primary(map);

        Assert.Equal(2, slices.Count);
        Assert.Equal(0, slices[0].OutputStart);
        Assert.Equal(2, slices[1].OutputStart);
        Assert.Equal(0, slices[0].SourceStart);
        Assert.Equal(4, slices[1].SourceStart);
    }

    [Fact]
    public void 辅助音轨跟随剪切并跳过已删除区间()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 2), (4, 2));
        TimelineMap map = TimelineMap.Create(sequence, 10);

        IReadOnlyList<TimelineMediaSlice> slices = TimelineMediaPlan.Auxiliary(
            map,
            startOffset: 0.5,
            sourceDuration: 10,
            timelineDuration: 10);

        Assert.Equal(2, slices.Count);
        // 第一段 0..2s 的音频在 0.5s 后才开始。
        Assert.Equal(0.5, slices[0].OutputStart);
        Assert.Equal(0, slices[0].SourceStart);
        Assert.Equal(1.5, slices[0].Duration);
        // 第二段从源 4s 开始；音轨晚 0.5s 启动，对应音频 3.5s。
        Assert.Equal(2, slices[1].OutputStart);
        Assert.Equal(3.5, slices[1].SourceStart);
        Assert.Equal(2, slices[1].Duration);
    }

    [Fact]
    public void 音轨在片段变速时按倍率推进()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 4, 2));
        TimelineMap map = TimelineMap.Create(sequence, 4);

        IReadOnlyList<TimelineMediaSlice> slices = TimelineMediaPlan.Auxiliary(
            map,
            0,
            4,
            timelineDuration: 4);

        TimelineMediaSlice slice = Assert.Single(slices);
        Assert.Equal(2, slice.Duration);
        Assert.Equal(2, slice.SourceTimeScale);
        Assert.Equal(2, slice.SourceTimeAt(1));
    }

    [Fact]
    public void 辅助音轨在删除开头后从正确源位置开始()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((1, 1));
        TimelineMap map = TimelineMap.Create(sequence, 2);

        IReadOnlyList<TimelineMediaSlice> slices = TimelineMediaPlan.Auxiliary(
            map,
            startOffset: 0,
            sourceDuration: 2,
            timelineDuration: 2);

        TimelineMediaSlice slice = Assert.Single(slices);
        Assert.Equal(0, slice.OutputStart);
        Assert.Equal(1, slice.SourceStart);
        Assert.Equal(1, slice.Duration);
        Assert.Equal(1, slice.SourceTimeScale);
    }

    [Fact]
    public void 音轨起点晚于工程结尾时没有切片()
    {
        TimelineMap map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 1);

        IReadOnlyList<TimelineMediaSlice> slices = TimelineMediaPlan.Auxiliary(
            map,
            startOffset: 2,
            sourceDuration: 10,
            timelineDuration: 1);

        Assert.Empty(slices);
    }
}
