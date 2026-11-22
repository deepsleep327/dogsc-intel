namespace DogSC.Core.Editor;

public enum TimelineEditingErrorKind
{
    SegmentNotFound,
    SplitOutsideSegment,
    DuplicateSegmentId,
    TrimOutsideSegment,
    CannotRemoveFinalSegment,
}

public sealed class TimelineEditingException : Exception
{
    public TimelineEditingException(
        TimelineEditingErrorKind kind,
        string message,
        Guid? segmentId = null)
        : base(message)
    {
        Kind = kind;
        SegmentId = segmentId;
    }

    public TimelineEditingErrorKind Kind { get; }

    public Guid? SegmentId { get; }
}

/// <summary>
/// 主录屏时间线的纯编辑决策：拆分、裁切、删除与变速。
/// 所有操作都返回新的 <see cref="SourceSequence"/>，不修改输入；
/// 每次提交都通过 <see cref="TimelineMap"/> 校验源区间与时长边界。
/// </summary>
public static class TimelineEditing
{
    public static SourceSequence Split(
        SourceSequence sequence,
        double outputTime,
        Guid newRightSegmentId,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        ResolvedRecordingSegment? resolved = map.SegmentAtOutputTime(outputTime);
        if (!double.IsFinite(outputTime)
            || resolved is null
            || outputTime <= resolved.Value.OutputStart + TimelineMap.Epsilon
            || outputTime >= resolved.Value.OutputEnd - TimelineMap.Epsilon)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.SplitOutsideSegment,
                "拆分点必须位于主录屏片段内部。");
        }

        if (map.Segments.Any(segment => segment.Id == newRightSegmentId))
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.DuplicateSegmentId,
                "主片段数据重复，无法继续编辑。",
                newRightSegmentId);
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        int index = segments.FindIndex(segment => segment.Id == resolved.Value.Id);
        if (index < 0)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.SegmentNotFound,
                "找不到要编辑的主片段。",
                resolved.Value.Id);
        }

        double splitSourceOffset =
            (outputTime - resolved.Value.OutputStart) * resolved.Value.PlaybackRate;
        RecordingSegment left = segments[index];
        segments[index] = left with { SourceDuration = splitSourceOffset };
        segments.Insert(
            index + 1,
            new RecordingSegment(
                newRightSegmentId,
                resolved.Value.SourceStart + splitSourceOffset,
                resolved.Value.SourceDuration - splitSourceOffset,
                resolved.Value.PlaybackRate));

        return Validate(segments, fullSourceDuration);
    }

    public static SourceSequence TrimLeft(
        SourceSequence sequence,
        Guid segmentId,
        double outputTime,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        ResolvedRecordingSegment resolved = Find(map, segmentId);
        if (!double.IsFinite(outputTime))
        {
            throw TrimError(segmentId);
        }

        if (Math.Abs(outputTime - resolved.OutputStart) <= TimelineMap.Epsilon)
        {
            return sequence;
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        int index = segments.FindIndex(segment => segment.Id == segmentId);
        RecordingSegment current = segments[index];

        if (outputTime < resolved.OutputStart - TimelineMap.Epsilon)
        {
            // 向左拖回已删除的素材：只能延伸到相邻片段已经占用的边界。
            double previousSourceEnd = 0;
            foreach (RecordingSegment segment in segments)
            {
                if (segment.Id != segmentId
                    && segment.SourceEnd <= resolved.SourceStart + TimelineMap.Epsilon)
                {
                    previousSourceEnd = Math.Max(previousSourceEnd, segment.SourceEnd);
                }
            }

            double available = Math.Max(resolved.SourceStart - previousSourceEnd, 0);
            double outputAmount = resolved.OutputStart - outputTime;
            double sourceAmount = outputAmount * resolved.PlaybackRate;
            if (sourceAmount > available + TimelineMap.Epsilon)
            {
                throw TrimError(segmentId);
            }

            segments[index] = current with
            {
                SourceStart = current.SourceStart - sourceAmount,
                SourceDuration = current.SourceDuration + sourceAmount,
            };
            return Validate(segments, fullSourceDuration);
        }

        if (outputTime <= resolved.OutputStart + TimelineMap.Epsilon
            || outputTime >= resolved.OutputEnd - TimelineMap.Epsilon)
        {
            throw TrimError(segmentId);
        }

        double trimSourceAmount =
            (outputTime - resolved.OutputStart) * resolved.PlaybackRate;
        segments[index] = current with
        {
            SourceStart = current.SourceStart + trimSourceAmount,
            SourceDuration = current.SourceDuration - trimSourceAmount,
        };
        return Validate(segments, fullSourceDuration);
    }

    public static SourceSequence TrimRight(
        SourceSequence sequence,
        Guid segmentId,
        double outputTime,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        ResolvedRecordingSegment resolved = Find(map, segmentId);
        if (!double.IsFinite(outputTime))
        {
            throw TrimError(segmentId);
        }

        if (Math.Abs(outputTime - resolved.OutputEnd) <= TimelineMap.Epsilon)
        {
            return sequence;
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        int index = segments.FindIndex(segment => segment.Id == segmentId);
        RecordingSegment current = segments[index];

        if (outputTime > resolved.OutputEnd + TimelineMap.Epsilon)
        {
            double nextSourceStart = fullSourceDuration;
            foreach (RecordingSegment segment in segments)
            {
                if (segment.Id != segmentId
                    && segment.SourceStart >= resolved.SourceEnd - TimelineMap.Epsilon)
                {
                    nextSourceStart = Math.Min(nextSourceStart, segment.SourceStart);
                }
            }

            double available = Math.Max(nextSourceStart - resolved.SourceEnd, 0);
            double outputAmount = outputTime - resolved.OutputEnd;
            double sourceAmount = outputAmount * resolved.PlaybackRate;
            if (sourceAmount > available + TimelineMap.Epsilon)
            {
                throw TrimError(segmentId);
            }

            segments[index] = current with
            {
                SourceDuration = current.SourceDuration + sourceAmount,
            };
            return Validate(segments, fullSourceDuration);
        }

        if (outputTime <= resolved.OutputStart + TimelineMap.Epsilon
            || outputTime >= resolved.OutputEnd - TimelineMap.Epsilon)
        {
            throw TrimError(segmentId);
        }

        segments[index] = current with
        {
            SourceDuration =
                (outputTime - resolved.OutputStart) * resolved.PlaybackRate,
        };
        return Validate(segments, fullSourceDuration);
    }

    public static SourceSequence Remove(
        SourceSequence sequence,
        Guid segmentId,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        _ = Find(map, segmentId);
        if (map.Segments.Count <= 1)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.CannotRemoveFinalSegment,
                "项目必须至少保留一个主录屏片段。",
                segmentId);
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        segments.RemoveAll(segment => segment.Id == segmentId);
        return Validate(segments, fullSourceDuration);
    }

    public static SourceSequence SetPlaybackRate(
        SourceSequence sequence,
        Guid segmentId,
        double requestedRate,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        ResolvedRecordingSegment resolved = Find(map, segmentId);
        double rate = Math.Clamp(
            double.IsFinite(requestedRate)
                ? requestedRate
                : RecordingSegment.MinimumPlaybackRate,
            RecordingSegment.MinimumPlaybackRate,
            RecordingSegment.MaximumPlaybackRate);
        if (Math.Abs(rate - resolved.PlaybackRate) <= TimelineMap.Epsilon)
        {
            return sequence;
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        int index = segments.FindIndex(segment => segment.Id == segmentId);
        segments[index] = segments[index] with { PlaybackRate = rate };
        return Validate(segments, fullSourceDuration);
    }

    private static ResolvedRecordingSegment Find(TimelineMap map, Guid segmentId)
    {
        ResolvedRecordingSegment? resolved = map.SegmentForId(segmentId);
        if (resolved is null)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.SegmentNotFound,
                "找不到要编辑的主片段。",
                segmentId);
        }

        return resolved.Value;
    }

    private static List<RecordingSegment> AuthoredSegments(
        SourceSequence sequence,
        TimelineMap map)
    {
        if (!sequence.IsFullRecording)
        {
            return [.. sequence.AuthoredSegments];
        }

        return
        [
            new RecordingSegment(
                TimelineMap.FullRecordingSegmentId,
                0,
                map.FullSourceDuration),
        ];
    }

    private static SourceSequence Validate(
        IReadOnlyList<RecordingSegment> segments,
        double fullSourceDuration)
    {
        SourceSequence result = SourceSequence.CreateEdited(segments);
        _ = TimelineMap.Create(result, fullSourceDuration);
        return result;
    }

    private static TimelineEditingException TrimError(Guid segmentId) =>
        new(
            TimelineEditingErrorKind.TrimOutsideSegment,
            "裁切点必须位于当前片段内部，且不能裁成空片段。",
            segmentId);
}
