using DogSC.Core.Media;

namespace DogSC.Core.Editor;

public readonly record struct PointerClick(
    double OutputTime,
    NormalizedPoint Location,
    PointerEventKind Kind);

public readonly record struct PointerSample(
    NormalizedPoint Location,
    NormalizedPoint? ClickLocation,
    double ClickProgress,
    bool Visible = true);

public readonly record struct PointerTrackRange(
    double Start,
    double End,
    bool HasEvents);

/// <summary>
/// 输出时钟上的指针轨迹。源事件先按剪切段重新分组，再按片段倍速换算；
/// 被删除区间内的事件不会参与插值，切点处用短暂桥接避免光标瞬移。
/// </summary>
public sealed class PointerTrack
{
    private const double BridgeDuration = 0.28;
    private const double ClickHighlightDuration = 0.18;
    private const double Epsilon = 1e-6;

    private readonly Segment[] _segments;
    private readonly PointerClick[] _clicks;
    private readonly PointerTrackRange[] _ranges;

    private PointerTrack(
        Segment[] segments,
        PointerClick[] clicks,
        PointerTrackRange[] ranges)
    {
        _segments = segments;
        _clicks = clicks;
        _ranges = ranges;
    }

    public bool HasPointer => _segments.Any(segment => segment.Events.Count > 0);

    public IReadOnlyList<PointerClick> Clicks => _clicks;

    public IReadOnlyList<PointerTrackRange> Ranges => _ranges;

    public static PointerTrack Create(
        TimelineMap map,
        IReadOnlyList<PointerEventRecord> sourceEvents)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(sourceEvents);

        List<PointerEventRecord> ordered = sourceEvents
            .Where(item => double.IsFinite(item.Time)
                && item.Time >= 0
                && double.IsFinite(item.Location.X)
                && double.IsFinite(item.Location.Y))
            .OrderBy(item => item.Time)
            .ToList();

        var segments = new List<Segment>(map.Segments.Count);
        var clicks = new List<PointerClick>();

        foreach (ResolvedRecordingSegment resolved in map.Segments)
        {
            var mapped = new List<MappedEvent>();
            PointerEventRecord? seed = ordered.LastOrDefault(
                item => item.Time < resolved.SourceStart - Epsilon);
            bool hasSeed = false;

            if (seed is not null)
            {
                PointerEventRecord? firstInRange = ordered.FirstOrDefault(
                    item => item.Time >= resolved.SourceStart - Epsilon
                        && item.Time < resolved.SourceEnd);
                if (firstInRange is not null
                    && firstInRange.Time > resolved.SourceStart + Epsilon)
                {
                    mapped.Add(new MappedEvent(
                        resolved.OutputStart,
                        seed.Location,
                        PointerEventKind.Move));
                    hasSeed = true;
                }
            }

            foreach (PointerEventRecord item in ordered)
            {
                if (item.Time < resolved.SourceStart - Epsilon
                    || item.Time >= resolved.SourceEnd)
                {
                    continue;
                }

                double outputTime = resolved.OutputStart
                    + (item.Time - resolved.SourceStart) / resolved.PlaybackRate;
                outputTime = Math.Clamp(
                    outputTime,
                    resolved.OutputStart,
                    resolved.OutputEnd);
                mapped.Add(new MappedEvent(outputTime, item.Location, item.Kind));
                if (item.Kind != PointerEventKind.Move)
                {
                    clicks.Add(new PointerClick(
                        outputTime,
                        item.Location,
                        item.Kind));
                }
            }

            segments.Add(new Segment(
                resolved.OutputStart,
                resolved.OutputEnd,
                mapped,
                hasSeed));
        }

        return new PointerTrack(
            [.. segments],
            [.. clicks],
            [
                .. segments.Select(segment => new PointerTrackRange(
                    segment.OutputStart,
                    segment.OutputEnd,
                    segment.Events.Count > 0)),
            ]);
    }

    public PointerSample? Evaluate(double outputTime) =>
        Evaluate(outputTime, timeOffset: 0, hideWhenIdle: false, idleDelay: 1.2);

    /// <summary>
    /// 评估某输出时刻的光标。<paramref name="timeOffset"/> 为光标时间校准：
    /// 正值表示光标相对画面提前出现；<paramref name="hideWhenIdle"/> 在
    /// 指针静止超过 <paramref name="idleDelay"/> 秒时返回 Visible=false。
    /// </summary>
    public PointerSample? Evaluate(
        double outputTime,
        double timeOffset,
        bool hideWhenIdle,
        double idleDelay)
    {
        if (!double.IsFinite(outputTime))
        {
            return null;
        }

        double queryTime = outputTime;
        if (timeOffset != 0 && double.IsFinite(timeOffset))
        {
            // 提前的光标在时间线末端不再越出半开区间（那会让光标凭空消失），
            // 收回到最后一个有效时刻，停在最后位置。
            queryTime = Math.Clamp(
                outputTime + timeOffset,
                0,
                Math.Max(TrackEnd - TimelineMap.Epsilon, 0));
        }

        int index = SegmentIndex(queryTime);
        if (index < 0)
        {
            return null;
        }

        Segment segment = _segments[index];
        if (segment.Events.Count == 0)
        {
            return null;
        }

        MappedEvent? current = Interpolate(segment, queryTime);
        if (current is null)
        {
            return null;
        }

        NormalizedPoint location = current.Value.Location;
        if (index > 0 && queryTime < segment.OutputStart + BridgeDuration)
        {
            Segment previous = _segments[index - 1];
            if (previous.Events.Count > 0)
            {
                double bridgeEnd = Math.Min(
                    segment.OutputStart + BridgeDuration,
                    segment.OutputEnd);
                if (bridgeEnd > segment.OutputStart + Epsilon)
                {
                    MappedEvent? target = Interpolate(segment, bridgeEnd);
                    if (target is not null)
                    {
                        double progress = Math.Clamp(
                            (queryTime - segment.OutputStart)
                                / (bridgeEnd - segment.OutputStart),
                            0,
                            1);
                        double eased = SmootherStep(progress);
                        location = Lerp(
                            previous.Events[^1].Location,
                            target.Value.Location,
                            eased);
                    }
                }
            }
        }

        NormalizedPoint? clickLocation = null;
        double clickProgress = 0;
        for (int eventIndex = segment.Events.Count - 1; eventIndex >= 0; eventIndex--)
        {
            MappedEvent item = segment.Events[eventIndex];
            if (item.Time > queryTime)
            {
                continue;
            }

            double age = queryTime - item.Time;
            if (age > ClickHighlightDuration)
            {
                break;
            }

            if (item.Kind != PointerEventKind.Move)
            {
                clickLocation = item.Location;
                clickProgress = age / ClickHighlightDuration;
                break;
            }
        }

        bool visible = true;
        if (hideWhenIdle
            && LastEventTimeAtOrBefore(queryTime, index) is { } lastEventTime
            && queryTime - lastEventTime > idleDelay)
        {
            visible = false;
        }

        return new PointerSample(location, clickLocation, clickProgress, visible);
    }

    /// <summary>轨迹覆盖的输出时间终点。</summary>
    public double TrackEnd => _segments.Length == 0 ? 0 : _segments[^1].OutputEnd;

    /// <summary>不晚于 <paramref name="time"/> 的最近一次指针活动时间。</summary>
    private double? LastEventTimeAtOrBefore(double time, int segmentIndex)
    {
        for (int index = segmentIndex; index >= 0; index--)
        {
            List<MappedEvent> events = _segments[index].Events;
            int lower = 0;
            int upper = events.Count;
            while (lower < upper)
            {
                int middle = lower + (upper - lower) / 2;
                if (events[middle].Time <= time)
                {
                    lower = middle + 1;
                }
                else
                {
                    upper = middle;
                }
            }

            if (lower > 0)
            {
                return events[lower - 1].Time;
            }
        }

        return null;
    }

    private int SegmentIndex(double outputTime)
    {
        int lower = 0;
        int upper = _segments.Length;
        while (lower < upper)
        {
            int middle = lower + (upper - lower) / 2;
            if (_segments[middle].OutputEnd <= outputTime)
            {
                lower = middle + 1;
            }
            else
            {
                upper = middle;
            }
        }

        if (lower >= _segments.Length)
        {
            return -1;
        }

        return outputTime >= _segments[lower].OutputStart ? lower : -1;
    }

    private static MappedEvent? Interpolate(Segment segment, double outputTime)
    {
        if (segment.Events.Count == 0)
        {
            return null;
        }

        int lower = 0;
        int upper = segment.Events.Count;
        while (lower < upper)
        {
            int middle = lower + (upper - lower) / 2;
            if (segment.Events[middle].Time <= outputTime)
            {
                lower = middle + 1;
            }
            else
            {
                upper = middle;
            }
        }

        if (lower == 0)
        {
            // 没有可用的前置事件：片段起点之前不显示光标。
            return segment.HasSeed ? segment.Events[0] : null;
        }

        if (lower >= segment.Events.Count)
        {
            return segment.Events[^1];
        }

        MappedEvent before = segment.Events[lower - 1];
        MappedEvent after = segment.Events[lower];
        double span = after.Time - before.Time;
        if (span <= Epsilon)
        {
            return after;
        }

        double progress = Math.Clamp((outputTime - before.Time) / span, 0, 1);
        return new MappedEvent(
            outputTime,
            Lerp(before.Location, after.Location, progress),
            before.Kind);
    }

    private static NormalizedPoint Lerp(
        NormalizedPoint start,
        NormalizedPoint end,
        double progress) =>
        new(
            start.X + (end.X - start.X) * progress,
            start.Y + (end.Y - start.Y) * progress);

    private static double SmootherStep(double value)
    {
        double clamped = Math.Clamp(value, 0, 1);
        return clamped * clamped * clamped
            * (clamped * (clamped * 6 - 15) + 10);
    }

    private readonly record struct MappedEvent(
        double Time,
        NormalizedPoint Location,
        PointerEventKind Kind);

    private sealed record Segment(
        double OutputStart,
        double OutputEnd,
        List<MappedEvent> Events,
        bool HasSeed);
}
