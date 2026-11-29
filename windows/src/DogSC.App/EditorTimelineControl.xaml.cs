using DogSC.Core.Editor;
using DogSC.Core.Media;
using DogSC.Core.Project;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace DogSC.App;

/// <summary>主轨片段的缩略图组，由窗口在后台解码后在 UI 线程提交。</summary>
public sealed record SegmentThumbnails(
    Guid SegmentId,
    IReadOnlyList<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> Frames);

/// <summary>
/// 多轨时间线：标尺、主录屏片段（含缩略图与拖拽重排）、音频切片（含波形）、
/// 缩放片段、指针轨与标记。控件只负责绘制和手势识别，
/// 所有编辑决策通过事件交回窗口提交。
/// </summary>
public sealed partial class EditorTimelineControl : UserControl
{
    private const double RulerHeight = 26;
    private const double ScreenHeight = 64;
    private const double AudioHeight = 40;
    private const double ZoomHeight = 30;
    private const double PointerHeight = 30;
    private const double MarkerHeight = 28;
    private const double ScreenTop = RulerHeight;
    private const double SystemAudioTop = ScreenTop + ScreenHeight;
    private const double MicrophoneTop = SystemAudioTop + AudioHeight;
    private const double ZoomTop = MicrophoneTop + AudioHeight;
    private const double PointerTop = ZoomTop + ZoomHeight;
    private const double MarkerTop = PointerTop + PointerHeight;
    private const double TotalHeight = MarkerTop + MarkerHeight;
    private const double MinimumPps = 8;
    private const double MaximumPps = 1200;
    private const double TrimHandleWidth = 9;
    private const double ZoomKeyframeSnap = 0.12;
    private const double ZoomKeyframeHitRadius = 7;

    private static readonly double[] TickSteps =
        [0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800];

    private TimelineMap? _map;
    private IReadOnlyList<TimelineMediaSlice> _systemAudio = [];
    private IReadOnlyList<TimelineMediaSlice> _microphone = [];
    private IReadOnlyList<RecordingMarker> _markers = [];
    private IReadOnlyList<ZoomClip> _zoomClips = [];
    private IReadOnlyList<SegmentThumbnails> _thumbnails = [];
    private float[]? _systemAudioPeaks;
    private float[]? _microphonePeaks;
    private double _waveformSourceDuration;
    private Guid? _selectedZoomId;
    private PointerTrack? _pointerTrack;
    private bool _hasSystemAudio;
    private bool _hasMicrophone;
    private double _pps = 80;
    private double _playhead;
    private Guid? _selectedId;
    private Line? _playheadLine;
    private Polygon? _playheadHandle;

    private bool _isDragging;
    private DragMode _dragMode;
    private bool _trimLeft;
    private Guid _trimSegmentId;
    private double? _trimTime;

    private Guid _reorderSegmentId;
    private double _reorderStartX;
    private double _reorderTime;

    private Guid _zoomDragId;
    private double _zoomDragStart;
    private double _zoomDragTime;
    private double _zoomOriginalStart;
    private double _zoomOriginalDuration;
    private bool _zoomTrimLeft;

    public EditorTimelineControl()
    {
        InitializeComponent();
        Scroller.SizeChanged += (_, _) => RenderAll();
        Loaded += (_, _) => RenderAll();
    }

    public event Action<double>? SeekRequested;

    public event Action<Guid?>? SelectionChanged;

    /// <summary>第一参数为片段 ID，第二参数为 true 表示左边缘。</summary>
    public event Action<Guid, bool, double>? TrimCommitted;

    public event Action<Guid?>? ZoomSelectionChanged;

    public event Action<double, double>? ZoomCreateRequested;

    /// <summary>缩放片段 ID、新的起点、新的时长。</summary>
    public event Action<Guid, double, double>? ZoomCommitRequested;

    /// <summary>拖拽重排提交：片段 ID 与释放位置的输出时间。</summary>
    public event Action<Guid, double>? ReorderCommitted;

    public double Duration => _map?.OutputDuration ?? 0;

    public Guid? SelectedSegmentId => _selectedId;

    public void SetData(
        TimelineMap map,
        IReadOnlyList<TimelineMediaSlice> systemAudio,
        IReadOnlyList<TimelineMediaSlice> microphone,
        IReadOnlyList<RecordingMarker> markers,
        bool hasSystemAudio,
        bool hasMicrophone,
        PointerTrack? pointerTrack = null,
        IReadOnlyList<ZoomClip>? zoomClips = null,
        Guid? selectedZoomId = null)
    {
        _map = map;
        _systemAudio = systemAudio;
        _microphone = microphone;
        _markers = markers;
        _pointerTrack = pointerTrack;
        _zoomClips = zoomClips ?? [];
        _selectedZoomId = selectedZoomId;
        _hasSystemAudio = hasSystemAudio;
        _hasMicrophone = hasMicrophone;
        SystemAudioDot.Opacity = hasSystemAudio ? 1 : 0.25;
        MicrophoneDot.Opacity = hasMicrophone ? 1 : 0.25;
        PointerDot.Opacity = pointerTrack?.HasPointer == true ? 1 : 0.25;
        ZoomDot.Opacity = _zoomClips.Count > 0 ? 1 : 0.25;
        if (_selectedZoomId is { } zoomId
            && _zoomClips.All(clip => clip.Id != zoomId))
        {
            _selectedZoomId = null;
        }
        if (_selectedId is { } selected && map.SegmentForId(selected) is null)
        {
            _selectedId = null;
        }

        _playhead = Math.Clamp(_playhead, 0, Duration);
        RenderAll();
    }

    /// <summary>提交主轨片段缩略图（由窗口在后台解码生成）。</summary>
    public void SetThumbnails(IReadOnlyList<SegmentThumbnails> thumbnails)
    {
        _thumbnails = thumbnails;
        RenderAll();
    }

    /// <summary>
    /// 提交音频波形峰值：按源素材时长均匀分桶的最大振幅（0–1）。
    /// </summary>
    public void SetWaveforms(
        float[]? systemAudioPeaks,
        float[]? microphonePeaks,
        double sourceDuration)
    {
        _systemAudioPeaks = systemAudioPeaks;
        _microphonePeaks = microphonePeaks;
        _waveformSourceDuration = sourceDuration;
        RenderAll();
    }

    public void SetSelection(Guid? segmentId)
    {
        if (_selectedId == segmentId)
        {
            return;
        }

        _selectedId = segmentId;
        RenderAll();
    }

    public void SetZoomSelection(Guid? zoomId)
    {
        if (_selectedZoomId == zoomId)
        {
            return;
        }

        _selectedZoomId = zoomId;
        RenderAll();
    }

    public void SetPlayhead(double outputTime, bool follow)
    {
        _playhead = Math.Clamp(
            double.IsFinite(outputTime) ? outputTime : 0,
            0,
            Duration);
        double x = _playhead * _pps;
        if (_playheadLine is null)
        {
            RenderAll();
        }
        else
        {
            _playheadLine.X1 = x;
            _playheadLine.X2 = x;
            Canvas.SetLeft(_playheadHandle, Math.Max(x - 5, 0));
        }

        if (follow && Scroller.ViewportWidth > 0)
        {
            double offset = Scroller.HorizontalOffset;
            double viewport = Scroller.ViewportWidth;
            if (x < offset + 16 || x > offset + viewport - 32)
            {
                Scroller.ChangeView(Math.Max(x - viewport * 0.35, 0), null, null, true);
            }
        }
    }

    public void ZoomIn() => ZoomAtCenter(1.25);

    public void ZoomOut() => ZoomAtCenter(1 / 1.25);

    public double SnapTime(double time) => SnapTime(time, excludeSegmentId: null);

    private void ZoomAtCenter(double factor)
    {
        double next = Math.Clamp(_pps * factor, MinimumPps, MaximumPps);
        if (Math.Abs(next - _pps) < 0.01)
        {
            return;
        }

        double viewport = Scroller.ViewportWidth;
        double center = Scroller.HorizontalOffset + viewport / 2;
        double anchorTime = _pps > 0 ? center / _pps : 0;
        _pps = next;
        RenderAll();
        Scroller.ChangeView(
            Math.Max(anchorTime * _pps - viewport / 2, 0),
            null,
            null,
            true);
    }

    private double SnapTime(double time, Guid? excludeSegmentId)
    {
        double clamped = Math.Clamp(time, 0, Duration);
        if (_map is null)
        {
            return clamped;
        }

        double threshold = 7 / _pps;
        double best = clamped;
        double bestDistance = threshold;

        void Consider(double candidate)
        {
            if (!double.IsFinite(candidate))
            {
                return;
            }

            double distance = Math.Abs(candidate - time);
            if (distance < bestDistance)
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        Consider(0);
        Consider(Duration);
        Consider(_playhead);
        foreach (ResolvedRecordingSegment segment in _map.Segments)
        {
            if (segment.Id == excludeSegmentId)
            {
                continue;
            }

            Consider(segment.OutputStart);
            Consider(segment.OutputEnd);
        }

        foreach ((RecordingMarker marker, double outputTime) in MappedMarkers())
        {
            _ = marker;
            Consider(outputTime);
        }

        foreach (TimelineMediaSlice slice in _systemAudio)
        {
            Consider(slice.OutputStart);
            Consider(slice.OutputEnd);
        }

        foreach (TimelineMediaSlice slice in _microphone)
        {
            Consider(slice.OutputStart);
            Consider(slice.OutputEnd);
        }

        if (_pointerTrack is not null)
        {
            foreach (PointerClick click in _pointerTrack.Clicks)
            {
                Consider(click.OutputTime);
            }
        }

        foreach (ZoomClip clip in _zoomClips)
        {
            Consider(clip.StartTime);
            Consider(clip.EndTime);
            if (clip.Keyframes is { Count: > 0 } keyframes)
            {
                foreach (ZoomKeyframe keyframe in keyframes)
                {
                    Consider(clip.StartTime + keyframe.Time);
                }
            }
        }

        Consider(Math.Round(clamped));
        return Math.Clamp(best, 0, Duration);
    }

    private void RenderAll()
    {
        if (Surface is null)
        {
            return;
        }

        Surface.Children.Clear();
        _playheadLine = null;
        _playheadHandle = null;

        double viewport = Scroller.ViewportWidth;
        double width = Math.Max(Duration * _pps + 24, viewport > 0 ? viewport : 480);
        Surface.Width = width;
        Surface.Height = TotalHeight;

        DrawTrackBackgrounds(width);
        DrawRuler(width);
        DrawMarkers();
        DrawAudioSlices(
            _systemAudio,
            SystemAudioTop,
            P.Rgb(0x26, 0xA6, 0x9A),
            _hasSystemAudio ? "音频已全部删除" : "未录制系统声音",
            _systemAudioPeaks);
        DrawAudioSlices(
            _microphone,
            MicrophoneTop,
            P.Rgb(0xF9, 0xA8, 0x25),
            _hasMicrophone ? "音频已全部删除" : "未录制麦克风",
            _microphonePeaks);
        DrawScreenClips();
        DrawZoomTrack();
        DrawPointerTrack();
        DrawTrimGuide();
        DrawPlayhead();
    }

    private void DrawTrackBackgrounds(double width)
    {
        AddRectangle(0, RulerHeight, width, ScreenHeight, Brush(P.TrackBand), null, 0, 0);
        AddRectangle(0, SystemAudioTop, width, AudioHeight, Brush(P.TrackBand), null, 0, 0);
        AddRectangle(0, MicrophoneTop, width, AudioHeight, Brush(P.TrackBand), null, 0, 0);
        AddRectangle(0, ZoomTop, width, ZoomHeight, Brush(P.TrackBand), null, 0, 0);
        AddRectangle(0, PointerTop, width, PointerHeight, Brush(P.TrackBand), null, 0, 0);
        AddRectangle(0, MarkerTop, width, MarkerHeight, Brush(P.TrackBand), null, 0, 0);

        foreach (double y in new[]
        {
            SystemAudioTop,
            MicrophoneTop,
            ZoomTop,
            PointerTop,
            MarkerTop,
            TotalHeight - 0.5,
        })
        {
            Surface.Children.Add(new Line
            {
                X1 = 0,
                X2 = width,
                Y1 = y,
                Y2 = y,
                Stroke = Brush(P.Hairline),
                StrokeThickness = 1,
            });
        }
    }

    private void DrawRuler(double width)
    {
        AddRectangle(0, 0, width, RulerHeight, Brush(P.Surface), null, 0, 0);
        double step = ChooseTickStep();
        for (double time = 0; time <= Duration + 1e-6; time += step)
        {
            double x = time * _pps;
            Surface.Children.Add(new Line
            {
                X1 = x,
                X2 = x,
                Y1 = 15,
                Y2 = RulerHeight,
                Stroke = Brush(P.HairlineStrong),
                StrokeThickness = 1,
            });
            var label = new TextBlock
            {
                Text = FormatTick(time, step),
                FontSize = 10,
                Foreground = Brush(P.InkTertiary),
            };
            Canvas.SetLeft(label, x + 4);
            Canvas.SetTop(label, 3);
            Surface.Children.Add(label);
        }
    }

    private void DrawScreenClips()
    {
        if (_map is null)
        {
            return;
        }

        int index = 0;
        foreach (ResolvedRecordingSegment segment in _map.Segments)
        {
            index++;
            double start = segment.OutputStart;
            double end = segment.OutputEnd;
            if (_trimTime is { } trimTime && _trimSegmentId == segment.Id)
            {
                if (_trimLeft)
                {
                    start = Math.Clamp(trimTime, 0, end);
                }
                else
                {
                    end = Math.Clamp(trimTime, start, Duration);
                }
            }

            double width = Math.Max((end - start) * _pps, 2);
            if (width <= 0.5)
            {
                continue;
            }

            double x = start * _pps;
            bool selected = segment.Id == _selectedId;
            IReadOnlyList<Microsoft.UI.Xaml.Media.Imaging.BitmapImage>? frames =
                _thumbnails.FirstOrDefault(item => item.SegmentId == segment.Id)?.Frames;
            bool hasThumbnails = frames is { Count: > 0 };
            var clip = new Rectangle
            {
                Width = width,
                Height = ScreenHeight - 16,
                RadiusX = 6,
                RadiusY = 6,
                Fill = selected
                    ? Brush(P.ScreenClipSelected, hasThumbnails ? (byte)150 : (byte)255)
                    : Brush(P.ScreenClip, hasThumbnails ? (byte)110 : (byte)255),
                Stroke = selected ? Brush(P.ScreenClipSelectedBorder) : Brush(P.ScreenClipBorder),
                StrokeThickness = selected ? 1.6 : 1,
            };
            Canvas.SetLeft(clip, x);
            Canvas.SetTop(clip, ScreenTop + 8);
            Surface.Children.Add(clip);
            ToolTipService.SetToolTip(
                clip,
                $"源 {FormatDuration(segment.SourceStart)} – {FormatDuration(segment.SourceEnd)}"
                + $" · {segment.PlaybackRate:0.##}×");

            if (hasThumbnails && frames is not null)
            {
                DrawThumbnailStrip(frames, x, width, segment.PlaybackRate);
            }

            if (width > 52)
            {
                string caption = $"片段 {index} · {FormatClipDuration(segment.OutputDuration)}"
                    + $" · {segment.PlaybackRate:0.##}×";
                if (hasThumbnails)
                {
                    // 胶片条上文字压图难读：改为 Mac 式深色小徽章。
                    string range = $"{FormatSourceTime(segment.SourceStart)} → {FormatSourceTime(segment.SourceEnd)}";
                    double badgeWidth = Math.Min(caption.Length * 6.6 + 18, Math.Max(width - 12, 30));
                    AddRectangle(
                        x + 6,
                        ScreenTop + 12,
                        badgeWidth,
                        22,
                        Brush(P.Ink, 185),
                        null,
                        0,
                        5);
                    var badgeText = new TextBlock
                    {
                        Text = caption,
                        FontSize = 10.5,
                        Foreground = Brush(255, 255, 255),
                        MaxWidth = Math.Max(badgeWidth - 12, 6),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    };
                    Canvas.SetLeft(badgeText, x + 12);
                    Canvas.SetTop(badgeText, ScreenTop + 15);
                    Surface.Children.Add(badgeText);
                    _ = range;
                }
                else
                {
                    var label = new TextBlock
                    {
                        Text = caption,
                        FontSize = 11,
                        Foreground = Brush(P.ScreenClipInk),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = Math.Max(width - 16, 4),
                    };
                    Canvas.SetLeft(label, x + 8);
                    Canvas.SetTop(label, ScreenTop + 17);
                    Surface.Children.Add(label);

                    var sourceLabel = new TextBlock
                    {
                        Text = $"{FormatSourceTime(segment.SourceStart)} → {FormatSourceTime(segment.SourceEnd)}",
                        FontSize = 9.5,
                        Foreground = Brush(P.ScreenClipSubInk),
                        Opacity = 0.75,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = Math.Max(width - 16, 4),
                    };
                    Canvas.SetLeft(sourceLabel, x + 8);
                    Canvas.SetTop(sourceLabel, ScreenTop + 37);
                    Surface.Children.Add(sourceLabel);
                }
            }

            if (selected && width > TrimHandleWidth * 2)
            {
                AddRectangle(
                    x + 1,
                    ScreenTop + 11,
                    4,
                    ScreenHeight - 22,
                    Brush(P.ScreenHandle),
                    null,
                    2,
                    0);
                AddRectangle(
                    x + width - 5,
                    ScreenTop + 11,
                    4,
                    ScreenHeight - 22,
                    Brush(P.ScreenHandle),
                    null,
                    2,
                    0);
            }
        }

        // 拖拽重排幻影：跟随释放位置的目标槽位。
        if (_isDragging
            && _dragMode == DragMode.Reorder
            && _map?.SegmentForId(_reorderSegmentId) is { } dragging
            && Math.Abs(_reorderTime * _pps - _reorderStartX) > 8)
        {
            double dragWidth = Math.Max(dragging.OutputDuration * _pps, 2);
            double ghostX = Math.Clamp(
                _reorderTime * _pps - dragWidth / 2,
                0,
                Math.Max(Duration * _pps - dragWidth, 0));
            AddRectangle(
                ghostX,
                ScreenTop + 8,
                dragWidth,
                ScreenHeight - 16,
                Brush(P.ScreenClipSelectedBorder, 90),
                Brush(P.ScreenClipSelectedBorder, 200),
                1.4,
                6);
        }
    }

    /// <summary>在主轨片段内铺满缩略图胶片：每个缩略图占一个均匀插槽。</summary>
    private void DrawThumbnailStrip(
        IReadOnlyList<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> frames,
        double clipX,
        double clipWidth,
        double playbackRate)
    {
        _ = playbackRate;
        if (frames.Count == 0 || clipWidth <= 4)
        {
            return;
        }

        double slot = clipWidth / frames.Count;
        double tileHeight = ScreenHeight - 16;
        for (int index = 0; index < frames.Count; index++)
        {
            var image = new Image
            {
                Source = frames[index],
                Width = Math.Max(slot, 1),
                Height = tileHeight,
                Stretch = Stretch.Fill,
            };
            Canvas.SetLeft(image, clipX + index * slot);
            Canvas.SetTop(image, ScreenTop + 8);
            Surface.Children.Add(image);
        }
    }

    private void DrawAudioSlices(
        IReadOnlyList<TimelineMediaSlice> slices,
        double top,
        Color color,
        string emptyText,
        float[]? peaks = null)
    {
        if (slices.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = emptyText,
                FontSize = 10,
                Foreground = Brush(P.InkTertiary),
                Opacity = 0.55,
            };
            Canvas.SetLeft(empty, 12);
            Canvas.SetTop(empty, top + 14);
            Surface.Children.Add(empty);
            return;
        }

        foreach (TimelineMediaSlice slice in slices)
        {
            double width = Math.Max(slice.Duration * _pps, 2);
            double x = slice.OutputStart * _pps;
            AddRectangle(
                x,
                top + 7,
                width,
                AudioHeight - 14,
                peaks is null ? Brush(color, 190) : Brush(color, 120),
                Brush(color, 255),
                1,
                5);

            if (peaks is not null && _waveformSourceDuration > 0 && width > 6)
            {
                DrawWaveform(slice, x, width, top, color, peaks);
            }

            if (width > 78)
            {
                var label = new TextBlock
                {
                    Text = top < MicrophoneTop ? "系统声音" : "麦克风",
                    FontSize = 10,
                    Foreground = Brush(P.Ink),
                    Opacity = 0.75,
                    MaxWidth = Math.Max(width - 12, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Canvas.SetLeft(label, x + 7);
                Canvas.SetTop(label, top + 13);
                Surface.Children.Add(label);
            }
        }
    }

    /// <summary>按切片源区间取样峰值，在切片内部画振幅条。</summary>
    private void DrawWaveform(
        TimelineMediaSlice slice,
        double x,
        double width,
        double top,
        Color color,
        float[] peaks)
    {
        int bars = (int)Math.Clamp(width / 3, 6, 240);
        double midY = top + AudioHeight / 2.0;
        double amplitude = AudioHeight / 2.0 - 6;
        // 深化两档的描边色，保证在浅色轨道填充上有对比。
        var stroke = Brush(
            (byte)(color.R * 45 / 100),
            (byte)(color.G * 45 / 100),
            (byte)(color.B * 45 / 100),
            235);
        for (int index = 0; index < bars; index++)
        {
            double outputTime = slice.OutputStart
                + (index + 0.5) * slice.Duration / bars;
            double sourceTime = slice.SourceStart
                + (outputTime - slice.OutputStart) * slice.SourceTimeScale;
            int bucket = (int)(sourceTime / _waveformSourceDuration * peaks.Length);
            if (bucket < 0 || bucket >= peaks.Length)
            {
                continue;
            }

            float level = Math.Clamp(peaks[bucket], 0, 1);
            double barX = x + (index + 0.5) * width / bars;
            double halfSpan = Math.Max(amplitude * level, 0.8);
            Surface.Children.Add(new Line
            {
                X1 = barX,
                X2 = barX,
                Y1 = midY - halfSpan,
                Y2 = midY + halfSpan,
                Stroke = stroke,
                StrokeThickness = 1.8,
            });
        }
    }

    private void DrawZoomTrack()
    {
        foreach (ZoomClip clip in _zoomClips)
        {
            double start = clip.StartTime;
            double end = clip.EndTime;
            bool dragging = _isDragging
                && _zoomDragId == clip.Id
                && _dragMode is DragMode.ZoomMove or DragMode.ZoomTrim;

            if (dragging)
            {
                if (_dragMode == DragMode.ZoomMove)
                {
                    double maxStart = Math.Max(Duration - _zoomOriginalDuration, 0);
                    start = Math.Clamp(
                        _zoomOriginalStart + (_zoomDragTime - _zoomDragStart),
                        0,
                        maxStart);
                    end = start + _zoomOriginalDuration;
                }
                else if (_zoomTrimLeft)
                {
                    double originalEnd = _zoomOriginalStart + _zoomOriginalDuration;
                    start = Math.Clamp(
                        _zoomDragTime,
                        0,
                        Math.Max(originalEnd - ZoomClip.MinimumDuration, 0));
                    end = originalEnd;
                }
                else
                {
                    start = _zoomOriginalStart;
                    end = Math.Clamp(
                        _zoomDragTime,
                        _zoomOriginalStart + ZoomClip.MinimumDuration,
                        Duration);
                }
            }

            double width = Math.Max((end - start) * _pps, 2);
            if (width <= 0.5)
            {
                continue;
            }

            bool selected = clip.Id == _selectedZoomId;
            AddRectangle(
                start * _pps,
                ZoomTop + 6,
                width,
                ZoomHeight - 12,
                selected ? Brush(P.ZoomPillSelected, 240) : Brush(P.ZoomPill, 235),
                selected ? Brush(P.ZoomPillSelectedBorder) : Brush(P.ZoomPillBorder),
                selected ? 1.6 : 1,
                5);

            if (width > 42)
            {
                var label = new TextBlock
                {
                    Text = clip.HasKeyframes
                        ? "关键帧缩放"
                        : $"{clip.Scale:0.##}× · 自动",
                    FontSize = 10,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = Brush(P.ZoomInk),
                    MaxWidth = Math.Max(width - 12, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Canvas.SetLeft(label, start * _pps + 7);
                Canvas.SetTop(label, ZoomTop + 10);
                Surface.Children.Add(label);
            }

            ToolTipService.SetToolTip(
                Surface.Children[^1],
                clip.HasKeyframes
                    ? $"关键帧缩放 · {clip.Keyframes!.Count} 帧 · {FormatDuration(start)} – {FormatDuration(end)}"
                    : $"缩放 {clip.Scale:0.##}× · {FormatDuration(start)} – {FormatDuration(end)}");

            if (clip.Keyframes is { Count: > 0 } keyframes)
            {
                double clipDuration = end - start;
                foreach (ZoomKeyframe keyframe in keyframes)
                {
                    double localTime = keyframe.Time;
                    if (dragging
                        && _dragMode == DragMode.ZoomTrim
                        && _zoomTrimLeft)
                    {
                        localTime -= start - clip.StartTime;
                    }

                    if (localTime < -0.001 || localTime > clipDuration + 0.001)
                    {
                        continue;
                    }

                    double keyframeX = (start + localTime) * _pps;
                    double keyframeY = ZoomTop + ZoomHeight / 2.0;
                    double outputTime = start + localTime;
                    bool active = _selectedZoomId == clip.Id
                        && Math.Abs(outputTime - _playhead) <= ZoomKeyframeSnap;
                    var diamond = new Polygon
                    {
                        Points = new PointCollection
                        {
                            new Point(keyframeX, keyframeY - 4),
                            new Point(keyframeX + 4, keyframeY),
                            new Point(keyframeX, keyframeY + 4),
                            new Point(keyframeX - 4, keyframeY),
                        },
                        Fill = active
                            ? Brush(P.MarkerDiamond)
                            : Brush(P.ZoomKeyframe),
                    };
                    Surface.Children.Add(diamond);
                }
            }
        }
        if (_isDragging && _dragMode == DragMode.ZoomCreate)
        {
            double start = Math.Min(_zoomDragStart, _zoomDragTime);
            double end = Math.Max(_zoomDragStart, _zoomDragTime);
            if (end - start < 0.05)
            {
                end = start + 0.05;
            }

            double width = Math.Max((end - start) * _pps, 2);
            AddRectangle(
                start * _pps,
                ZoomTop + 6,
                width,
                ZoomHeight - 12,
                Brush(P.ScreenClipSelectedBorder, 90),
                Brush(P.ScreenClipSelectedBorder),
                1,
                5);
            if (width > 42)
            {
                var label = new TextBlock
                {
                    Text = "新缩放",
                    FontSize = 10,
                    Foreground = Brush(P.ZoomInk),
                };
                Canvas.SetLeft(label, start * _pps + 7);
                Canvas.SetTop(label, ZoomTop + 10);
                Surface.Children.Add(label);
            }

            return;
        }

        if (_zoomClips.Count == 0)
        {
            var hint = new TextBlock
            {
                Text = "在此轨道拖动创建缩放",
                FontSize = 10,
                Foreground = Brush(P.InkTertiary),
                Opacity = 0.55,
            };
            Canvas.SetLeft(hint, 12);
            Canvas.SetTop(hint, ZoomTop + 8);
            Surface.Children.Add(hint);
        }
    }

    private void DrawPointerTrack()
    {
        if (_pointerTrack is null || !_pointerTrack.HasPointer)
        {
            var empty = new TextBlock
            {
                Text = "未记录指针",
                FontSize = 10,
                Foreground = Brush(P.InkTertiary),
                Opacity = 0.55,
            };
            Canvas.SetLeft(empty, 12);
            Canvas.SetTop(empty, PointerTop + 8);
            Surface.Children.Add(empty);
            return;
        }

        foreach (PointerTrackRange range in _pointerTrack.Ranges)
        {
            if (!range.HasEvents)
            {
                continue;
            }

            double width = Math.Max((range.End - range.Start) * _pps, 2);
            AddRectangle(
                range.Start * _pps,
                PointerTop + 11,
                width,
                8,
                Brush(P.PointerLine, 90),
                null,
                0,
                4);
        }

        foreach (PointerClick click in _pointerTrack.Clicks)
        {
            double x = click.OutputTime * _pps;
            double y = PointerTop + PointerHeight / 2.0;
            bool left = click.Kind == PointerEventKind.LeftClick;
            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = left ? Brush(P.PointerDot) : Brush(P.PointerLine),
            };
            Canvas.SetLeft(dot, x - 4);
            Canvas.SetTop(dot, y - 4);
            Surface.Children.Add(dot);
            ToolTipService.SetToolTip(
                dot,
                $"{(left ? "左键" : "右键")} · {FormatDuration(click.OutputTime)}");
        }
    }

    private void DrawMarkers()
    {
        foreach ((RecordingMarker marker, double outputTime) in MappedMarkers())
        {
            double x = outputTime * _pps;
            var guide = new Line
            {
                X1 = x,
                X2 = x,
                Y1 = RulerHeight,
                Y2 = MarkerTop,
                Stroke = Brush(P.MarkerDiamond, 70),
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 4 },
            };
            Surface.Children.Add(guide);

            double y = MarkerTop + MarkerHeight / 2.0;
            var diamond = new Polygon
            {
                Points = new PointCollection
                {
                    new Point(x, y - 5),
                    new Point(x + 5, y),
                    new Point(x, y + 5),
                    new Point(x - 5, y),
                },
                Fill = Brush(P.MarkerDiamond),
            };
            Surface.Children.Add(diamond);
            ToolTipService.SetToolTip(
                diamond,
                $"标记 {marker.Number} · {FormatDuration(outputTime)}");

            var label = new TextBlock
            {
                Text = marker.Number.ToString(),
                FontSize = 9,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Brush(P.MarkerInk),
            };
            Canvas.SetLeft(label, x + 7);
            Canvas.SetTop(label, y - 7);
            Surface.Children.Add(label);
        }
    }

    private void DrawTrimGuide()
    {
        if (_dragMode != DragMode.Trim || _trimTime is not { } time)
        {
            return;
        }

        double x = time * _pps;
        Surface.Children.Add(new Line
        {
            X1 = x,
            X2 = x,
            Y1 = RulerHeight,
            Y2 = MarkerTop,
            Stroke = Brush(P.ScreenClipSelectedBorder, 170),
            StrokeThickness = 1,
        });
    }

    private void DrawPlayhead()
    {
        double x = _playhead * _pps;
        _playheadLine = new Line
        {
            X1 = x,
            X2 = x,
            Y1 = 0,
            Y2 = TotalHeight,
            Stroke = Brush(P.Playhead),
            StrokeThickness = 1.5,
        };
        Surface.Children.Add(_playheadLine);

        _playheadHandle = new Polygon
        {
            Points = new PointCollection
            {
                new Point(0, 0),
                new Point(10, 0),
                new Point(5, 7),
            },
            Fill = Brush(P.Playhead),
        };
        Canvas.SetLeft(_playheadHandle, Math.Max(x - 5, 0));
        Canvas.SetTop(_playheadHandle, 0);
        Surface.Children.Add(_playheadHandle);
    }

    private IEnumerable<(RecordingMarker Marker, double OutputTime)> MappedMarkers()
    {
        if (_map is null)
        {
            yield break;
        }

        foreach (RecordingMarker marker in _markers)
        {
            if (_map.OutputTimeForSourceTime(marker.SourceTime) is { } outputTime)
            {
                yield return (marker, outputTime);
            }
        }
    }

    private double ChooseTickStep()
    {
        foreach (double step in TickSteps)
        {
            if (step * _pps >= 56)
            {
                return step;
            }
        }

        return TickSteps[^1];
    }

    private ResolvedRecordingSegment? HitSegment(double x)
    {
        if (_map is null)
        {
            return null;
        }

        // 已选片段优先：剪切点正好落在两段交界处时，仍要能抓到它的边缘手柄。
        if (_selectedId is { } selectedId
            && _map.SegmentForId(selectedId) is { } selected)
        {
            double selectedLeft = selected.OutputStart * _pps;
            double selectedRight = selected.OutputEnd * _pps;
            if (x >= selectedLeft - TrimHandleWidth
                && x <= selectedRight + TrimHandleWidth)
            {
                return selected;
            }
        }

        foreach (ResolvedRecordingSegment segment in _map.Segments)
        {
            double left = segment.OutputStart * _pps;
            double right = segment.OutputEnd * _pps;
            if (x >= left && x < right)
            {
                return segment;
            }
        }

        return null;
    }

    private bool TryHitMarker(double x, out double outputTime)
    {
        outputTime = 0;
        double best = 9;
        bool found = false;
        foreach ((RecordingMarker marker, double time) in MappedMarkers())
        {
            _ = marker;
            double distance = Math.Abs(time * _pps - x);
            if (distance <= best)
            {
                best = distance;
                outputTime = time;
                found = true;
            }
        }

        return found;
    }

    private void SurfacePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        if (!point.Properties.IsLeftButtonPressed || _map is null)
        {
            return;
        }

        double x = point.Position.X;
        double y = point.Position.Y;
        _isDragging = true;
        _dragMode = DragMode.None;
        Surface.CapturePointer(e.Pointer);

        if (y <= RulerHeight)
        {
            BeginScrub(x);
        }
        else if (y >= ScreenTop && y < SystemAudioTop)
        {
            ResolvedRecordingSegment? hit = HitSegment(x);
            if (hit is { } segment)
            {
                if (_selectedId == segment.Id)
                {
                    double left = segment.OutputStart * _pps;
                    double right = segment.OutputEnd * _pps;
                    if (Math.Abs(x - left) <= TrimHandleWidth)
                    {
                        BeginTrim(segment.Id, leftEdge: true, x);
                    }
                    else if (Math.Abs(x - right) <= TrimHandleWidth)
                    {
                        BeginTrim(segment.Id, leftEdge: false, x);
                    }
                    else
                    {
                        Select(segment.Id);
                        BeginReorder(segment.Id, x);
                    }
                }
                else
                {
                    Select(segment.Id);
                    BeginReorder(segment.Id, x);
                }
            }
            else
            {
                Select(null);
                BeginScrub(x);
            }
        }
        else if (y >= ZoomTop && y < PointerTop)
        {
            BeginZoomGesture(x);
        }
        else if (y >= MarkerTop && y < TotalHeight)
        {
            if (TryHitMarker(x, out double markerTime))
            {
                _dragMode = DragMode.Scrub;
                SetPlayhead(markerTime, follow: false);
                SeekRequested?.Invoke(markerTime);
            }
            else
            {
                BeginScrub(x);
            }
        }
        else
        {
            BeginScrub(x);
        }

        e.Handled = true;
    }

    private void SurfacePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        Point position = e.GetCurrentPoint(Surface).Position;
        if (_dragMode == DragMode.Scrub)
        {
            double time = SnapTime(XToTime(position.X));
            SetPlayhead(time, follow: false);
            SeekRequested?.Invoke(time);
        }
        else if (_dragMode == DragMode.Trim)
        {
            _trimTime = SnapTime(XToTime(position.X), _trimSegmentId);
            RenderAll();
        }
        else if (_dragMode == DragMode.Reorder)
        {
            _reorderTime = SnapTime(XToTime(position.X));
            RenderAll();
        }
        else if (_dragMode is DragMode.ZoomCreate
            or DragMode.ZoomMove
            or DragMode.ZoomTrim)
        {
            _zoomDragTime = SnapTime(XToTime(position.X));
            RenderAll();
        }
    }

    private void SurfacePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        if (_dragMode == DragMode.Trim && _trimTime is { } time)
        {
            TrimCommitted?.Invoke(_trimSegmentId, _trimLeft, time);
        }
        else if (_dragMode == DragMode.Reorder)
        {
            // 只有真正拖出一段距离才视为重排，否则保留单纯的选中语义。
            bool moved = Math.Abs(_reorderTime * _pps - _reorderStartX) > 8;
            if (moved)
            {
                ReorderCommitted?.Invoke(_reorderSegmentId, _reorderTime);
            }
        }
        else if (_dragMode == DragMode.ZoomCreate)
        {
            double start = Math.Min(_zoomDragStart, _zoomDragTime);
            double end = Math.Max(_zoomDragStart, _zoomDragTime);
            if (end - start < 0.25)
            {
                end = Math.Min(start + 2, Duration);
                if (end - start < ZoomClip.MinimumDuration)
                {
                    start = Math.Max(0, Duration - ZoomClip.MinimumDuration);
                    end = Duration;
                }
            }

            if (end - start >= ZoomClip.MinimumDuration)
            {
                ZoomCreateRequested?.Invoke(start, end);
            }
        }
        else if (_dragMode == DragMode.ZoomMove)
        {
            double maxStart = Math.Max(Duration - _zoomOriginalDuration, 0);
            double newStart = Math.Clamp(
                _zoomOriginalStart + (_zoomDragTime - _zoomDragStart),
                0,
                maxStart);
            ZoomCommitRequested?.Invoke(
                _zoomDragId,
                newStart,
                _zoomOriginalDuration);
        }
        else if (_dragMode == DragMode.ZoomTrim)
        {
            double originalEnd = _zoomOriginalStart + _zoomOriginalDuration;
            double newStart;
            double newDuration;
            if (_zoomTrimLeft)
            {
                newStart = Math.Clamp(
                    _zoomDragTime,
                    0,
                    Math.Max(originalEnd - ZoomClip.MinimumDuration, 0));
                newDuration = originalEnd - newStart;
            }
            else
            {
                newStart = _zoomOriginalStart;
                double newEnd = Math.Clamp(
                    _zoomDragTime,
                    _zoomOriginalStart + ZoomClip.MinimumDuration,
                    Duration);
                newDuration = newEnd - newStart;
            }

            ZoomCommitRequested?.Invoke(_zoomDragId, newStart, newDuration);
        }

        _dragMode = DragMode.None;
        _trimTime = null;
        Surface.ReleasePointerCapture(e.Pointer);
        RenderAll();
        e.Handled = true;
    }

    private void SurfacePointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _isDragging = false;
        _dragMode = DragMode.None;
        _trimTime = null;
        RenderAll();
    }

    private void SurfacePointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            _dragMode = DragMode.None;
            _trimTime = null;
            RenderAll();
        }
    }

    private void SurfacePointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        int delta = point.Properties.MouseWheelDelta;
        if ((e.KeyModifiers & VirtualKeyModifiers.Control) != 0)
        {
            double viewportX = point.Position.X - Scroller.HorizontalOffset;
            double anchorTime = _pps > 0 ? point.Position.X / _pps : 0;
            double factor = delta > 0 ? 1.2 : 1 / 1.2;
            double next = Math.Clamp(_pps * factor, MinimumPps, MaximumPps);
            if (Math.Abs(next - _pps) > 0.01)
            {
                _pps = next;
                RenderAll();
                Scroller.ChangeView(
                    Math.Max(anchorTime * _pps - viewportX, 0),
                    null,
                    null,
                    true);
            }

            e.Handled = true;
            return;
        }

        Scroller.ChangeView(
            Math.Max(Scroller.HorizontalOffset - delta, 0),
            null,
            null,
            true);
        e.Handled = true;
    }

    private void BeginScrub(double x)
    {
        _dragMode = DragMode.Scrub;
        double time = SnapTime(XToTime(x));
        SetPlayhead(time, follow: false);
        SeekRequested?.Invoke(time);
    }

    private void BeginTrim(Guid segmentId, bool leftEdge, double x)
    {
        _dragMode = DragMode.Trim;
        _trimSegmentId = segmentId;
        _trimLeft = leftEdge;
        _trimTime = SnapTime(XToTime(x), segmentId);
        RenderAll();
    }

    private void BeginReorder(Guid segmentId, double x)
    {
        if (_map is null || _map.Segments.Count <= 1)
        {
            return;
        }

        _dragMode = DragMode.Reorder;
        _reorderSegmentId = segmentId;
        _reorderStartX = x;
        _reorderTime = XToTime(x);
    }

    private void BeginZoomGesture(double x)
    {
        if (TryHitZoomKeyframe(x, out ZoomClip? keyframeClip, out double keyframeTime)
            && keyframeClip is not null)
        {
            SelectZoom(keyframeClip.Id);
            _dragMode = DragMode.None;
            double outputTime = keyframeClip.StartTime + keyframeTime;
            SetPlayhead(outputTime, follow: false);
            SeekRequested?.Invoke(outputTime);
            RenderAll();
            return;
        }

        ZoomClip? hit = HitZoomClip(x);
        if (hit is null)
        {
            SelectZoom(null);
            _dragMode = DragMode.ZoomCreate;
            _zoomDragStart = SnapTime(XToTime(x));
            _zoomDragTime = _zoomDragStart;
            RenderAll();
            return;
        }

        SelectZoom(hit.Id);
        double left = hit.StartTime * _pps;
        double right = hit.EndTime * _pps;
        _zoomDragId = hit.Id;
        _zoomDragStart = XToTime(x);
        _zoomDragTime = _zoomDragStart;
        _zoomOriginalStart = hit.StartTime;
        _zoomOriginalDuration = hit.Duration;

        if (Math.Abs(x - left) <= TrimHandleWidth)
        {
            _dragMode = DragMode.ZoomTrim;
            _zoomTrimLeft = true;
        }
        else if (Math.Abs(x - right) <= TrimHandleWidth)
        {
            _dragMode = DragMode.ZoomTrim;
            _zoomTrimLeft = false;
        }
        else
        {
            _dragMode = DragMode.ZoomMove;
        }

        RenderAll();
    }

    private ZoomClip? HitZoomClip(double x)
    {
        for (int index = _zoomClips.Count - 1; index >= 0; index--)
        {
            ZoomClip clip = _zoomClips[index];
            double left = clip.StartTime * _pps;
            double right = clip.EndTime * _pps;
            if (x >= left - 2 && x <= right + 2)
            {
                return clip;
            }
        }

        return null;
    }

    private bool TryHitZoomKeyframe(
        double x,
        out ZoomClip? clip,
        out double keyframeTime)
    {
        clip = null;
        keyframeTime = 0;
        for (int clipIndex = _zoomClips.Count - 1; clipIndex >= 0; clipIndex--)
        {
            ZoomClip candidate = _zoomClips[clipIndex];
            if (candidate.Keyframes is not { Count: > 0 } keyframes)
            {
                continue;
            }

            foreach (ZoomKeyframe keyframe in keyframes)
            {
                double keyframeX = (candidate.StartTime + keyframe.Time) * _pps;
                if (Math.Abs(x - keyframeX) <= ZoomKeyframeHitRadius)
                {
                    clip = candidate;
                    keyframeTime = keyframe.Time;
                    return true;
                }
            }
        }

        return false;
    }

    private void SelectZoom(Guid? zoomId)
    {
        if (_selectedZoomId == zoomId)
        {
            return;
        }

        _selectedZoomId = zoomId;
        RenderAll();
        ZoomSelectionChanged?.Invoke(zoomId);
    }

    private void Select(Guid? segmentId)
    {
        if (_selectedId == segmentId)
        {
            return;
        }

        _selectedId = segmentId;
        RenderAll();
        SelectionChanged?.Invoke(segmentId);
    }

    private double XToTime(double x) =>
        _pps <= 0 ? 0 : Math.Clamp(x / _pps, 0, Duration);

    private void AddRectangle(
        double left,
        double top,
        double width,
        double height,
        Brush fill,
        Brush? stroke,
        double strokeThickness,
        double radius)
    {
        var rectangle = new Rectangle
        {
            Width = Math.Max(width, 0),
            Height = Math.Max(height, 0),
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = strokeThickness,
            RadiusX = radius,
            RadiusY = radius,
        };
        Canvas.SetLeft(rectangle, left);
        Canvas.SetTop(rectangle, top);
        Surface.Children.Add(rectangle);
    }

    /// <summary>
    /// 时间线浅色调色板（对齐 macOS 版观感）。绘制代码只从这里取色，
    /// 不再散落十六进制字面量；App.xaml 的 XAML 令牌与这里保持一致。
    /// </summary>
    private static class P
    {
        public static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);

        public static readonly Color Surface = Rgb(0xFF, 0xFF, 0xFF);
        public static readonly Color TrackBand = Rgb(0xF7, 0xF8, 0xFA);
        public static readonly Color Hairline = Rgb(0xE4, 0xE7, 0xEB);
        public static readonly Color HairlineStrong = Rgb(0xD5, 0xD9, 0xDE);
        public static readonly Color InkTertiary = Rgb(0x9A, 0xA0, 0xA8);
        public static readonly Color Ink = Rgb(0x1A, 0x1D, 0x21);

        public static readonly Color ScreenClip = Rgb(0xEA, 0xF2, 0xFF);
        public static readonly Color ScreenClipSelected = Rgb(0xD6, 0xE4, 0xFF);
        public static readonly Color ScreenClipBorder = Rgb(0xB9, 0xD2, 0xF8);
        public static readonly Color ScreenClipSelectedBorder = Rgb(0x2F, 0x6B, 0xFF);
        public static readonly Color ScreenClipInk = Rgb(0x1F, 0x4E, 0x96);
        public static readonly Color ScreenClipSubInk = Rgb(0x5B, 0x7F, 0xB5);
        public static readonly Color ScreenHandle = Rgb(0x8F, 0xB8, 0xF8);

        public static readonly Color ZoomPill = Rgb(0xE8, 0xF5, 0xE9);
        public static readonly Color ZoomPillSelected = Rgb(0xC8, 0xE6, 0xC9);
        public static readonly Color ZoomPillBorder = Rgb(0xA5, 0xD6, 0xA7);
        public static readonly Color ZoomPillSelectedBorder = Rgb(0x2E, 0x7D, 0x32);
        public static readonly Color ZoomInk = Rgb(0x2E, 0x7D, 0x32);
        public static readonly Color ZoomKeyframe = Rgb(0x43, 0xA0, 0x47);

        public static readonly Color PointerLine = Rgb(0xB3, 0x9D, 0xDB);
        public static readonly Color PointerDot = Rgb(0x7E, 0x57, 0xC2);
        public static readonly Color MarkerDiamond = Rgb(0xFF, 0x98, 0x00);
        public static readonly Color MarkerInk = Rgb(0xE6, 0x51, 0x00);
        public static readonly Color Playhead = Rgb(0xFF, 0x45, 0x3A);
    }

    private static SolidColorBrush Brush(byte r, byte g, byte b, byte a = 255) =>
        new(Color.FromArgb(a, r, g, b));

    private static SolidColorBrush Brush(Color color) => new(color);

    private static SolidColorBrush Brush(Color color, byte alpha) =>
        new(Color.FromArgb(alpha, color.R, color.G, color.B));

    private static string FormatTick(double time, double step) =>
        step < 1 ? $"{time:0.0}s" : FormatDuration(time);

    private static string FormatDuration(double seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Max(seconds, 0));
        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes:00}:{value.Seconds:00}";
    }

    private static string FormatClipDuration(double seconds)
    {
        if (seconds < 10)
        {
            return $"{seconds:0.0}s";
        }

        return FormatDuration(seconds);
    }

    private static string FormatSourceTime(double seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Max(seconds, 0));
        string tenths = (value.Milliseconds / 100).ToString();
        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}.{tenths}"
            : $"{value.Minutes:00}:{value.Seconds:00}.{tenths}";
    }

    private enum DragMode
    {
        None,
        Scrub,
        Trim,
        Reorder,
        ZoomCreate,
        ZoomMove,
        ZoomTrim,
    }
}
