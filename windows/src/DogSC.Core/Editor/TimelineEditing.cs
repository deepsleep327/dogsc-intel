namespace DogSC.Core.Editor;

public enum TimelineEditingErrorKind
{
    SegmentNotFound,
    SplitOutsideSegment,
    DuplicateSegmentId,
    TrimOutsideSegment,
    CannotRemoveFinalSegment,
    RestoreJunctionNotFound,
    NoRestorableSourceGap,
    CannotMergeDeletedGap,
    CannotMergeDifferentPlaybackRates,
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
/// 主录屏时间线的纯编辑决策：拆分、裁切、删除、变速、重排、还原剪切与合并相邻。
/// 所有操作都返回新的 <see cref="SourceSequence"/>，不修改输入；
/// 每次提交都通过 <see cref="TimelineMap"/> 校验源区间与时长边界。
/// 缩放片段不在此处处理：调用方用 <see cref="ZoomClipTransforms.Remap"/>
/// 把旧映射下的片段搬到新映射即可。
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

    /// <summary>把一个片段移动到新的输出顺序位置；顺序不变时原样返回。</summary>
    public static SourceSequence MoveSegment(
        SourceSequence sequence,
        Guid segmentId,
        int targetIndex,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        int oldIndex = -1;
        for (int index = 0; index < map.Segments.Count; index++)
        {
            if (map.Segments[index].Id == segmentId)
            {
                oldIndex = index;
                break;
            }
        }

        if (oldIndex < 0)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.SegmentNotFound,
                "找不到要移动的主片段。",
                segmentId);
        }

        int finalIndex = Math.Clamp(targetIndex, 0, map.Segments.Count - 1);
        if (finalIndex == oldIndex)
        {
            return sequence;
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        RecordingSegment moved = segments[oldIndex];
        segments.RemoveAt(oldIndex);
        segments.Insert(finalIndex, moved);
        return Validate(segments, fullSourceDuration);
    }

    /// <summary>
    /// 还原两个相邻片段之间被剪掉的源素材（CUT-001）：
    /// 不折叠、不替换其他剪切，新片段插回两段之间的源区间。
    /// </summary>
    public static SourceSequence RestoreGap(
        SourceSequence sequence,
        Guid previousSegmentId,
        Guid nextSegmentId,
        Guid restoredSegmentId,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        int previousIndex = FindJunction(map, previousSegmentId, nextSegmentId);
        ResolvedRecordingSegment previous = map.Segments[previousIndex];
        ResolvedRecordingSegment next = map.Segments[previousIndex + 1];
        double restoredDuration = next.SourceStart - previous.SourceEnd;
        if (restoredDuration <= TimelineMap.Epsilon)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.NoRestorableSourceGap,
                "两个片段之间没有可还原的源素材间隙。",
                previousSegmentId);
        }

        // 重排后输出相邻的两段在源素材上可能隔着第三个片段，此时间隙已被占用。
        if (map.Segments.Any(segment => segment.Id != previous.Id
            && segment.Id != next.Id
            && segment.SourceStart < next.SourceStart - TimelineMap.Epsilon
            && segment.SourceEnd > previous.SourceEnd + TimelineMap.Epsilon))
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.NoRestorableSourceGap,
                "这段源素材间隙已被其他片段占用，无法还原。",
                previousSegmentId);
        }

        if (map.Segments.Any(segment => segment.Id == restoredSegmentId))
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.DuplicateSegmentId,
                "主片段数据重复，无法继续编辑。",
                restoredSegmentId);
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        segments.Insert(
            previousIndex + 1,
            new RecordingSegment(
                restoredSegmentId,
                previous.SourceEnd,
                restoredDuration));
        return Validate(segments, fullSourceDuration);
    }

    /// <summary>还原开头被剪掉的源素材（第一段之前的间隙）。</summary>
    public static SourceSequence RestoreLeadingGap(
        SourceSequence sequence,
        Guid restoredSegmentId,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        ResolvedRecordingSegment first = map.Segments[0];
        if (first.SourceStart <= TimelineMap.Epsilon)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.NoRestorableSourceGap,
                "时间线开头没有可还原的源素材。",
                first.Id);
        }

        // 重排后开头间隙可能与其他片段的源区间重叠。
        if (map.Segments.Any(segment =>
                segment.Id != first.Id && segment.SourceStart < first.SourceStart))
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.NoRestorableSourceGap,
                "开头的源素材间隙已被其他片段占用，无法还原。",
                first.Id);
        }

        if (map.Segments.Any(segment => segment.Id == restoredSegmentId))
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.DuplicateSegmentId,
                "主片段数据重复，无法继续编辑。",
                restoredSegmentId);
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        segments.Insert(
            0,
            new RecordingSegment(restoredSegmentId, 0, first.SourceStart));
        return Validate(segments, fullSourceDuration);
    }

    /// <summary>还原结尾被剪掉的源素材（最后一段之后的间隙）。</summary>
    public static SourceSequence RestoreTrailingGap(
        SourceSequence sequence,
        Guid restoredSegmentId,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        ResolvedRecordingSegment last = map.Segments[^1];
        double restoredDuration = fullSourceDuration - last.SourceEnd;
        if (restoredDuration <= TimelineMap.Epsilon)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.NoRestorableSourceGap,
                "时间线结尾没有可还原的源素材。",
                last.Id);
        }

        // 重排后结尾间隙可能与其他片段的源区间重叠。
        if (map.Segments.Any(segment =>
                segment.Id != last.Id && segment.SourceEnd > last.SourceEnd))
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.NoRestorableSourceGap,
                "结尾的源素材间隙已被其他片段占用，无法还原。",
                last.Id);
        }

        if (map.Segments.Any(segment => segment.Id == restoredSegmentId))
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.DuplicateSegmentId,
                "主片段数据重复，无法继续编辑。",
                restoredSegmentId);
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        segments.Add(
            new RecordingSegment(
                restoredSegmentId,
                last.SourceEnd,
                restoredDuration));
        return Validate(segments, fullSourceDuration);
    }

    /// <summary>
    /// 合并源素材连续、倍率一致的相邻片段（CUT-002）：
    /// 只移除结构性的拆分点，输出时间与所有时间相关效果保持不变。
    /// </summary>
    public static SourceSequence MergeAdjacent(
        SourceSequence sequence,
        Guid previousSegmentId,
        Guid nextSegmentId,
        double fullSourceDuration)
    {
        TimelineMap map = TimelineMap.Create(sequence, fullSourceDuration);
        int previousIndex = FindJunction(map, previousSegmentId, nextSegmentId);
        ResolvedRecordingSegment previous = map.Segments[previousIndex];
        ResolvedRecordingSegment next = map.Segments[previousIndex + 1];
        if (Math.Abs(next.SourceStart - previous.SourceEnd) > TimelineMap.Epsilon)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.CannotMergeDeletedGap,
                "两个片段之间存在被删除的素材，无法合并。",
                previousSegmentId);
        }

        if (Math.Abs(next.PlaybackRate - previous.PlaybackRate) > TimelineMap.Epsilon)
        {
            throw new TimelineEditingException(
                TimelineEditingErrorKind.CannotMergeDifferentPlaybackRates,
                "两个片段的播放倍率不同，无法合并。",
                previousSegmentId);
        }

        List<RecordingSegment> segments = AuthoredSegments(sequence, map);
        segments[previousIndex] = segments[previousIndex] with
        {
            SourceDuration = next.SourceEnd - previous.SourceStart,
        };
        segments.RemoveAt(previousIndex + 1);
        return Validate(segments, fullSourceDuration);
    }

    private static int FindJunction(
        TimelineMap map,
        Guid previousSegmentId,
        Guid nextSegmentId)
    {
        for (int index = 0; index < map.Segments.Count - 1; index++)
        {
            if (map.Segments[index].Id == previousSegmentId
                && map.Segments[index + 1].Id == nextSegmentId)
            {
                return index;
            }
        }

        throw new TimelineEditingException(
            TimelineEditingErrorKind.RestoreJunctionNotFound,
            "找不到相邻的主片段交接点。",
            previousSegmentId);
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
