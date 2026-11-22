using DogSC.Core.Editor;
using Xunit;

namespace DogSC.Core.Tests;

public class ExportPlanTests
{
    [Fact]
    public void 向上取整覆盖最后不足一帧的素材()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 4.006);
        var plan = new ExportPlan(map, 60);

        Assert.Equal(241, plan.TotalFrames);
        Assert.Equal(241 / 60.0, plan.EncodedDuration, precision: 6);
    }

    [Fact]
    public void 整数时长不额外多出一帧()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 3);
        var plan = new ExportPlan(map, 60);

        Assert.Equal(180, plan.TotalFrames);
        Assert.Equal(3, plan.EncodedDuration);
    }

    [Fact]
    public void 帧映射遵守剪切与倍速()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 2, 1), (2, 2, 2));
        var map = TimelineMap.Create(sequence, 4);
        var plan = new ExportPlan(map, 60);

        ExportFrame first = Assert.IsType<ExportFrame>(plan.FrameAt(0));
        Assert.Equal(0, first.OutputTime);
        Assert.Equal(map.Segments[0].Id, first.SegmentId);
        Assert.Equal(0, first.SourceTime);

        ExportFrame boundary = Assert.IsType<ExportFrame>(plan.FrameAt(120));
        Assert.Equal(2, boundary.OutputTime);
        Assert.Equal(map.Segments[1].Id, boundary.SegmentId);
        Assert.Equal(2, boundary.SourceTime);

        ExportFrame middle = Assert.IsType<ExportFrame>(plan.FrameAt(150));
        Assert.Equal(2.5, middle.OutputTime);
        Assert.Equal(3, middle.SourceTime);

        ExportFrame last = Assert.IsType<ExportFrame>(plan.FrameAt(179));
        Assert.Equal(map.Segments[1].Id, last.SegmentId);
        Assert.Equal(3.9666666, last.SourceTime, precision: 5);
    }

    [Fact]
    public void 越界帧返回空()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 3);
        var plan = new ExportPlan(map, 60);

        Assert.Null(plan.FrameAt(-1));
        Assert.Null(plan.FrameAt(plan.TotalFrames));
    }

    [Fact]
    public void 拒绝非法帧率()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 3);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ExportPlan(map, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExportPlan(map, 240));
    }

    [Fact]
    public void 区间导出只覆盖选定范围()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 10);
        var plan = new ExportPlan(map, 60, 2, 4);

        Assert.Equal(120, plan.FirstFrame);
        Assert.Equal(120, plan.TotalFrames);
        Assert.Equal(2, plan.OutputTimeAt(0));
        Assert.Equal(2, plan.EncodedDuration, precision: 6);

        ExportFrame first = Assert.IsType<ExportFrame>(plan.FrameAt(0));
        Assert.Equal(120, first.Index);
        Assert.Equal(2, first.OutputTime);
        Assert.Null(plan.FrameAt(-1));
        Assert.Null(plan.FrameAt(plan.TotalFrames));
    }

    [Fact]
    public void 区间导出遵守剪切与倍速映射()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 2), (4, 2));
        var map = TimelineMap.Create(sequence, 10);
        var plan = new ExportPlan(map, 60, 0, map.OutputDuration);

        ExportFrame last = Assert.IsType<ExportFrame>(plan.FrameAt(plan.TotalFrames - 1));
        Assert.Equal(map.Segments[1].Id, last.SegmentId);
        Assert.Equal(5.9833333, last.SourceTime, precision: 4);
    }

    [Fact]
    public void 拒绝非法导出区间()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 10);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ExportPlan(map, 60, 5, 5));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ExportPlan(map, 60, 4, 2));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ExportPlan(map, 60, -1, 5));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ExportPlan(map, 60, 0, 11));
    }

    [Fact]
    public void 整片构造与全长区间等价()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 10);
        var whole = new ExportPlan(map, 60);
        var range = new ExportPlan(map, 60, 0, map.OutputDuration);

        Assert.Equal(whole.TotalFrames, range.TotalFrames);
        Assert.Equal(whole.FirstFrame, range.FirstFrame);
        Assert.Equal(whole.EncodedDuration, range.EncodedDuration, precision: 9);
    }

    [Fact]
    public void 亚帧选区包含起点所在帧()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 10);
        var plan = new ExportPlan(map, 30, 9.99, 10);

        Assert.Equal(299, plan.FirstFrame);
        Assert.Equal(1, plan.TotalFrames);
        ExportFrame frame = Assert.IsType<ExportFrame>(plan.FrameAt(0));
        Assert.Equal(299 / 30.0, frame.OutputTime, precision: 6);
    }

    [Fact]
    public void 帧对齐起点从该帧开始()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 10);
        var plan = new ExportPlan(map, 60, 2, 4);

        Assert.Equal(120, plan.FirstFrame);
        Assert.Equal(120, plan.TotalFrames);
    }
}
