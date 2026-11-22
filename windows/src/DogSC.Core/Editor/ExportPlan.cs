namespace DogSC.Core.Editor;

/// <summary>导出时某一输出帧对应的源素材位置。</summary>
public readonly record struct ExportFrame(
    int Index,
    double OutputTime,
    Guid SegmentId,
    double SourceTime);

/// <summary>
/// 把编辑后的时间线换算成恒定帧率的输出帧序列。
/// 导出器只消费这份计划，预览与导出因此共用同一套剪切/倍速语义。
/// </summary>
public sealed class ExportPlan
{
    private const double Epsilon = 1e-6;

    public ExportPlan(TimelineMap map, int frameRate)
        : this(map, frameRate, 0, map.OutputDuration)
    {
    }

    /// <summary>
    /// 只导出输出时间线上 <paramref name="rangeStart"/>–<paramref name="rangeEnd"/>
    /// 的部分（整片/选中片段导出共用同一套帧映射语义）。
    /// </summary>
    public ExportPlan(TimelineMap map, int frameRate, double rangeStart, double rangeEnd)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (frameRate is < 1 or > 120)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frameRate),
                "导出帧率必须在 1 到 120 之间。");
        }

        if (!double.IsFinite(rangeStart)
            || !double.IsFinite(rangeEnd)
            || rangeStart < -Epsilon
            || rangeEnd > map.OutputDuration + Epsilon
            || rangeEnd - rangeStart <= Epsilon)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rangeStart),
                "导出区间必须是时间线内的有效范围。");
        }

        Map = map;
        FrameRate = frameRate;
        rangeStart = Math.Max(rangeStart, 0);
        rangeEnd = Math.Min(rangeEnd, map.OutputDuration);
        RangeStart = rangeStart;
        RangeEnd = rangeEnd;
        // 首帧取「起点所在帧」（向下取整）：亚帧选区也要包含正处于区间起点的画面。
        FirstFrame = Math.Max(0, (int)Math.Floor(rangeStart * frameRate));
        int lastFrame = Math.Max(
            (int)Math.Ceiling(map.OutputDuration * frameRate - Epsilon) - 1,
            0);
        if (FirstFrame > lastFrame)
        {
            FirstFrame = lastFrame;
        }

        // 向上取整，避免最后一个不足一帧的片段被丢掉。
        TotalFrames = Math.Max(
            1,
            (int)Math.Ceiling(rangeEnd * frameRate - Epsilon) - FirstFrame);
    }

    public TimelineMap Map { get; }

    public int FrameRate { get; }

    public int TotalFrames { get; }

    /// <summary>区间导出时的全局起始帧号；整片导出为 0。</summary>
    public int FirstFrame { get; }

    public double RangeStart { get; }

    public double RangeEnd { get; }

    public double OutputDuration => Map.OutputDuration;

    public double FrameDuration => 1.0 / FrameRate;

    /// <summary>区间导出的实际视频时长（按帧对齐后可能略长于区间）。</summary>
    public double EncodedDuration => TotalFrames / (double)FrameRate;

    public double OutputTimeAt(int frameIndex) =>
        (FirstFrame + frameIndex) / (double)FrameRate;

    public ExportFrame? FrameAt(int frameIndex)
    {
        if (frameIndex < 0 || frameIndex >= TotalFrames)
        {
            return null;
        }

        double outputTime = OutputTimeAt(frameIndex);
        if (Map.SegmentAtOutputTime(outputTime) is not { } segment)
        {
            return null;
        }

        return new ExportFrame(
            FirstFrame + frameIndex,
            outputTime,
            segment.Id,
            segment.SourceTimeAt(outputTime));
    }
}
