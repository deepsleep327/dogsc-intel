namespace DogSC.Core.Editor;

/// <summary>
/// 主轨剪切变化后，把输出时钟上的缩放片段经源时钟搬到新的输出时钟。
/// 被删掉的区间会裁掉；跨剪切点的片段会拆成多段，相邻输出区间会重新合并。
/// </summary>
public static class ZoomClipTransforms
{
    private const double Epsilon = 1e-6;
    private const double MergeGap = 1e-3;
    private const double MinimumFragmentDuration = 0.05;

    public static IReadOnlyList<ZoomClip> Remap(
        IReadOnlyList<ZoomClip> clips,
        TimelineMap oldMap,
        TimelineMap newMap)
    {
        ArgumentNullException.ThrowIfNull(clips);
        ArgumentNullException.ThrowIfNull(oldMap);
        ArgumentNullException.ThrowIfNull(newMap);

        var result = new List<ZoomClip>();
        foreach (ZoomClip clip in clips)
        {
            var outputIntervals = new List<(double Start, double End)>();
            foreach (ResolvedRecordingSegment oldSegment in oldMap.Segments)
            {
                double start = Math.Max(clip.StartTime, oldSegment.OutputStart);
                double end = Math.Min(clip.EndTime, oldSegment.OutputEnd);
                if (end - start <= Epsilon)
                {
                    continue;
                }

                double sourceStart = oldSegment.SourceTimeAt(start);
                double sourceEnd = oldSegment.SourceTimeAt(end);

                foreach (ResolvedRecordingSegment newSegment in newMap.Segments)
                {
                    double overlapStart = Math.Max(
                        sourceStart,
                        newSegment.SourceStart);
                    double overlapEnd = Math.Min(sourceEnd, newSegment.SourceEnd);
                    if (overlapEnd - overlapStart <= Epsilon)
                    {
                        continue;
                    }

                    double outputStart = newSegment.OutputStart
                        + (overlapStart - newSegment.SourceStart)
                            / newSegment.PlaybackRate;
                    double outputEnd = newSegment.OutputStart
                        + (overlapEnd - newSegment.SourceStart)
                            / newSegment.PlaybackRate;
                    if (outputEnd - outputStart > MinimumFragmentDuration)
                    {
                        outputIntervals.Add((outputStart, outputEnd));
                    }
                }
            }

            outputIntervals.Sort((left, right) => left.Start.CompareTo(right.Start));
            bool first = true;
            double? currentStart = null;
            double currentEnd = 0;

            foreach ((double start, double end) in outputIntervals)
            {
                if (currentStart is null)
                {
                    currentStart = start;
                    currentEnd = end;
                    continue;
                }

                if (start <= currentEnd + MergeGap)
                {
                    currentEnd = Math.Max(currentEnd, end);
                    continue;
                }

                AddClip(result, clip, first, currentStart.Value, currentEnd, oldMap, newMap);
                first = false;
                currentStart = start;
                currentEnd = end;
            }

            if (currentStart is not null)
            {
                AddClip(result, clip, first, currentStart.Value, currentEnd, oldMap, newMap);
            }
        }

        result.Sort((left, right) => left.StartTime.CompareTo(right.StartTime));
        return result;
    }

    private static void AddClip(
        List<ZoomClip> result,
        ZoomClip source,
        bool keepId,
        double start,
        double end,
        TimelineMap oldMap,
        TimelineMap newMap)
    {
        double duration = end - start;
        if (duration <= MinimumFragmentDuration)
        {
            return;
        }

        result.Add(source with
        {
            Id = keepId ? source.Id : Guid.NewGuid(),
            StartTime = start,
            Duration = duration,
            Keyframes = RemapKeyframes(
                source,
                start,
                duration,
                oldMap,
                newMap),
        });
    }

    private static IReadOnlyList<ZoomKeyframe>? RemapKeyframes(
        ZoomClip source,
        double fragmentStart,
        double fragmentDuration,
        TimelineMap oldMap,
        TimelineMap newMap)
    {
        if (source.Keyframes is not { Count: > 0 } keyframes)
        {
            return null;
        }

        var result = new List<ZoomKeyframe>(keyframes.Count);
        foreach (ZoomKeyframe keyframe in keyframes)
        {
            double oldOutputTime = source.StartTime + keyframe.Time;
            if (oldMap.SourceTimeAt(oldOutputTime) is not { } sourceTime)
            {
                continue;
            }

            if (newMap.OutputTimeForSourceTime(sourceTime) is not { } newOutputTime)
            {
                continue;
            }

            if (newOutputTime < fragmentStart - Epsilon
                || newOutputTime > fragmentStart + fragmentDuration + Epsilon)
            {
                continue;
            }

            result.Add(keyframe with
            {
                Time = Math.Clamp(
                    newOutputTime - fragmentStart,
                    0,
                    fragmentDuration),
            });
        }

        if (result.Count == 0)
        {
            return null;
        }

        result.Sort((left, right) => left.Time.CompareTo(right.Time));
        var deduplicated = new List<ZoomKeyframe>(result.Count);
        foreach (ZoomKeyframe keyframe in result)
        {
            if (deduplicated.Count > 0
                && Math.Abs(deduplicated[^1].Time - keyframe.Time) <= Epsilon)
            {
                deduplicated[^1] = keyframe;
            }
            else
            {
                deduplicated.Add(keyframe);
            }
        }

        return deduplicated;
    }
}
