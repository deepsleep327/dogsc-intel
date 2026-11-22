namespace DogSC.Core.Editor;

/// <summary>辅助音轨在主时间线上的一段可用区间。</summary>
public readonly record struct TimelineMediaSlice(
    Guid SegmentId,
    double OutputStart,
    double SourceStart,
    double Duration,
    double SourceTimeScale)
{
    public double OutputEnd => OutputStart + Duration;

    public double SourceEnd => SourceStart + Duration * SourceTimeScale;

    /// <summary>把输出时间换算成素材文件内的读取位置。</summary>
    public double? SourceTimeAt(double outputTime)
    {
        if (!double.IsFinite(outputTime)
            || outputTime < OutputStart - 1e-9
            || outputTime >= OutputEnd)
        {
            return null;
        }

        return SourceStart + Math.Max(outputTime - OutputStart, 0) * SourceTimeScale;
    }
}

/// <summary>
/// 把主片段的剪切决策映射到视频与辅助音轨。
/// 预览与音轨显示共用同一份切片，避免各自计算偏移后出现不同步。
/// </summary>
public static class TimelineMediaPlan
{
    private const double BoundaryTolerance = 1e-9;

    public static IReadOnlyList<TimelineMediaSlice> Primary(TimelineMap map)
    {
        var slices = new List<TimelineMediaSlice>(map.Segments.Count);
        foreach (ResolvedRecordingSegment segment in map.Segments)
        {
            slices.Add(new TimelineMediaSlice(
                segment.Id,
                segment.OutputStart,
                segment.SourceStart,
                segment.OutputDuration,
                segment.PlaybackRate));
        }

        return slices;
    }

    /// <summary>
    /// 将一条辅助音轨按主片段的源区间裁开。音轨在录制时钟上从
    /// <paramref name="startOffset"/> 开始，被删除的主片段也会跳过对应音频。
    /// </summary>
    public static IReadOnlyList<TimelineMediaSlice> Auxiliary(
        TimelineMap map,
        double startOffset,
        double sourceDuration,
        double sourceStartTime = 0,
        double? timelineDuration = null)
    {
        double timelineStart = double.IsFinite(startOffset)
            ? Math.Max(startOffset, 0)
            : 0;
        double availableStart = 0;
        double availableEnd = double.IsFinite(sourceDuration)
            ? Math.Max(sourceDuration, 0)
            : 0;
        double sourceStart = Math.Clamp(sourceStartTime, availableStart, availableEnd);
        double projectDuration =
            timelineDuration is { } providedDuration && double.IsFinite(providedDuration)
                ? Math.Max(providedDuration, 0)
                : map.FullSourceDuration;
        double playable = Math.Min(
            Math.Max(availableEnd - sourceStart, 0),
            Math.Max(projectDuration - timelineStart, 0));
        double timelineEnd = timelineStart + playable;
        if (playable <= BoundaryTolerance)
        {
            return [];
        }

        var slices = new List<TimelineMediaSlice>(map.Segments.Count);
        foreach (ResolvedRecordingSegment segment in map.Segments)
        {
            double retainedStart = Math.Max(segment.SourceStart, timelineStart);
            double retainedEnd = Math.Min(segment.SourceEnd, timelineEnd);
            if (retainedEnd - retainedStart <= BoundaryTolerance)
            {
                continue;
            }

            bool startsAtSegmentBoundary =
                Math.Abs(retainedStart - segment.SourceStart) <= BoundaryTolerance;
            double outputStart = startsAtSegmentBoundary
                ? segment.OutputStart
                : segment.OutputStart
                    + (retainedStart - segment.SourceStart) / segment.PlaybackRate;
            double duration = (retainedEnd - retainedStart) / segment.PlaybackRate;
            if (duration <= BoundaryTolerance)
            {
                continue;
            }

            slices.Add(new TimelineMediaSlice(
                segment.Id,
                outputStart,
                sourceStart + (retainedStart - timelineStart),
                duration,
                segment.PlaybackRate));
        }

        return slices;
    }

    public static TimelineMediaSlice? SliceAt(
        IReadOnlyList<TimelineMediaSlice> slices,
        double outputTime)
    {
        foreach (TimelineMediaSlice slice in slices)
        {
            if (outputTime >= slice.OutputStart - BoundaryTolerance
                && outputTime < slice.OutputEnd)
            {
                return slice;
            }
        }

        return null;
    }
}
