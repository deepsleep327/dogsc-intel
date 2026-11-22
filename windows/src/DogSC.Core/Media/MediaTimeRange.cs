namespace DogSC.Core.Media;

/// <summary>
/// 媒体轨道在素材时间轴上的位置。
/// 与 Core Media 解耦，供编辑器、时间线与导出器共用同一个已校验的时间区间。
/// </summary>
public readonly record struct MediaTimeRange
{
    private MediaTimeRange(double start, double duration)
    {
        Start = start;
        Duration = duration;
    }

    public double Start { get; }

    public double Duration { get; }

    public double End => Start + Duration;

    public static bool TryCreate(double start, double duration, out MediaTimeRange range)
    {
        double end = start + duration;
        if (!double.IsFinite(start)
            || !double.IsFinite(duration)
            || duration <= 0
            || !double.IsFinite(end))
        {
            range = default;
            return false;
        }

        range = new MediaTimeRange(start, duration);
        return true;
    }

    /// <summary>
    /// 把绝对呈现时间映射到固定大小的时间线区间。
    /// 区间为左闭右开，与 Core Media 的时间区间语义一致。
    /// </summary>
    public int? BucketIndex(double presentationTime, int bucketCount)
    {
        if (bucketCount <= 0
            || !double.IsFinite(presentationTime)
            || presentationTime < Start
            || presentationTime >= End)
        {
            return null;
        }

        double normalized = (presentationTime - Start) / Duration;
        int index = (int)(normalized * bucketCount);
        return Math.Min(Math.Max(index, 0), bucketCount - 1);
    }
}
