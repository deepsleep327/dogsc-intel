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
    {
        ArgumentNullException.ThrowIfNull(map);
        if (frameRate is < 1 or > 120)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frameRate),
                "导出帧率必须在 1 到 120 之间。");
        }

        Map = map;
        FrameRate = frameRate;
        // 向上取整，避免最后一个不足一帧的片段被丢掉。
        TotalFrames = Math.Max(
            1,
            (int)Math.Ceiling(map.OutputDuration * frameRate - Epsilon));
    }

    public TimelineMap Map { get; }

    public int FrameRate { get; }

    public int TotalFrames { get; }

    public double OutputDuration => Map.OutputDuration;

    public double FrameDuration => 1.0 / FrameRate;

    /// <summary>整段导出的实际视频时长（按帧对齐后可能略长于时间线）。</summary>
    public double EncodedDuration => TotalFrames / (double)FrameRate;

    public double OutputTimeAt(int frameIndex) => frameIndex / (double)FrameRate;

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
            frameIndex,
            outputTime,
            segment.Id,
            segment.SourceTimeAt(outputTime));
    }
}
