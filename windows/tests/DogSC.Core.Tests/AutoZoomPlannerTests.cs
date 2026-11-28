using DogSC.Core.Editor;
using DogSC.Core.Media;
using Xunit;

namespace DogSC.Core.Tests;

public class AutoZoomPlannerTests
{
    [Fact]
    public void 单次点击生成入场停留回落的关键帧包络()
    {
        var events = new List<PointerEventRecord> { Click(2, 0.5, 0.5) };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        ZoomClip clip = Assert.Single(clips);
        // 起点 = 点击前 0.18×0.35 的预备量；结束 = 点击 + 0.9 停留 + 0.35 回落。
        Assert.Equal(2 - ZoomTrack.EaseDuration * 0.18, clip.StartTime, precision: 6);
        Assert.Equal(2 + 0.9 + ZoomTrack.EaseDuration, clip.EndTime, precision: 6);
        // 单次点击没有跨区焦点切换：入场、停留、回落共 4 个关键帧。
        Assert.NotNull(clip.Keyframes);
        Assert.Equal(4, clip.Keyframes!.Count);
        Assert.Equal(1, clip.Keyframes[0].Scale);
        Assert.Equal(1.6, clip.Keyframes[1].Scale);
        Assert.Equal(1, clip.Keyframes[^1].Scale);
        Assert.Equal(ZoomEasing.Spring, clip.Easing);
    }

    [Fact]
    public void 时间上接近的点击聚为一组()
    {
        var events = new List<PointerEventRecord>
        {
            Click(1, 0.3, 0.3),
            Click(2, 0.4, 0.4),
        };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        ZoomClip clip = Assert.Single(clips);
        Assert.Equal(AutoZoomPlanner.DefaultZoomScale, clip.Scale);
    }

    [Fact]
    public void 间隔较远的点击各自成组()
    {
        var events = new List<PointerEventRecord>
        {
            Click(1, 0.3, 0.3),
            Click(3.5, 0.6, 0.6),
        };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        Assert.Equal(2, clips.Count);
        Assert.True(clips[0].EndTime <= clips[1].StartTime);
    }

    [Fact]
    public void 同一可见区域内的点击共享聚焦区()
    {
        var events = new List<PointerEventRecord>
        {
            Click(1, 0.2, 0.2),
            Click(1.5, 0.28, 0.28),
        };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        ZoomClip clip = Assert.Single(clips);
        // 没有跨区焦点切换：入场、停留、回落恰好 4 个关键帧。
        Assert.Equal(4, clip.Keyframes!.Count);
        Assert.Equal(0.24, clip.Keyframes[1].FocusX, precision: 6);
    }

    [Fact]
    public void 跨越视口的点击产生焦点切换关键帧()
    {
        var events = new List<PointerEventRecord>
        {
            Click(1, 0.1, 0.1),
            Click(1.5, 0.7, 0.7),
        };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        ZoomClip clip = Assert.Single(clips);
        // 入场、跨区焦点切换、停留、回落共 5 个关键帧。
        Assert.Equal(5, clip.Keyframes!.Count);
        Assert.Equal(0.7, clip.Keyframes[2].FocusX, precision: 6);
        Assert.Equal(0.7, clip.Keyframes[^2].FocusX, precision: 6);
    }

    [Fact]
    public void 焦点被安全边距夹在画面内()
    {
        var events = new List<PointerEventRecord> { Click(1, 0, 0) };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        ZoomClip clip = Assert.Single(clips);
        Assert.Equal(AutoZoomPlanner.DefaultSafeInset, clip.Keyframes![1].FocusX, precision: 6);
        Assert.Equal(AutoZoomPlanner.DefaultSafeInset, clip.Keyframes[1].FocusY, precision: 6);
    }

    [Fact]
    public void 指针活动持续时组尾停留被延长()
    {
        var events = new List<PointerEventRecord>
        {
            Click(1, 0.5, 0.5),
            Move(1.2, 0.5, 0.5),
            Move(2.2, 0.55, 0.5),
            Move(3.4, 0.6, 0.5),
        };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        ZoomClip clip = Assert.Single(clips);
        double expectedEnd = 3.4 + AutoZoomPlanner.SettleHold;
        Assert.Equal(expectedEnd, clip.EndTime, precision: 6);
        // 停留与回落关键帧整体后移，回落关键帧对齐片段末尾。
        double extension = expectedEnd - (1 + 0.9 + ZoomTrack.EaseDuration);
        Assert.Equal(0.963 + extension, clip.Keyframes![^2].Time, precision: 6);
        Assert.Equal(clip.Duration, clip.Keyframes[^1].Time, precision: 6);
    }

    [Fact]
    public void 指针活动断流后不再延长()
    {
        var events = new List<PointerEventRecord>
        {
            Click(1, 0.5, 0.5),
            Move(1.2, 0.5, 0.5),
            Move(3.5, 0.5, 0.5),
        };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        ZoomClip clip = Assert.Single(clips);
        Assert.Equal(1 + 0.9 + ZoomTrack.EaseDuration, clip.EndTime, precision: 6);
    }

    [Fact]
    public void 延长不会越过下一条包络的起点()
    {
        var events = new List<PointerEventRecord>
        {
            Click(1, 0.2, 0.2),
            Move(2, 0.25, 0.2),
            Move(3, 0.3, 0.2),
            Move(3.4, 0.35, 0.2),
            Click(3.5, 0.7, 0.7),
        };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        Assert.Equal(2, clips.Count);
        Assert.True(clips[0].EndTime <= clips[1].StartTime + 1e-6);
        Assert.Equal(clips[1].StartTime, clips[0].EndTime, precision: 6);
    }

    [Fact]
    public void 包络被钳制在源时长内()
    {
        var events = new List<PointerEventRecord> { Click(9, 0.5, 0.5) };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        ZoomClip clip = Assert.Single(clips);
        Assert.Equal(10, clip.EndTime, precision: 6);
        // 裁短后关键帧同步收进片段内，满足 ZoomTrack.Create 的不变量。
        Assert.NotNull(clip.Keyframes);
        Assert.All(clip.Keyframes!, keyframe => Assert.True(keyframe.Time <= clip.Duration));
        _ = ZoomTrack.Create([clip], clip.EndTime);
    }

    [Fact]
    public void 比入场过渡还短的片尾残段整条丢弃()
    {
        // 复现真实案例：录制 7.57s，唯一一次点击在 7.37s（点停止键），
        // 包络被裁到 0.29s，裁剪后只剩 1× 关键帧，播放完全不可见。
        var events = new List<PointerEventRecord> { Click(7.37, 0.81, 0.44) };

        Assert.Empty(AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 7.57));
    }

    [Fact]
    public void 没有点击时返回空集合()
    {
        var events = new List<PointerEventRecord> { Move(1, 0.5, 0.5) };

        Assert.Empty(AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10));
    }

    [Fact]
    public void 规划结果经剪裁时间线搬到输出时钟()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 2), (8, 2));
        TimelineMap map = TimelineMap.Create(sequence, 10);
        var events = new List<PointerEventRecord>
        {
            Click(1, 0.5, 0.5),
            Click(4, 0.5, 0.5),
        };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.Plan(map, events);

        // 源 0..3.25 的包络只与保留片段 0..2 相交；落在删除区间的点击被丢弃。
        ZoomClip clip = Assert.Single(clips);
        Assert.Equal(1 - ZoomTrack.EaseDuration * 0.18, clip.StartTime, precision: 6);
        Assert.Equal(2, clip.EndTime, precision: 6);
    }

    [Fact]
    public void 默认倍率与缓动与macOS一致()
    {
        var events = new List<PointerEventRecord> { Click(2, 0.5, 0.5) };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanSourceClips(events, sourceDuration: 10);

        Assert.Equal(AutoZoomPlanner.DefaultZoomScale, clips[0].Scale);
        Assert.Equal(ZoomEasing.Spring, clips[0].Easing);
    }

    [Fact]
    public void 纯移动录制生成线性跟随包络()
    {
        var events = new List<PointerEventRecord>();
        for (int index = 0; index < 12; index++)
        {
            events.Add(Move(1 + index * 0.25, 0.3 + index * 0.03, 0.4));
        }

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanFollowSourceClips(
            events,
            sourceDuration: 10);

        ZoomClip clip = Assert.Single(clips);
        Assert.Equal(ZoomEasing.Linear, clip.Easing);
        Assert.Equal(AutoZoomPlanner.DefaultZoomScale, clip.Scale, 6);
        Assert.NotNull(clip.Keyframes);
        Assert.Equal(1, clip.Keyframes[0].Scale);
        Assert.Equal(1, clip.Keyframes[^1].Scale);
        Assert.All(clip.Keyframes, keyframe =>
        {
            Assert.True(keyframe.Time <= clip.Duration + 1e-6);
            Assert.InRange(keyframe.FocusX, AutoZoomPlanner.DefaultSafeInset - 1e-6, 1);
            Assert.InRange(keyframe.FocusY, AutoZoomPlanner.DefaultSafeInset - 1e-6, 1);
        });
        _ = ZoomTrack.Create([clip], clip.EndTime);
    }

    [Fact]
    public void 光标断流超过阈值时拆分为多段()
    {
        var events = new List<PointerEventRecord>
        {
            Move(1, 0.3, 0.3),
            Move(1.4, 0.35, 0.3),
            Move(1.8, 0.4, 0.3),
            Move(5, 0.6, 0.6),
            Move(5.4, 0.65, 0.6),
            Move(5.8, 0.7, 0.6),
        };

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanFollowSourceClips(
            events,
            sourceDuration: 10);

        Assert.Equal(2, clips.Count);
        Assert.True(clips[0].EndTime < clips[1].StartTime);
    }

    [Fact]
    public void 单次短暂移动不成段()
    {
        var events = new List<PointerEventRecord> { Move(3, 0.5, 0.5) };

        Assert.Empty(AutoZoomPlanner.PlanFollowSourceClips(events, sourceDuration: 10));
    }

    [Fact]
    public void 跟随规划经剪裁时间线搬到输出时钟()
    {
        SourceSequence sequence = TimelineMapTests.Sequence((0, 2), (8, 2));
        TimelineMap map = TimelineMap.Create(sequence, 10);
        var events = new List<PointerEventRecord>();
        for (int index = 0; index < 12; index++)
        {
            events.Add(Move(1 + index * 0.15, 0.3, 0.4));
        }

        IReadOnlyList<ZoomClip> clips = AutoZoomPlanner.PlanFollow(map, events);

        // 包络与保留片段 0..2 相交，被裁到保留片段末端（与点击模式一致）。
        ZoomClip clip = Assert.Single(clips);
        Assert.Equal(2, clip.EndTime, precision: 6);
        Assert.NotNull(clip.Keyframes);
        _ = ZoomTrack.Create([clip], clip.EndTime);
    }

    private static PointerEventRecord Click(
        double time,
        double x,
        double y,
        PointerEventKind kind = PointerEventKind.LeftClick) =>
        new(time, new NormalizedPoint(x, y), kind);

    private static PointerEventRecord Move(double time, double x, double y) =>
        new(time, new NormalizedPoint(x, y), PointerEventKind.Move);
}
