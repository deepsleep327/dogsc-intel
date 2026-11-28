using DogSC.Core.Media;

namespace DogSC.Core.Editor;

/// <summary>
/// 自动跟随光标规划器（移植自 macOS 版 AutoZoomPlanner 当前规划路径）。
/// 时间上接近的点击聚为一组，组内按缩放视口再做空间聚焦分组；
/// 每组生成一条带关键帧的缩放片段：入场放大、组内焦点依次切换、
/// 组尾包络跟随指针活动延长，断流后短暂停留再回落。
/// 规划在源时钟上进行，输出统一经 <see cref="ZoomClipTransforms.Remap"/> 搬到
/// 实际时间线的输出时钟，剪切与变速后的工程同样适用。
/// </summary>
public static class AutoZoomPlanner
{
    public const double DefaultZoomScale = 1.6;

    public const double DefaultHoldDuration = 0.9;

    public const double DefaultClickGroupGap = 1.4;

    /// <summary>焦点距画面边缘的安全边距，防止聚焦框越出画面。</summary>
    public const double DefaultSafeInset = 0.12;

    /// <summary>指针活动断流多久后允许包络开始回落。</summary>
    public const double ActivityIdleGap = 1.4;

    /// <summary>活动结束后额外停留的时长。</summary>
    public const double SettleHold = 0.55;

    private const double Epsilon = 1e-6;

    /// <summary>在指定时间线上生成自动跟随的缩放片段（输出时钟）。</summary>
    public static IReadOnlyList<ZoomClip> Plan(
        TimelineMap map,
        IReadOnlyList<PointerEventRecord> events,
        double zoomScale = DefaultZoomScale,
        ZoomEasing easing = ZoomEasing.Spring)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(events);

        IReadOnlyList<ZoomClip> sourceClips = PlanSourceClips(
            events,
            zoomScale,
            easing,
            map.FullSourceDuration);
        if (sourceClips.Count == 0)
        {
            return [];
        }

        TimelineMap identity = TimelineMap.Create(
            SourceSequence.CreateFullRecording(),
            map.FullSourceDuration);
        return ZoomClipTransforms.Remap(sourceClips, identity, map);
    }

    /// <summary>在源时钟上规划缩放片段；点击时间即源时间。</summary>
    public static IReadOnlyList<ZoomClip> PlanSourceClips(
        IReadOnlyList<PointerEventRecord> events,
        double zoomScale = DefaultZoomScale,
        ZoomEasing easing = ZoomEasing.Spring,
        double sourceDuration = double.PositiveInfinity,
        double holdDuration = DefaultHoldDuration,
        double clickGroupGap = DefaultClickGroupGap,
        double safeInset = DefaultSafeInset)
    {
        ArgumentNullException.ThrowIfNull(events);

        double scale = Math.Clamp(
            double.IsFinite(zoomScale) ? zoomScale : DefaultZoomScale,
            ZoomClip.MinimumScale,
            ZoomClip.MaximumScale);
        double hold = double.IsFinite(holdDuration) ? Math.Max(holdDuration, 0) : DefaultHoldDuration;
        double gap = double.IsFinite(clickGroupGap) ? Math.Max(clickGroupGap, 0) : DefaultClickGroupGap;
        double inset = Math.Clamp(
            double.IsFinite(safeInset) ? safeInset : DefaultSafeInset,
            0,
            0.5);
        double transition = ZoomTrack.EaseDuration;
        double prep = transition * 0.18;
        NormalizedPoint center = new(0.5, 0.5);

        List<PointerEventRecord> clicks = events
            .Where(item => item.Kind is PointerEventKind.LeftClick or PointerEventKind.RightClick)
            .ToList();
        List<List<PointerEventRecord>> temporalGroups = TemporalGroups(clicks, gap);

        var result = new List<ZoomClip>();
        double earliestNextStart = 0;
        foreach (List<PointerEventRecord> group in temporalGroups)
        {
            PointerEventRecord first = group[0];
            PointerEventRecord last = group[^1];

            // 同一可见区域内的连续点击共享一个聚焦区：按钮、输入框和列表项
            // 在同一画面里时只应移动光标，而不是整块屏幕。只有累计点击范围
            // 超出缩放视口时才新建聚焦区（与 macOS 版一致）。
            double visibleExtent = 1 / Math.Max(scale, 1);
            List<SpatialFocusGroup> focusGroups = SpatialFocusGroups(
                group,
                visibleExtent * 0.50,
                visibleExtent * 0.70);
            if (focusGroups.Count == 0)
            {
                continue;
            }

            double start = Math.Max(Math.Max(first.Time - prep, earliestNextStart), 0);
            double enterEnd = start + transition;
            double holdEnd = Math.Max(last.Time + hold, enterEnd);
            double end = holdEnd + transition;
            if (end - start <= 0.01)
            {
                earliestNextStart = Math.Max(earliestNextStart, last.Time);
                continue;
            }

            NormalizedPoint primaryFocus = focusGroups[0].Focus.Constrained(inset);
            var keyframes = new List<ZoomKeyframe>(focusGroups.Count + 3)
            {
                new(0, 1, center.X, center.Y),
                new(transition, scale, primaryFocus.X, primaryFocus.Y),
            };
            for (int index = 1; index < focusGroups.Count; index++)
            {
                NormalizedPoint focus = focusGroups[index].Focus.Constrained(inset);
                double shiftTime = Math.Max(
                    focusGroups[index].FirstTime - start,
                    transition);
                keyframes.Add(new ZoomKeyframe(
                    shiftTime,
                    scale,
                    focus.X,
                    focus.Y));
            }

            NormalizedPoint lastFocus = focusGroups[^1].Focus.Constrained(inset);
            keyframes.Add(new ZoomKeyframe(
                holdEnd - start,
                scale,
                lastFocus.X,
                lastFocus.Y));
            keyframes.Add(new ZoomKeyframe(end - start, 1, center.X, center.Y));

            result.Add(new ZoomClip(
                Guid.NewGuid(),
                start,
                end - start,
                scale,
                primaryFocus.X,
                primaryFocus.Y,
                easing,
                keyframes));
            earliestNextStart = end;
        }

        result = ExtendHoldsThroughPointerActivity(
            clicks,
            events,
            result,
            ActivityIdleGap);
        return ClampToDuration(result, sourceDuration);
    }

    /// <summary>光标活动断流多久后算作一段跟随活动结束。</summary>
    public const double FollowIdleGap = 2.0;

    /// <summary>跟随活动结束后的额外停留时长。</summary>
    public const double FollowSettleHold = 0.55;

    /// <summary>跟随包络焦点关键帧的采样间隔。</summary>
    public const double FollowSampleInterval = 0.4;

    /// <summary>跟随焦点的一阶平滑系数（0–1，越小越柔和）。</summary>
    public const double FollowSmoothing = 0.35;

    /// <summary>光标活动跨度低于该值不成段，避免轻微抖动触发运镜。</summary>
    public const double FollowMinimumSpan = 0.3;

    /// <summary>打开工程时自动选跟随模式所需的最低移动事件数。</summary>
    public const int FollowMinimumMoves = 12;

    /// <summary>
    /// 跟随光标规划（输出时钟）：光标活跃（移动或点击）期间镜头以固定倍率
    /// 平滑追焦光标位置，断流后停留片刻回落。与点击规划互为替代——同一次
    /// 生成只选其一，避免两类包络交叠。
    /// </summary>
    public static IReadOnlyList<ZoomClip> PlanFollow(
        TimelineMap map,
        IReadOnlyList<PointerEventRecord> events,
        double zoomScale = DefaultZoomScale,
        ZoomEasing easing = ZoomEasing.Linear)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(events);

        IReadOnlyList<ZoomClip> sourceClips = PlanFollowSourceClips(
            events,
            zoomScale,
            easing,
            map.FullSourceDuration);
        if (sourceClips.Count == 0)
        {
            return [];
        }

        TimelineMap identity = TimelineMap.Create(
            SourceSequence.CreateFullRecording(),
            map.FullSourceDuration);
        return ZoomClipTransforms.Remap(sourceClips, identity, map);
    }

    /// <summary>在源时钟上规划跟随片段。</summary>
    public static IReadOnlyList<ZoomClip> PlanFollowSourceClips(
        IReadOnlyList<PointerEventRecord> events,
        double zoomScale = DefaultZoomScale,
        ZoomEasing easing = ZoomEasing.Linear,
        double sourceDuration = double.PositiveInfinity)
    {
        ArgumentNullException.ThrowIfNull(events);

        double scale = Math.Clamp(
            double.IsFinite(zoomScale) ? zoomScale : DefaultZoomScale,
            ZoomClip.MinimumScale,
            ZoomClip.MaximumScale);
        double transition = ZoomTrack.EaseDuration;
        double prep = transition * 0.18;
        NormalizedPoint center = new(0.5, 0.5);

        // 移动与点击都算活动：点击本身也是「光标在此处关注」的信号。
        List<PointerEventRecord> activity = events
            .Where(item => item.Kind
                is PointerEventKind.Move
                or PointerEventKind.LeftClick
                or PointerEventKind.RightClick)
            .Where(item => double.IsFinite(item.Time)
                && item.Time >= 0
                && double.IsFinite(item.Location.X)
                && double.IsFinite(item.Location.Y))
            .OrderBy(item => item.Time)
            .ToList();
        if (activity.Count == 0)
        {
            return [];
        }

        var result = new List<ZoomClip>();
        double earliestNextStart = 0;
        int segmentStart = 0;
        for (int index = 1; index <= activity.Count; index++)
        {
            bool isLast = index == activity.Count;
            if (!isLast
                && activity[index].Time - activity[index - 1].Time <= FollowIdleGap)
            {
                continue;
            }

            // [segmentStart, index) 是一段连续活动：断流即切分。
            List<PointerEventRecord> segment = activity.GetRange(segmentStart, index - segmentStart);
            segmentStart = index;
            double span = segment[^1].Time - segment[0].Time;
            if (span < FollowMinimumSpan)
            {
                continue;
            }

            double start = Math.Max(Math.Max(segment[0].Time - prep, earliestNextStart), 0);
            double holdEnd = segment[^1].Time + FollowSettleHold;
            double end = holdEnd + transition;
            if (end - start <= transition + Epsilon)
            {
                earliestNextStart = Math.Max(earliestNextStart, segment[^1].Time);
                continue;
            }

            // 段内对光标位置做一阶 EMA 平滑，得到每个事件时刻的追焦焦点。
            var smoothed = new List<(double Time, NormalizedPoint Focus)>(segment.Count);
            NormalizedPoint smoothedFocus = segment[0].Location;
            foreach (PointerEventRecord item in segment)
            {
                smoothedFocus = new NormalizedPoint(
                    smoothedFocus.X + FollowSmoothing * (item.Location.X - smoothedFocus.X),
                    smoothedFocus.Y + FollowSmoothing * (item.Location.Y - smoothedFocus.Y));
                smoothed.Add((item.Time, smoothedFocus.Constrained(DefaultSafeInset)));
            }

            var keyframes = new List<ZoomKeyframe>
            {
                new(0, 1, center.X, center.Y),
            };
            NormalizedPoint lastKeyframeFocus = center;
            void AddFocus(double localTime, NormalizedPoint focus)
            {
                // 时间必须严格递增；焦点几乎没动时不重复出关键帧。
                if (keyframes[^1].Time >= localTime - Epsilon)
                {
                    return;
                }

                if (Math.Abs(focus.X - lastKeyframeFocus.X) < 0.015
                    && Math.Abs(focus.Y - lastKeyframeFocus.Y) < 0.015)
                {
                    return;
                }

                keyframes.Add(new ZoomKeyframe(localTime, scale, focus.X, focus.Y));
                lastKeyframeFocus = focus;
            }

            int cursor = 0;
            for (double localTime = transition; localTime < span; localTime += FollowSampleInterval)
            {
                double sourceTime = segment[0].Time + localTime;
                while (cursor + 1 < smoothed.Count
                    && smoothed[cursor + 1].Time <= sourceTime)
                {
                    cursor++;
                }

                AddFocus(localTime, smoothed[cursor].Focus);
            }

            // 停留在最后平滑位置再回落：光标停住时镜头不会立刻跳走。
            NormalizedPoint settleFocus = smoothed[^1].Focus;
            double holdLocal = holdEnd - start;
            if (keyframes[^1].Time < holdLocal - Epsilon)
            {
                keyframes.Add(new ZoomKeyframe(holdLocal, scale, settleFocus.X, settleFocus.Y));
            }

            keyframes.Add(new ZoomKeyframe(end - start, 1, center.X, center.Y));

            result.Add(new ZoomClip(
                Guid.NewGuid(),
                start,
                end - start,
                scale,
                keyframes[1].FocusX,
                keyframes[1].FocusY,
                easing,
                keyframes));
            earliestNextStart = end;
        }

        return ClampToDuration(result, sourceDuration);
    }

    private static List<List<PointerEventRecord>> TemporalGroups(
        List<PointerEventRecord> clicks,
        double gap)
    {
        var ordered = clicks
            .Where(item => double.IsFinite(item.Time)
                && item.Time >= 0
                && double.IsFinite(item.Location.X)
                && double.IsFinite(item.Location.Y))
            .OrderBy(item => item.Time)
            .ToList();
        var groups = new List<List<PointerEventRecord>>();
        foreach (PointerEventRecord click in ordered)
        {
            if (groups.Count > 0
                && click.Time - groups[^1][^1].Time <= gap)
            {
                groups[^1].Add(click);
            }
            else
            {
                groups.Add([click]);
            }
        }

        return groups;
    }

    private sealed class SpatialFocusGroup(PointerEventRecord click)
    {
        public double FirstTime { get; } = click.Time;

        private double _minX = click.Location.X;
        private double _maxX = click.Location.X;
        private double _minY = click.Location.Y;
        private double _maxY = click.Location.Y;

        public NormalizedPoint Focus => new(
            (_minX + _maxX) / 2,
            (_minY + _maxY) / 2);

        public bool CanInclude(
            PointerEventRecord click,
            double maximumSpanX,
            double maximumSpanY)
        {
            return Math.Max(_maxX, click.Location.X) - Math.Min(_minX, click.Location.X) <= maximumSpanX
                && Math.Max(_maxY, click.Location.Y) - Math.Min(_minY, click.Location.Y) <= maximumSpanY;
        }

        public void Add(PointerEventRecord click)
        {
            _minX = Math.Min(_minX, click.Location.X);
            _maxX = Math.Max(_maxX, click.Location.X);
            _minY = Math.Min(_minY, click.Location.Y);
            _maxY = Math.Max(_maxY, click.Location.Y);
        }
    }

    private static List<SpatialFocusGroup> SpatialFocusGroups(
        List<PointerEventRecord> clicks,
        double maximumSpanX,
        double maximumSpanY)
    {
        var groups = new List<SpatialFocusGroup>();
        foreach (PointerEventRecord click in clicks)
        {
            if (groups.Count > 0
                && groups[^1].CanInclude(click, maximumSpanX, maximumSpanY))
            {
                groups[^1].Add(click);
            }
            else
            {
                groups.Add(new SpatialFocusGroup(click));
            }
        }

        return groups;
    }

    /// <summary>
    /// 组尾停留跟随指针活动：活动断流后短暂停留再回落。
    /// 延长通过整体后移「停留」与「回落」两个关键帧实现，且不会越过下一条包络。
    /// </summary>
    private static List<ZoomClip> ExtendHoldsThroughPointerActivity(
        List<PointerEventRecord> clicks,
        IReadOnlyList<PointerEventRecord> events,
        List<ZoomClip> planned,
        double activityIdleGap)
    {
        if (planned.Count == 0 || clicks.Count == 0)
        {
            return planned;
        }

        List<PointerEventRecord> orderedEvents = events
            .Where(item => double.IsFinite(item.Time) && item.Time >= 0)
            .OrderBy(item => item.Time)
            .ToList();
        List<PointerEventRecord> orderedClicks = clicks
            .Where(item => double.IsFinite(item.Time) && item.Time >= 0)
            .OrderBy(item => item.Time)
            .ToList();

        var result = new List<ZoomClip>(planned);
        for (int index = 0; index < result.Count; index++)
        {
            ZoomClip clip = result[index];
            if (clip.Keyframes is not { Count: > 0 } keyframes)
            {
                continue;
            }

            PointerEventRecord? lastClick = LastClickAtOrBefore(
                orderedClicks,
                clip.EndTime + 0.000_1);
            if (lastClick is null || lastClick.Time < clip.StartTime - 0.000_1)
            {
                continue;
            }

            double nextStart = index + 1 < result.Count
                ? result[index + 1].StartTime
                : double.PositiveInfinity;
            double previousActivityTime = lastClick.Time;
            double activityEndTime = lastClick.Time;
            foreach (PointerEventRecord item in EventsAfter(orderedEvents, lastClick.Time))
            {
                if (item.Time >= nextStart - 0.000_1
                    || item.Time - previousActivityTime > activityIdleGap)
                {
                    break;
                }

                previousActivityTime = item.Time;
                activityEndTime = item.Time;
            }

            if (activityEndTime <= lastClick.Time + 0.000_1)
            {
                continue;
            }

            double extendedEnd = Math.Min(
                Math.Max(clip.EndTime, activityEndTime + SettleHold),
                nextStart);
            double extension = extendedEnd - clip.EndTime;
            if (extension <= 0.000_1)
            {
                continue;
            }

            // 只后移最后两个关键帧（停留、回落），组内焦点切换保持原时刻。
            ZoomKeyframe hold = keyframes[^2];
            ZoomKeyframe exit = keyframes[^1];
            var shifted = new List<ZoomKeyframe>(keyframes);
            shifted[^2] = hold with { Time = hold.Time + extension };
            shifted[^1] = exit with { Time = exit.Time + extension };
            result[index] = clip with
            {
                Duration = clip.Duration + extension,
                Keyframes = shifted,
            };
        }

        return result;
    }

    private static List<ZoomClip> ClampToDuration(
        List<ZoomClip> clips,
        double sourceDuration)
    {
        if (clips.Count == 0 || !double.IsFinite(sourceDuration) || sourceDuration <= 0)
        {
            return clips;
        }

        var result = new List<ZoomClip>(clips.Count);
        foreach (ZoomClip clip in clips)
        {
            if (clip.StartTime >= sourceDuration - Epsilon)
            {
                continue;
            }

            double duration = Math.Min(clip.EndTime, sourceDuration) - clip.StartTime;
            // 短于入场过渡的残段连放大都来不及完成：裁剪后关键帧只剩 t=0 的
            // 1× 帧，播放时完全不可见，只会污染缩放轨（真实案例：片尾点
            // 停止键被规划成 0.29s 的空壳）。比截断到片尾更彻底，整条丢弃。
            if (duration > ZoomTrack.EaseDuration)
            {
                // 裁短的同时同步裁剪关键帧：越界的关键帧会让 ZoomTrack.Create
                // 直接抛 InvalidClip，公开 API 不能返回违反不变量的片段。
                IReadOnlyList<ZoomKeyframe>? keyframes = clip.Keyframes;
                if (keyframes is { Count: > 0 })
                {
                    List<ZoomKeyframe> kept = keyframes
                        .Where(keyframe => keyframe.Time <= duration)
                        .ToList();
                    keyframes = kept.Count > 0 ? kept : null;
                }

                result.Add(clip with { Duration = duration, Keyframes = keyframes });
            }
        }

        return result;
    }

    private static PointerEventRecord? LastClickAtOrBefore(
        List<PointerEventRecord> orderedClicks,
        double time)
    {
        int lower = 0;
        int upper = orderedClicks.Count;
        while (lower < upper)
        {
            int middle = lower + (upper - lower) / 2;
            if (orderedClicks[middle].Time <= time)
            {
                lower = middle + 1;
            }
            else
            {
                upper = middle;
            }
        }

        return lower == 0 ? null : orderedClicks[lower - 1];
    }

    private static IEnumerable<PointerEventRecord> EventsAfter(
        List<PointerEventRecord> orderedEvents,
        double time)
    {
        int lower = 0;
        int upper = orderedEvents.Count;
        while (lower < upper)
        {
            int middle = lower + (upper - lower) / 2;
            if (orderedEvents[middle].Time <= time)
            {
                lower = middle + 1;
            }
            else
            {
                upper = middle;
            }
        }

        for (int index = lower; index < orderedEvents.Count; index++)
        {
            yield return orderedEvents[index];
        }
    }
}
