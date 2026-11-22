using DogSC.Core.Editor;
using DogSC.Core.Media;
using Xunit;

namespace DogSC.Core.Tests;

public class PointerTrackTests
{
    [Fact]
    public void 指针位置随时间线性插值()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 2);
        var track = PointerTrack.Create(
            map,
            [Move(0, 0.1, 0.1), Move(1, 0.5, 0.5)]);

        PointerSample sample = Assert.IsType<PointerSample>(track.Evaluate(0.5));
        Assert.Equal(0.3, sample.Location.X, precision: 5);
        Assert.Equal(0.3, sample.Location.Y, precision: 5);
    }

    [Fact]
    public void 剪切后指针事件跳过已删除区间()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 2), (4, 2));
        var map = TimelineMap.Create(sequence, 6);
        var track = PointerTrack.Create(
            map,
            [
                Move(0.5, 0.1, 0.1),
                Move(1.5, 0.2, 0.2),
                Move(3.5, 0.9, 0.9),
                Move(4.5, 0.7, 0.7),
                Move(5.5, 0.8, 0.8),
            ]);

        PointerSample mid = Assert.IsType<PointerSample>(track.Evaluate(1.0));
        Assert.Equal(0.15, mid.Location.X, precision: 5);

        PointerSample afterCut = Assert.IsType<PointerSample>(track.Evaluate(2.5));
        Assert.Equal(0.7, afterCut.Location.X, precision: 5);
        Assert.NotEqual(0.9, afterCut.Location.X, precision: 5);
    }

    [Fact]
    public void 倍速片段中的指针按输出时钟压缩()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 2, 2));
        var map = TimelineMap.Create(sequence, 2);
        var track = PointerTrack.Create(
            map,
            [Move(0, 0, 0), Move(1, 0.5, 0.25)]);

        PointerSample quarter = Assert.IsType<PointerSample>(track.Evaluate(0.25));
        Assert.Equal(0.25, quarter.Location.X, precision: 5);

        PointerSample half = Assert.IsType<PointerSample>(track.Evaluate(0.5));
        Assert.Equal(0.5, half.Location.X, precision: 5);
        Assert.Equal(0.25, half.Location.Y, precision: 5);
    }

    [Fact]
    public void 点击后短时间内返回波纹()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 2);
        var track = PointerTrack.Create(
            map,
            [
                Move(0, 0.1, 0.1),
                new PointerEventRecord(
                    0.5,
                    new NormalizedPoint(0.4, 0.4),
                    PointerEventKind.LeftClick),
            ]);

        PointerSample clicked = Assert.IsType<PointerSample>(track.Evaluate(0.55));
        Assert.NotNull(clicked.ClickLocation);
        Assert.Equal(0.4, clicked.ClickLocation!.Value.X, precision: 5);
        Assert.Equal(0.05 / 0.18, clicked.ClickProgress, precision: 5);
        Assert.Single(track.Clicks);

        PointerSample later = Assert.IsType<PointerSample>(track.Evaluate(0.9));
        Assert.Null(later.ClickLocation);
    }

    [Fact]
    public void 没有事件的片段不显示指针()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 1), (1, 1));
        var map = TimelineMap.Create(sequence, 3);
        var track = PointerTrack.Create(map, [Move(1.2, 0.6, 0.6)]);

        Assert.Null(track.Evaluate(0.5));
        PointerSample second = Assert.IsType<PointerSample>(track.Evaluate(1.5));
        Assert.Equal(0.6, second.Location.X, precision: 5);
    }

    [Fact]
    public void 切点桥接避免光标瞬移()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 1), (1, 1));
        var map = TimelineMap.Create(sequence, 2);
        var track = PointerTrack.Create(
            map,
            [Move(0.9, 0.2, 0.2), Move(1.1, 0.8, 0.8)]);

        PointerSample atCut = Assert.IsType<PointerSample>(track.Evaluate(1.0));
        Assert.True(atCut.Location.X < 0.3, "切点应从前一段位置附近开始。");

        PointerSample afterBridge = Assert.IsType<PointerSample>(track.Evaluate(1.35));
        Assert.Equal(0.8, afterBridge.Location.X, precision: 5);
    }

    [Fact]
    public void 点击事件按倍速映射到输出时间()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 2, 2));
        var map = TimelineMap.Create(sequence, 2);
        var track = PointerTrack.Create(
            map,
            [
                new PointerEventRecord(
                    1,
                    new NormalizedPoint(0.5, 0.5),
                    PointerEventKind.RightClick),
            ]);

        PointerClick click = Assert.Single(track.Clicks);
        Assert.Equal(0.5, click.OutputTime, precision: 5);
        Assert.Equal(PointerEventKind.RightClick, click.Kind);
    }

    [Fact]
    public void 静止超过延迟后隐藏光标()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 3);
        var track = PointerTrack.Create(
            map,
            [Move(0.5, 0.2, 0.2), Move(1, 0.4, 0.4)]);

        // 最后一次活动在 1s；1.5s 时静止 0.5s < 1s 延迟，仍可见。
        PointerSample visible = Assert.IsType<PointerSample>(
            track.Evaluate(1.5, 0, hideWhenIdle: true, idleDelay: 1));
        Assert.True(visible.Visible);

        // 2.5s 时静止已超过 1s，隐藏但保留位置。
        PointerSample hidden = Assert.IsType<PointerSample>(
            track.Evaluate(2.5, 0, hideWhenIdle: true, idleDelay: 1));
        Assert.False(hidden.Visible);
        Assert.Equal(0.4, hidden.Location.X, precision: 5);

        // 未启用静止隐藏时永远可见。
        PointerSample normal = Assert.IsType<PointerSample>(track.Evaluate(2.5));
        Assert.True(normal.Visible);
    }

    [Fact]
    public void 点击不影响静止隐藏判定()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 3);
        var track = PointerTrack.Create(
            map,
            [
                Move(0.5, 0.2, 0.2),
                new PointerEventRecord(
                    1,
                    new NormalizedPoint(0.4, 0.4),
                    PointerEventKind.LeftClick),
            ]);

        PointerSample sample = Assert.IsType<PointerSample>(
            track.Evaluate(2.8, 0, hideWhenIdle: true, idleDelay: 1));
        Assert.False(sample.Visible);
    }

    [Fact]
    public void 时间校准让光标提前出现()
    {
        var map = TimelineMap.Create(SourceSequence.CreateFullRecording(), 3);
        var track = PointerTrack.Create(
            map,
            [Move(0, 0, 0), Move(2, 1, 1)]);

        // 正偏移 = 光标提前：t=1 采样的是 t=1.5 的位置。
        PointerSample ahead = Assert.IsType<PointerSample>(
            track.Evaluate(1, timeOffset: 0.5, hideWhenIdle: false, idleDelay: 1));
        Assert.Equal(0.75, ahead.Location.X, precision: 5);

        // 负偏移 = 光标延后：t=1 采样的是 t=0.5 的位置。
        PointerSample behind = Assert.IsType<PointerSample>(
            track.Evaluate(1, timeOffset: -0.5, hideWhenIdle: false, idleDelay: 1));
        Assert.Equal(0.25, behind.Location.X, precision: 5);
    }

    private static PointerEventRecord Move(double time, double x, double y) =>
        new(time, new NormalizedPoint(x, y), PointerEventKind.Move);
}
