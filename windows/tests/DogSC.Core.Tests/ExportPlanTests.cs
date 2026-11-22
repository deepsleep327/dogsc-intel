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
}
