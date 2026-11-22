using DogSC.Core.Media;

namespace DogSC.Core.Editor;

public enum ZoomTrackErrorKind
{
    InvalidTimelineDuration,
    InvalidClip,
    OutsideTimeline,
}

public sealed class ZoomTrackException : Exception
{
    public ZoomTrackException(
        ZoomTrackErrorKind kind,
        string message,
        Guid? clipId = null)
        : base(message)
    {
        Kind = kind;
        ClipId = clipId;
    }

    public ZoomTrackErrorKind Kind { get; }

    public Guid? ClipId { get; }
}

/// <summary>
/// 输出时钟上的缩放集合。片段可以重叠，重叠处后开始的片段优先，
/// 并在开头用短暂混合从下层片段过渡过来；关键帧或整段缓动决定缩放状态。
/// </summary>
public sealed class ZoomTrack
{
    public const double EaseDuration = 0.35;

    private const double Epsilon = 1e-6;
    private const double MinimumValidDuration = 0.05;

    private readonly ZoomClip[] _clips;

    private ZoomTrack(ZoomClip[] clips, double outputDuration)
    {
        _clips = clips;
        OutputDuration = outputDuration;
    }

    public IReadOnlyList<ZoomClip> Clips => _clips;

    public double OutputDuration { get; }

    public bool HasZoom => _clips.Length > 0;

    public static ZoomTrack Create(
        IReadOnlyList<ZoomClip>? clips,
        double outputDuration)
    {
        if (!double.IsFinite(outputDuration) || outputDuration <= 0)
        {
            throw new ZoomTrackException(
                ZoomTrackErrorKind.InvalidTimelineDuration,
                "缩放轨道需要有效的时间线时长。");
        }

        var normalized = new List<ZoomClip>();
        foreach (ZoomClip clip in clips ?? [])
        {
            if (!IsValidClip(clip))
            {
                throw new ZoomTrackException(
                    ZoomTrackErrorKind.InvalidClip,
                    "缩放片段包含无效参数。",
                    clip.Id);
            }

            if (clip.StartTime < -Epsilon
                || clip.EndTime > outputDuration + Epsilon)
            {
                throw new ZoomTrackException(
                    ZoomTrackErrorKind.OutsideTimeline,
                    "缩放片段超出时间线范围。",
                    clip.Id);
            }

            normalized.Add(NormalizeKeyframes(clip));
        }

        normalized.Sort((left, right) =>
        {
            int byStart = left.StartTime.CompareTo(right.StartTime);
            return byStart != 0
                ? byStart
                : left.EndTime.CompareTo(right.EndTime);
        });
        return new ZoomTrack([.. normalized], outputDuration);
    }

    public ZoomState Evaluate(double outputTime)
    {
        if (!double.IsFinite(outputTime))
        {
            return ZoomState.Identity;
        }

        int index = TopClipIndex(outputTime);
        if (index < 0)
        {
            return ZoomState.Identity;
        }

        ZoomClip top = _clips[index];
        ZoomState state = EvaluateClip(top, outputTime);

        ZoomClip? under = FindUnderClip(index, top.StartTime);
        if (under is not null && outputTime < top.StartTime + EaseDuration)
        {
            ZoomState previous = EvaluateClip(
                under,
                Math.Min(top.StartTime, under.EndTime - Epsilon));
            double progress = Math.Clamp(
                (outputTime - top.StartTime) / EaseDuration,
                0,
                1);
            state = Lerp(previous, state, ApplyEasing(progress, top.Easing));
        }

        return state;
    }

    public ZoomClip? ClipAt(double outputTime)
    {
        int index = TopClipIndex(outputTime);
        return index >= 0 ? _clips[index] : null;
    }

    public static double ApplyEasing(double progress, ZoomEasing easing)
    {
        double clamped = Math.Clamp(progress, 0, 1);
        return easing switch
        {
            ZoomEasing.Linear => clamped,
            ZoomEasing.EaseIn => clamped * clamped,
            ZoomEasing.EaseOut => 1 - (1 - clamped) * (1 - clamped),
            _ => SmootherStep(clamped),
        };
    }

    public static ZoomState EvaluateClip(ZoomClip clip, double outputTime)
    {
        double local = Math.Clamp(outputTime - clip.StartTime, 0, clip.Duration);
        if (clip.Keyframes is { Count: > 0 } keyframes)
        {
            return EvaluateKeyframes(keyframes, local, clip.Easing);
        }

        double ease = Math.Min(EaseDuration, clip.Duration / 2);
        double distanceToEdge = Math.Min(local, clip.Duration - local);
        double progress = ease > Epsilon
            ? Math.Clamp(distanceToEdge / ease, 0, 1)
            : 1;
        double eased = ApplyEasing(progress, clip.Easing);
        return new ZoomState(
            1 + (clip.Scale - 1) * eased,
            clip.Focus);
    }

    private static ZoomState EvaluateKeyframes(
        IReadOnlyList<ZoomKeyframe> keyframes,
        double local,
        ZoomEasing easing)
    {
        ZoomKeyframe first = keyframes[0];
        if (local <= first.Time)
        {
            return new ZoomState(first.Scale, first.Focus);
        }

        ZoomKeyframe last = keyframes[^1];
        if (local >= last.Time)
        {
            return new ZoomState(last.Scale, last.Focus);
        }

        for (int index = 0; index < keyframes.Count - 1; index++)
        {
            ZoomKeyframe start = keyframes[index];
            ZoomKeyframe end = keyframes[index + 1];
            if (local < start.Time || local > end.Time)
            {
                continue;
            }

            double span = end.Time - start.Time;
            double progress = span > Epsilon
                ? (local - start.Time) / span
                : 1;
            double eased = ApplyEasing(progress, easing);
            return new ZoomState(
                start.Scale + (end.Scale - start.Scale) * eased,
                new NormalizedPoint(
                    start.FocusX + (end.FocusX - start.FocusX) * eased,
                    start.FocusY + (end.FocusY - start.FocusY) * eased));
        }

        return new ZoomState(last.Scale, last.Focus);
    }

    private int TopClipIndex(double outputTime)
    {
        for (int index = _clips.Length - 1; index >= 0; index--)
        {
            ZoomClip clip = _clips[index];
            if (clip.StartTime <= outputTime + Epsilon
                && outputTime < clip.EndTime)
            {
                return index;
            }
        }

        return -1;
    }

    private ZoomClip? FindUnderClip(int topIndex, double topStart)
    {
        for (int index = topIndex - 1; index >= 0; index--)
        {
            ZoomClip clip = _clips[index];
            if (clip.StartTime >= topStart - Epsilon)
            {
                continue;
            }

            if (clip.EndTime >= topStart - Epsilon)
            {
                return clip;
            }
        }

        return null;
    }

    private static bool IsValidClip(ZoomClip clip)
    {
        return double.IsFinite(clip.StartTime)
            && double.IsFinite(clip.Duration)
            && double.IsFinite(clip.Scale)
            && double.IsFinite(clip.FocusX)
            && double.IsFinite(clip.FocusY)
            && clip.Duration >= MinimumValidDuration
            && clip.Scale >= ZoomClip.MinimumScale
            && clip.Scale <= ZoomClip.MaximumScale
            && clip.FocusX is >= 0 and <= 1
            && clip.FocusY is >= 0 and <= 1;
    }

    private static ZoomClip NormalizeKeyframes(ZoomClip clip)
    {
        if (clip.Keyframes is not { Count: > 0 } keyframes)
        {
            return clip;
        }

        var normalized = new List<ZoomKeyframe>(keyframes.Count);
        foreach (ZoomKeyframe keyframe in keyframes)
        {
            if (!double.IsFinite(keyframe.Time)
                || !double.IsFinite(keyframe.Scale)
                || !double.IsFinite(keyframe.FocusX)
                || !double.IsFinite(keyframe.FocusY)
                || keyframe.Time < -Epsilon
                || keyframe.Time > clip.Duration + Epsilon
                || keyframe.Scale < 1
                || keyframe.Scale > ZoomClip.MaximumScale
                || keyframe.FocusX is < 0 or > 1
                || keyframe.FocusY is < 0 or > 1)
            {
                throw new ZoomTrackException(
                    ZoomTrackErrorKind.InvalidClip,
                    "缩放关键帧包含无效参数。",
                    clip.Id);
            }

            normalized.Add(keyframe with
            {
                Time = Math.Clamp(keyframe.Time, 0, clip.Duration),
            });
        }

        normalized.Sort((left, right) => left.Time.CompareTo(right.Time));
        return clip with { Keyframes = normalized };
    }

    private static ZoomState Lerp(
        ZoomState start,
        ZoomState end,
        double progress)
    {
        return new ZoomState(
            start.Scale + (end.Scale - start.Scale) * progress,
            new NormalizedPoint(
                start.Focus.X + (end.Focus.X - start.Focus.X) * progress,
                start.Focus.Y + (end.Focus.Y - start.Focus.Y) * progress));
    }

    private static double SmootherStep(double value)
    {
        double clamped = Math.Clamp(value, 0, 1);
        return clamped * clamped * clamped
            * (clamped * (clamped * 6 - 15) + 10);
    }
}
