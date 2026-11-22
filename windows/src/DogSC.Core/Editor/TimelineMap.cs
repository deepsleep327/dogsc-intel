namespace DogSC.Core.Editor;

public enum TimelineMapErrorKind
{
    InvalidFullSourceDuration,
    EmptyEditedSequence,
    DuplicateSegmentId,
    InvalidSegment,
    SegmentOutsideSource,
    NonMonotonicSegments,
}

public sealed class TimelineMapException : Exception
{
    public TimelineMapException(TimelineMapErrorKind kind, string message, Guid? segmentId = null)
        : base(message)
    {
        Kind = kind;
        SegmentId = segmentId;
    }

    public TimelineMapErrorKind Kind { get; }

    public Guid? SegmentId { get; }
}

/// <summary>解析后的主片段：源区间 + 在输出时钟上的起点。</summary>
public readonly record struct ResolvedRecordingSegment(
    Guid Id,
    double SourceStart,
    double SourceDuration,
    double PlaybackRate,
    double OutputStart)
{
    public double SourceEnd => SourceStart + SourceDuration;

    public double OutputDuration => SourceDuration / PlaybackRate;

    public double OutputEnd => OutputStart + OutputDuration;

    public double SourceTimeAt(double outputTime) =>
        SourceStart + (outputTime - OutputStart) * PlaybackRate;
}

/// <summary>
/// 输出时间轴与原始录制时钟之间的唯一映射。
/// 片段数组顺序即输出顺序，源区间不允许重叠，因此每个原始时刻只有一个归属。
/// </summary>
public sealed class TimelineMap
{
    /// <summary>整段录制使用固定 ID，便于选择、裁切与撤销共用同一标识。</summary>
    public static readonly Guid FullRecordingSegmentId =
        new("00000000-0000-4000-8000-000000000001");

    /// <summary>与 macOS 版一致的浮点比较容差。</summary>
    public const double Epsilon = 1.0 / 120_000.0;

    private readonly ResolvedRecordingSegment[] _segments;

    private TimelineMap(IReadOnlyList<ResolvedRecordingSegment> segments, double fullSourceDuration)
    {
        _segments = [.. segments];
        FullSourceDuration = fullSourceDuration;
    }

    public IReadOnlyList<ResolvedRecordingSegment> Segments => _segments;

    public double FullSourceDuration { get; }

    public double OutputDuration => _segments.Length == 0 ? 0 : _segments[^1].OutputEnd;

    public static TimelineMap Create(SourceSequence sequence, double fullSourceDuration)
    {
        if (!double.IsFinite(fullSourceDuration) || fullSourceDuration <= 0)
        {
            throw new TimelineMapException(
                TimelineMapErrorKind.InvalidFullSourceDuration,
                "主录屏时长必须是正的有限数。");
        }

        IReadOnlyList<RecordingSegment> authored;
        if (sequence.IsFullRecording)
        {
            authored =
            [
                new RecordingSegment(FullRecordingSegmentId, 0, fullSourceDuration),
            ];
        }
        else
        {
            if (sequence.AuthoredSegments.Count == 0)
            {
                throw new TimelineMapException(
                    TimelineMapErrorKind.EmptyEditedSequence,
                    "剪辑后至少需要保留一个主录屏片段。");
            }

            authored = sequence.AuthoredSegments;
        }

        var identifiers = new HashSet<Guid>();
        var resolved = new List<ResolvedRecordingSegment>(authored.Count);
        double outputStart = 0;

        foreach (RecordingSegment segment in authored)
        {
            if (!identifiers.Add(segment.Id))
            {
                throw new TimelineMapException(
                    TimelineMapErrorKind.DuplicateSegmentId,
                    "时间线中存在重复的主片段。",
                    segment.Id);
            }

            if (!double.IsFinite(segment.SourceStart)
                || !double.IsFinite(segment.SourceDuration)
                || !double.IsFinite(segment.PlaybackRate)
                || segment.SourceStart < 0
                || segment.SourceDuration <= 0
                || segment.PlaybackRate <= 0
                || !double.IsFinite(segment.SourceEnd))
            {
                throw new TimelineMapException(
                    TimelineMapErrorKind.InvalidSegment,
                    "主片段包含无效的时间范围。",
                    segment.Id);
            }

            if (segment.SourceStart >= fullSourceDuration
                || segment.SourceEnd > fullSourceDuration + Epsilon)
            {
                throw new TimelineMapException(
                    TimelineMapErrorKind.SegmentOutsideSource,
                    "主片段超出原始录屏可用时长。",
                    segment.Id);
            }

            double resolvedDuration = Math.Min(
                segment.SourceDuration,
                fullSourceDuration - segment.SourceStart);
            if (resolvedDuration <= 0)
            {
                throw new TimelineMapException(
                    TimelineMapErrorKind.SegmentOutsideSource,
                    "主片段超出原始录屏可用时长。",
                    segment.Id);
            }

            resolved.Add(new ResolvedRecordingSegment(
                segment.Id,
                segment.SourceStart,
                resolvedDuration,
                segment.PlaybackRate,
                outputStart));
            outputStart += resolvedDuration / segment.PlaybackRate;
        }

        // 源区间必须互不重叠，但允许输出顺序与源顺序不同。
        foreach (RecordingSegment current in authored)
        {
            RecordingSegment? previous = null;
            foreach (RecordingSegment candidate in authored)
            {
                if (candidate.Id == current.Id
                    || candidate.SourceStart > current.SourceStart)
                {
                    continue;
                }

                if (previous is null
                    || candidate.SourceStart > previous.SourceStart
                    || (candidate.SourceStart == previous.SourceStart
                        && string.CompareOrdinal(
                            candidate.Id.ToString(),
                            previous.Id.ToString()) > 0))
                {
                    previous = candidate;
                }
            }

            if (previous is not null
                && current.SourceStart < previous.SourceEnd - Epsilon)
            {
                throw new TimelineMapException(
                    TimelineMapErrorKind.NonMonotonicSegments,
                    "主片段不能重复使用同一段源素材。",
                    current.Id);
            }
        }

        return new TimelineMap(resolved, fullSourceDuration);
    }

    /// <summary>找到输出时间所在的片段；恰好落在末端时返回 null。</summary>
    public ResolvedRecordingSegment? SegmentAtOutputTime(double outputTime)
    {
        if (!double.IsFinite(outputTime) || outputTime < 0 || outputTime >= OutputDuration)
        {
            return null;
        }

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
            return null;
        }

        ResolvedRecordingSegment candidate = _segments[lower];
        return outputTime >= candidate.OutputStart ? candidate : null;
    }

    public double? SourceTimeAt(double outputTime)
    {
        ResolvedRecordingSegment? segment = SegmentAtOutputTime(outputTime);
        return segment?.SourceTimeAt(outputTime);
    }

    public double? OutputTimeForSourceTime(double sourceTime)
    {
        if (!double.IsFinite(sourceTime))
        {
            return null;
        }

        foreach (ResolvedRecordingSegment segment in _segments)
        {
            if (sourceTime >= segment.SourceStart && sourceTime < segment.SourceEnd)
            {
                return segment.OutputStart
                    + (sourceTime - segment.SourceStart) / segment.PlaybackRate;
            }
        }

        return null;
    }

    public ResolvedRecordingSegment? SegmentForId(Guid id)
    {
        foreach (ResolvedRecordingSegment segment in _segments)
        {
            if (segment.Id == id)
            {
                return segment;
            }
        }

        return null;
    }
}
