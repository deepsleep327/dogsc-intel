using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DogSC.Capture.Editor;
using DogSC.Capture.Export;
using DogSC.Core.Editor;
using DogSC.Core.Export;
using DogSC.Core.Media;
using DogSC.Core.Project;
using DogSC.Core.Serialization;
using DogSC.Core.Styling;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;

namespace DogSC.App;

/// <summary>
/// 录制剪辑窗口：上方预览，下方多轨时间线。
/// 所有编辑都以 <see cref="SourceSequence"/> 快照提交，撤销栈与 project.json 共用同一状态。
/// </summary>
public sealed partial class EditorWindow : Window
{
    private static readonly double[] SpeedOptions = [1, 2, 4, 8, 16, 32, 100];

    private static readonly double[] ZoomScales = [1, 1.5, 2, 3, 4];

    private static readonly ZoomEasing[] EasingOptions =
    [
        ZoomEasing.Smooth,
        ZoomEasing.Spring,
        ZoomEasing.Quintic,
        ZoomEasing.Cubic,
        ZoomEasing.Quadratic,
        ZoomEasing.Linear,
        ZoomEasing.EaseIn,
        ZoomEasing.EaseOut,
    ];

    private const string ZoomClipboardFormat = "dogsc-zoom-clips-v1";

    private const double ZoomKeyframeTolerance = 0.12;

    private static readonly ExportQuality[] ExportQualities =
    [
        ExportQuality.Compact,
        ExportQuality.Standard,
        ExportQuality.High,
    ];

    private readonly string _sessionDirectory;
    private readonly DispatcherTimer _timer = new();
    private readonly DispatcherTimer _saveTimer = new();
    private readonly EditorHistory<EditorState> _history = new();

    private EditorProject? _project;
    private TimelineMap? _map;
    private List<TimelineMediaSlice> _systemAudioSlices = [];
    private List<TimelineMediaSlice> _microphoneSlices = [];
    private TimelineMediaSlice? _lastSystemSlice;
    private TimelineMediaSlice? _lastMicrophoneSlice;

    private MediaPlayer? _mediaPlayer;
    private MediaPlayer? _systemAudioPlayer;
    private MediaPlayer? _microphonePlayer;

    private Guid? _selectedSegmentId;
    private double _playhead;
    private bool _isPlaying;
    private bool _loaded;
    private bool _updatingControls;
    private bool _exporting;
    private bool _exportSettingsDialogOpen;
    private CancellationTokenSource? _exportCts;
    private IReadOnlyList<PointerEventRecord> _pointerEvents = [];
    private PointerTrack? _pointerTrack;
    private IReadOnlyList<ZoomClip> _zoomClips = [];
    private ZoomTrack? _zoomTrack;
    private Guid? _selectedZoomId;
    private double _videoWidth;
    private double _videoHeight;
    private double _previewZoomScale = 1;
    private double _previewZoomTranslateX;
    private double _previewZoomTranslateY;
    private double _videoRectLeft;
    private double _videoRectTop;
    private double _videoRectWidth;
    private double _videoRectHeight;

    public EditorWindow(string sessionDirectory)
    {
        InitializeComponent();
        _sessionDirectory = Path.GetFullPath(sessionDirectory);

        _timer.Interval = TimeSpan.FromMilliseconds(33);
        _timer.Tick += (_, _) => OnPlaybackTick();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(400);
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };

        SpeedBox.ItemsSource = SpeedOptions
            .Select(rate => $"{rate:0.##}×")
            .ToList();
        SpeedBox.SelectionChanged += SpeedSelectionChanged;
        ZoomBox.ItemsSource = ZoomScales
            .Select(scale => $"{scale:0.##}×")
            .ToList();
        ZoomBox.SelectionChanged += ZoomScaleSelectionChanged;
        EasingBox.ItemsSource = EasingOptions
            .Select(EasingLabel)
            .ToList();
        EasingBox.SelectionChanged += EasingSelectionChanged;

        Root.Loaded += OnRootLoaded;
        Closed += OnClosed;
        RegisterShortcuts();

        AppWindow.Title = "DogSC 编辑器";
        AppWindow.Resize(new SizeInt32(1180, 800));
        ApplyDarkTitleBar();
        CenterOnWorkArea();
    }

    private void ApplyDarkTitleBar()
    {
        try
        {
            if (!AppWindowTitleBar.IsCustomizationSupported())
            {
                return;
            }

            AppWindowTitleBar bar = AppWindow.TitleBar;
            Windows.UI.Color background = Windows.UI.Color.FromArgb(255, 26, 27, 32);
            Windows.UI.Color foreground = Windows.UI.Color.FromArgb(255, 245, 246, 250);
            Windows.UI.Color hover = Windows.UI.Color.FromArgb(255, 48, 50, 57);

            bar.BackgroundColor = background;
            bar.ForegroundColor = foreground;
            bar.InactiveBackgroundColor = background;
            bar.InactiveForegroundColor = Windows.UI.Color.FromArgb(255, 138, 143, 154);
            bar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            bar.ButtonForegroundColor = foreground;
            bar.ButtonHoverBackgroundColor = hover;
            bar.ButtonHoverForegroundColor = foreground;
            bar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(255, 64, 66, 74);
            bar.ButtonPressedForegroundColor = foreground;
            bar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, 100, 104, 114);
        }
        catch
        {
            // 系统不支持标题栏自定义时保持默认外观。
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        LoadProject();
    }

    private void LoadProject()
    {
        try
        {
            _project = SessionProjectStore.LoadOrCreate(_sessionDirectory);
            _map = TimelineMap.Create(
                _project.Timeline.SourceSequence,
                _project.SourceDuration);
            _zoomClips = _project.Timeline.ZoomClips;
            _history.Reset(new EditorState(
                _project.Timeline.SourceSequence,
                _zoomClips));
            _pointerEvents = PointerEventStore.Load(
                _sessionDirectory,
                _project.Media.PointerEvents);

            TitleText.Text = _project.Title;
            AppWindow.Title = $"DogSC 编辑器 · {_project.Title}";

            Timeline.SeekRequested += TimelineSeekRequested;
            Timeline.SelectionChanged += TimelineSelectionChanged;
            Timeline.TrimCommitted += TimelineTrimCommitted;
            Timeline.ReorderCommitted += TimelineReorderCommitted;
            Timeline.ZoomSelectionChanged += TimelineZoomSelectionChanged;
            Timeline.ZoomCreateRequested += TimelineZoomCreateRequested;
            Timeline.ZoomCommitRequested += TimelineZoomCommitRequested;

            RefreshTimeline();
            TryAutoFollowOnOpen();
            SetupMedia();
            ScheduleThumbnailRefresh();
            ScheduleWaveformLoad();
            SeekTo(0);
            UpdateControls();
            SetStatus("已打开录制 · 拖动片段两端裁切");
        }
        catch (Exception exception)
        {
            _ = ShowErrorAsync("无法打开录制", exception.Message, closeAfter: true);
        }
    }

    private void SetupMedia()
    {
        if (_project is null)
        {
            return;
        }

        try
        {
            _mediaPlayer = new MediaPlayer { AutoPlay = false };
            _mediaPlayer.MediaOpened += (_, _) =>
                DispatcherQueue.TryEnqueue(() =>
                {
                    PreviewHint.Visibility = Visibility.Collapsed;
                    UpdateTimeText();
                    UpdatePreviewZoom();
                });
            _mediaPlayer.MediaFailed += (_, args) =>
                DispatcherQueue.TryEnqueue(() =>
                {
                    PreviewHint.Text = $"预览加载失败：{args.ErrorMessage}";
                    PreviewHint.Visibility = Visibility.Visible;
                });
            _mediaPlayer.MediaEnded += (_, _) =>
                DispatcherQueue.TryEnqueue(FinishPlayback);

            Preview.SetMediaPlayer(_mediaPlayer);
            string videoPath = Path.Combine(
                _sessionDirectory,
                _project.Media.Screen.RelativePath);
            _mediaPlayer.Source = MediaSource.CreateFromUri(new Uri(videoPath));

            _systemAudioPlayer = CreateAudioPlayer(_project.Media.SystemAudio, 0.85);
            _microphonePlayer = CreateAudioPlayer(_project.Media.Microphone, 0.95);

            // 预览光标需要真实视频比例；在后台探测，避免阻塞窗口。
            _ = Task.Run(() =>
            {
                try
                {
                    (int width, int height) =
                        Mp4VideoFrameReader.ProbeDimensions(videoPath);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _videoWidth = width;
                        _videoHeight = height;
                        UpdatePreviewZoom();
                    });
                }
                catch
                {
                    // 探测失败时按 16:9 兜底。
                }
            });
        }
        catch (Exception exception)
        {
            PreviewHint.Text = $"预览初始化失败：{exception.Message}";
            PreviewHint.Visibility = Visibility.Visible;
        }
    }

    private MediaPlayer? CreateAudioPlayer(EditorMediaReference? reference, double volume)
    {
        if (reference is null)
        {
            return null;
        }

        string path = Path.Combine(_sessionDirectory, reference.RelativePath);
        if (!File.Exists(path))
        {
            return null;
        }

        var player = new MediaPlayer { Volume = volume, AutoPlay = false };
        try
        {
            player.CommandManager.IsEnabled = false;
        }
        catch
        {
            // 命令管理器不可用时不影响纯播放。
        }

        player.Source = MediaSource.CreateFromUri(new Uri(path));
        return player;
    }

    private void RefreshTimeline()
    {
        if (_project is null)
        {
            return;
        }

        _map = TimelineMap.Create(
            _project.Timeline.SourceSequence,
            _project.SourceDuration);
        _systemAudioSlices = CreateAudioSlices(_project.Media.SystemAudio);
        _microphoneSlices = CreateAudioSlices(_project.Media.Microphone);
        _pointerTrack = _pointerEvents.Count > 0
            ? PointerTrack.Create(_map, _pointerEvents)
            : null;
        _zoomTrack = ZoomTrack.Create(_zoomClips, _map.OutputDuration);
        _zoomClips = _zoomTrack.Clips;

        Timeline.SetData(
            _map,
            _systemAudioSlices,
            _microphoneSlices,
            _project.RecordingMarkers,
            _project.Media.SystemAudio is not null,
            _project.Media.Microphone is not null,
            _pointerTrack,
            _zoomClips,
            _selectedZoomId);
        Timeline.SetSelection(_selectedSegmentId);
        MarkerSummary.Text = $"标记 {_project.RecordingMarkers.Count}";
        UpdateTimeText();
        UpdatePreviewZoom();
        ScheduleThumbnailRefresh();
    }

    private List<TimelineMediaSlice> CreateAudioSlices(EditorMediaReference? reference)
    {
        if (reference is null || _map is null || _project is null)
        {
            return [];
        }

        return TimelineMediaPlan.Auxiliary(
                _map,
                reference.StartOffset,
                reference.Duration ?? _project.SourceDuration,
                reference.SourceStartTime,
                _project.SourceDuration)
            .ToList();
    }

    private bool ApplyEdit(Func<SourceSequence> edit, string successMessage)
    {
        if (_project is null || _map is null || _exporting)
        {
            return false;
        }

        if (_isPlaying)
        {
            PausePlayback();
        }

        try
        {
            SourceSequence next = edit();
            if (next.Equals(_project.Timeline.SourceSequence))
            {
                return false;
            }

            TimelineMap newMap = TimelineMap.Create(
                next,
                _project.SourceDuration);
            IReadOnlyList<ZoomClip> nextZooms = ZoomClipTransforms.Remap(
                _zoomClips,
                _map,
                newMap);
            _ = ZoomTrack.Create(nextZooms, newMap.OutputDuration);
            CommitEdit(next, nextZooms, recordHistory: true);
            SetStatus(successMessage);
            return true;
        }
        catch (TimelineEditingException exception)
        {
            SetStatus(exception.Message);
        }
        catch (TimelineMapException exception)
        {
            SetStatus(exception.Message);
        }
        catch (ZoomTrackException exception)
        {
            SetStatus(exception.Message);
        }
        catch (Exception exception)
        {
            SetStatus($"编辑失败：{exception.Message}");
        }

        return false;
    }

    private bool ApplyZoomEdit(
        Func<IReadOnlyList<ZoomClip>> edit,
        string successMessage,
        Guid? selectZoomId = null)
    {
        if (_project is null || _map is null || _exporting)
        {
            return false;
        }

        try
        {
            IReadOnlyList<ZoomClip> next = edit()
                .OrderBy(clip => clip.StartTime)
                .ToArray();
            _ = ZoomTrack.Create(next, _map.OutputDuration);
            if (ZoomClip.DeepEquals(next, _zoomClips))
            {
                return false;
            }

            if (_isPlaying)
            {
                PausePlayback();
            }

            if (selectZoomId is not null)
            {
                _selectedZoomId = selectZoomId;
                if (_selectedSegmentId is not null)
                {
                    _selectedSegmentId = null;
                    Timeline.SetSelection(null);
                }
            }

            CommitEdit(
                _project.Timeline.SourceSequence,
                next,
                recordHistory: true);
            SetStatus(successMessage);
            return true;
        }
        catch (ZoomTrackException exception)
        {
            SetStatus(exception.Message);
        }
        catch (Exception exception)
        {
            SetStatus($"缩放编辑失败：{exception.Message}");
        }

        return false;
    }

    private void CommitEdit(
        SourceSequence sequence,
        IReadOnlyList<ZoomClip> zoomClips,
        bool recordHistory)
    {
        if (_project is null)
        {
            return;
        }

        if (recordHistory)
        {
            _history.Record(new EditorState(sequence, zoomClips));
        }

        _project = _project.WithTimeline(sequence, zoomClips);
        _zoomClips = zoomClips;
        RefreshTimeline();

        if (_selectedSegmentId is { } selected && _map?.SegmentForId(selected) is null)
        {
            _selectedSegmentId = null;
            Timeline.SetSelection(null);
        }

        if (_selectedZoomId is { } selectedZoom
            && _zoomClips.All(clip => clip.Id != selectedZoom))
        {
            _selectedZoomId = null;
            Timeline.SetZoomSelection(null);
        }

        _playhead = Math.Clamp(_playhead, 0, _map?.OutputDuration ?? 0);
        Timeline.SetPlayhead(_playhead, follow: false);
        UpdateControls();
        ScheduleSave();
    }

    private void SplitAtPlayhead()
    {
        if (_project is null)
        {
            return;
        }

        Guid rightId = Guid.NewGuid();
        if (ApplyEdit(
                () => TimelineEditing.Split(
                    _project.Timeline.SourceSequence,
                    _playhead,
                    rightId,
                    _project.SourceDuration),
                "已在播放头拆分"))
        {
            _selectedSegmentId = rightId;
            Timeline.SetSelection(rightId);
            UpdateControls();
            SeekTo(_playhead);
        }
    }

    private void DeleteSelected()
    {
        if (_exporting)
        {
            return;
        }

        if (_selectedZoomId is { } zoomId)
        {
            if (ApplyZoomEdit(
                    () => _zoomClips
                        .Where(clip => clip.Id != zoomId)
                        .ToList(),
                    "已删除缩放片段"))
            {
                _selectedZoomId = null;
                Timeline.SetZoomSelection(null);
                UpdateControls();
                UpdatePreviewZoom();
            }

            return;
        }

        if (_selectedSegmentId is not { } segmentId || _project is null)
        {
            SetStatus("请先选择要删除的片段");
            return;
        }

        if (ApplyEdit(
                () => TimelineEditing.Remove(
                    _project.Timeline.SourceSequence,
                    segmentId,
                    _project.SourceDuration),
                "已删除片段"))
        {
            _selectedSegmentId = null;
            Timeline.SetSelection(null);
            UpdateControls();
            SeekTo(_playhead);
        }
    }

    private void TimelineTrimCommitted(Guid segmentId, bool leftEdge, double outputTime)
    {
        if (_project is null)
        {
            return;
        }

        ApplyEdit(
            () => leftEdge
                ? TimelineEditing.TrimLeft(
                    _project.Timeline.SourceSequence,
                    segmentId,
                    outputTime,
                    _project.SourceDuration)
                : TimelineEditing.TrimRight(
                    _project.Timeline.SourceSequence,
                    segmentId,
                    outputTime,
                    _project.SourceDuration),
            leftEdge ? "已裁切片段开头" : "已裁切片段结尾");
        SeekTo(_playhead);
    }

    private void SpeedSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_exporting
            || _updatingControls
            || _selectedSegmentId is not { } segmentId
            || _project is null)
        {
            return;
        }

        int index = SpeedBox.SelectedIndex;
        if (index < 0 || index >= SpeedOptions.Length)
        {
            return;
        }

        double rate = SpeedOptions[index];
        if (ApplyEdit(
                () => TimelineEditing.SetPlaybackRate(
                    _project.Timeline.SourceSequence,
                    segmentId,
                    rate,
                    _project.SourceDuration),
                $"已设为 {rate:0.##}×"))
        {
            SeekTo(_playhead);
        }
    }

    private void TimelineSelectionChanged(Guid? segmentId)
    {
        _selectedSegmentId = segmentId;
        if (segmentId is not null && _selectedZoomId is not null)
        {
            _selectedZoomId = null;
            Timeline.SetZoomSelection(null);
            UpdatePreviewZoom();
        }

        UpdateControls();
        if (segmentId is { } id && _map?.SegmentForId(id) is { } segment)
        {
            SetStatus(
                $"片段 {FormatClock(segment.OutputStart)} – {FormatClock(segment.OutputEnd)}"
                + $" · {segment.PlaybackRate:0.##}×");
        }
    }

    private void TimelineZoomSelectionChanged(Guid? zoomId)
    {
        _selectedZoomId = zoomId;
        if (zoomId is not null && _selectedSegmentId is not null)
        {
            _selectedSegmentId = null;
            Timeline.SetSelection(null);
        }

        UpdateControls();
        UpdatePreviewZoom();
        if (zoomId is { } id
            && _zoomClips.FirstOrDefault(clip => clip.Id == id) is { } clip)
        {
            SetStatus(
                $"缩放 {clip.Scale:0.##}× · {FormatClock(clip.StartTime)}"
                + $" – {FormatClock(clip.EndTime)} · 点击预览设置焦点");
        }
    }

    private void TimelineZoomCreateRequested(double start, double end)
    {
        if (_map is null)
        {
            return;
        }

        double total = _map.OutputDuration;
        if (total < ZoomClip.MinimumDuration)
        {
            SetStatus("时间线太短，无法添加缩放片段");
            return;
        }

        double clipDuration = Math.Clamp(
            end - start,
            ZoomClip.MinimumDuration,
            total);
        double clipStart = Math.Clamp(
            start,
            0,
            Math.Max(total - clipDuration, 0));
        NormalizedPoint focus = _pointerTrack?.Evaluate(clipStart)?.Location
            ?? new NormalizedPoint(0.5, 0.5);
        var clip = new ZoomClip(
            Guid.NewGuid(),
            clipStart,
            clipDuration,
            2,
            focus.X,
            focus.Y);

        ApplyZoomEdit(
            () => [.. _zoomClips, clip],
            "已添加缩放片段 · 点击预览设置焦点",
            clip.Id);
    }

    private void TimelineZoomCommitRequested(
        Guid zoomId,
        double start,
        double newDuration)
    {
        if (_map is null)
        {
            return;
        }

        ZoomClip? existing = _zoomClips.FirstOrDefault(clip => clip.Id == zoomId);
        if (existing is null)
        {
            return;
        }

        double total = _map.OutputDuration;
        double duration = Math.Clamp(
            newDuration,
            ZoomClip.MinimumDuration,
            total);
        double clampedStart = Math.Clamp(
            start,
            0,
            Math.Max(total - duration, 0));
        duration = Math.Clamp(duration, ZoomClip.MinimumDuration, total - clampedStart);
        double startDelta = clampedStart - existing.StartTime;
        bool isMove = Math.Abs(duration - existing.Duration) <= 1e-6;
        IReadOnlyList<ZoomKeyframe>? keyframes = existing.Keyframes;
        if (keyframes is { Count: > 0 })
        {
            var adjusted = new List<ZoomKeyframe>(keyframes.Count);
            foreach (ZoomKeyframe keyframe in keyframes)
            {
                double local = isMove
                    ? keyframe.Time
                    : keyframe.Time - startDelta;
                if (local < -1e-6 || local > duration + 1e-6)
                {
                    continue;
                }

                adjusted.Add(keyframe with
                {
                    Time = Math.Clamp(local, 0, duration),
                });
            }

            keyframes = adjusted.Count > 0
                ? SortKeyframes(adjusted)
                : null;
        }

        ZoomClip updated = existing with
        {
            StartTime = clampedStart,
            Duration = duration,
            Keyframes = keyframes,
        };

        ApplyZoomEdit(
            () => _zoomClips
                .Select(clip => clip.Id == zoomId ? updated : clip)
                .ToList(),
            "已调整缩放片段",
            zoomId);
    }

    private void AddZoomAtPlayhead()
    {
        if (_map is null)
        {
            return;
        }

        double total = _map.OutputDuration;
        double start = Math.Min(_playhead, Math.Max(total - 2, 0));
        double duration = Math.Min(2, total - start);
        if (duration < ZoomClip.MinimumDuration)
        {
            duration = Math.Min(ZoomClip.MinimumDuration, total);
            start = Math.Max(0, total - duration);
        }

        TimelineZoomCreateRequested(start, start + duration);
    }

    private void ZoomScaleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_exporting
            || _updatingControls
            || _selectedZoomId is null)
        {
            return;
        }

        int index = ZoomBox.SelectedIndex;
        if (index < 0 || index >= ZoomScales.Length)
        {
            return;
        }

        ApplyScaleToSelectedZoom(ZoomScales[index]);
    }

    private void EasingSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_exporting || _updatingControls)
        {
            return;
        }

        ZoomClip? clip = SelectedZoomClip;
        int index = EasingBox.SelectedIndex;
        if (clip is null || index < 0 || index >= EasingOptions.Length)
        {
            return;
        }

        ZoomEasing easing = EasingOptions[index];
        if (clip.Easing == easing)
        {
            return;
        }

        UpdateSelectedZoomClip(
            clip with { Easing = easing },
            $"缓动已设为 {EasingLabel(easing)}");
    }

    private void KeyframeClick(object sender, RoutedEventArgs e) =>
        ToggleKeyframeAtPlayhead();

    private ZoomClip? SelectedZoomClip =>
        _selectedZoomId is { } zoomId
            ? _zoomClips.FirstOrDefault(clip => clip.Id == zoomId)
            : null;

    private bool IsPlayheadInsideZoomClip(ZoomClip clip) =>
        _playhead >= clip.StartTime - TimelineMap.Epsilon
        && _playhead <= clip.EndTime + TimelineMap.Epsilon;

    private double LocalZoomTime(ZoomClip clip) =>
        Math.Clamp(_playhead - clip.StartTime, 0, clip.Duration);

    private static int NearestKeyframeIndex(ZoomClip clip, double localTime)
    {
        if (clip.Keyframes is not { Count: > 0 } keyframes)
        {
            return -1;
        }

        int best = -1;
        double bestDistance = ZoomKeyframeTolerance;
        for (int index = 0; index < keyframes.Count; index++)
        {
            double distance = Math.Abs(keyframes[index].Time - localTime);
            if (distance <= bestDistance)
            {
                best = index;
                bestDistance = distance;
            }
        }

        return best;
    }

    private void UpdateSelectedZoomClip(ZoomClip updated, string status)
    {
        ApplyZoomEdit(
            () => _zoomClips
                .Select(clip => clip.Id == updated.Id ? updated : clip)
                .ToList(),
            status,
            updated.Id);
    }

    private void ApplyScaleToSelectedZoom(double scale)
    {
        ZoomClip? clip = SelectedZoomClip;
        if (clip is null)
        {
            return;
        }

        double clamped = Math.Clamp(
            scale,
            ZoomClip.MinimumScale,
            ZoomClip.MaximumScale);

        if (!clip.HasKeyframes)
        {
            if (Math.Abs(clip.Scale - clamped) < 0.001)
            {
                return;
            }

            UpdateSelectedZoomClip(
                clip with { Scale = clamped },
                $"缩放已设为 {clamped:0.##}×");
            return;
        }

        if (!IsPlayheadInsideZoomClip(clip))
        {
            SetStatus("请先把播放头移入缩放片段");
            return;
        }

        double local = LocalZoomTime(clip);
        int index = NearestKeyframeIndex(clip, local);
        ZoomState evaluated = ZoomTrack.EvaluateClip(clip, _playhead);
        List<ZoomKeyframe> keyframes = [.. clip.Keyframes!];
        if (index >= 0)
        {
            keyframes[index] = keyframes[index] with { Scale = clamped };
        }
        else
        {
            keyframes.Add(new ZoomKeyframe(
                local,
                clamped,
                evaluated.Focus.X,
                evaluated.Focus.Y));
        }

        UpdateSelectedZoomClip(
            clip with { Keyframes = SortKeyframes(keyframes) },
            $"关键帧倍率 {clamped:0.##}×");
    }

    private void ApplyFocusToSelectedZoom(double focusX, double focusY)
    {
        ZoomClip? clip = SelectedZoomClip;
        if (clip is null)
        {
            return;
        }

        if (!clip.HasKeyframes)
        {
            UpdateSelectedZoomClip(
                clip with { FocusX = focusX, FocusY = focusY },
                $"缩放焦点已设为 {focusX * 100:F0}% · {focusY * 100:F0}%");
            return;
        }

        if (!IsPlayheadInsideZoomClip(clip))
        {
            SetStatus("请先把播放头移入缩放片段");
            return;
        }

        double local = LocalZoomTime(clip);
        int index = NearestKeyframeIndex(clip, local);
        ZoomState evaluated = ZoomTrack.EvaluateClip(clip, _playhead);
        List<ZoomKeyframe> keyframes = [.. clip.Keyframes!];
        if (index >= 0)
        {
            keyframes[index] = keyframes[index] with
            {
                FocusX = focusX,
                FocusY = focusY,
            };
        }
        else
        {
            keyframes.Add(new ZoomKeyframe(
                local,
                evaluated.Scale,
                focusX,
                focusY));
        }

        UpdateSelectedZoomClip(
            clip with { Keyframes = SortKeyframes(keyframes) },
            $"关键帧焦点已设为 {focusX * 100:F0}% · {focusY * 100:F0}%");
    }

    private void ToggleKeyframeAtPlayhead()
    {
        ZoomClip? clip = SelectedZoomClip;
        if (clip is null)
        {
            return;
        }

        if (!IsPlayheadInsideZoomClip(clip))
        {
            SetStatus("请先把播放头移入缩放片段");
            return;
        }

        if (!clip.HasKeyframes)
        {
            double half = clip.Duration / 2;
            List<ZoomKeyframe> envelope =
            [
                new ZoomKeyframe(0, 1, clip.FocusX, clip.FocusY),
                new ZoomKeyframe(half, clip.Scale, clip.FocusX, clip.FocusY),
                new ZoomKeyframe(clip.Duration, 1, clip.FocusX, clip.FocusY),
            ];
            UpdateSelectedZoomClip(
                clip with { Keyframes = SortKeyframes(envelope) },
                "已转为关键帧，可移动播放头继续添加");
            return;
        }

        double local = LocalZoomTime(clip);
        int index = NearestKeyframeIndex(clip, local);
        List<ZoomKeyframe> keyframes = [.. clip.Keyframes!];
        if (index >= 0)
        {
            keyframes.RemoveAt(index);
            UpdateSelectedZoomClip(
                clip with
                {
                    Keyframes = keyframes.Count > 0
                        ? SortKeyframes(keyframes)
                        : null,
                },
                "已删除关键帧");
            return;
        }

        ZoomState evaluated = ZoomTrack.EvaluateClip(clip, _playhead);
        keyframes.Add(new ZoomKeyframe(
            local,
            evaluated.Scale,
            evaluated.Focus.X,
            evaluated.Focus.Y));
        UpdateSelectedZoomClip(
            clip with { Keyframes = SortKeyframes(keyframes) },
            $"已在 {FormatClock(_playhead)} 添加关键帧");
    }

    private static IReadOnlyList<ZoomKeyframe> SortKeyframes(
        List<ZoomKeyframe> keyframes)
    {
        keyframes.Sort((left, right) => left.Time.CompareTo(right.Time));
        return keyframes;
    }

    private static string EasingLabel(ZoomEasing easing) => easing switch
    {
        ZoomEasing.Linear => "线性",
        ZoomEasing.Quadratic => "二次",
        ZoomEasing.Cubic => "三次",
        ZoomEasing.Quintic => "五次",
        ZoomEasing.Spring => "弹簧",
        ZoomEasing.EaseIn => "缓入",
        ZoomEasing.EaseOut => "缓出",
        _ => "平滑",
    };

    private void AddZoomClick(object sender, RoutedEventArgs e) =>
        AddZoomAtPlayhead();

    private void FramePreviousClick(object sender, RoutedEventArgs e) => StepFrame(-1);

    private void FrameNextClick(object sender, RoutedEventArgs e) => StepFrame(1);

    /// <summary>按 1/30 秒步进播放头（对齐预览帧粒度），步进时暂停。</summary>
    private void StepFrame(int direction)
    {
        if (_map is null || _exporting)
        {
            return;
        }

        if (_isPlaying)
        {
            PausePlayback();
        }

        SeekTo(Math.Clamp(_playhead + direction / 30.0, 0, _map.OutputDuration));
    }

    private void TimelineSeekRequested(double outputTime)
    {
        if (_exporting)
        {
            return;
        }

        if (_isPlaying)
        {
            PausePlayback();
        }

        SeekTo(outputTime);
    }

    private void SeekTo(double outputTime)
    {
        if (_map is null)
        {
            return;
        }

        _playhead = Math.Clamp(
            double.IsFinite(outputTime) ? outputTime : 0,
            0,
            _map.OutputDuration);
        Timeline.SetPlayhead(_playhead, follow: false);
        UpdateTimeText();

        if (_mediaPlayer is not null)
        {
            try
            {
                if (_map.SegmentAtOutputTime(_playhead) is { } segment)
                {
                    _mediaPlayer.PlaybackSession.Position =
                        TimeSpan.FromSeconds(segment.SourceTimeAt(_playhead));
                    _mediaPlayer.PlaybackSession.PlaybackRate =
                        PreviewRate(segment.PlaybackRate);
                }
                else if (_map.Segments.Count > 0)
                {
                    ResolvedRecordingSegment last = _map.Segments[^1];
                    _mediaPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(
                        Math.Max(last.SourceEnd - 0.05, last.SourceStart));
                }
            }
            catch
            {
                // 媒体尚未打开时忽略定位失败，播放时会再次同步。
            }
        }

        SyncAudio(_playhead, force: true);
        UpdateControls();
        UpdatePreviewZoom();
    }

    private void TogglePlayback()
    {
        if (_exporting)
        {
            return;
        }

        if (_isPlaying)
        {
            PausePlayback();
            return;
        }

        if (_mediaPlayer is null || _map is null || _map.Segments.Count == 0)
        {
            return;
        }

        if (_playhead >= _map.OutputDuration - 0.02
            || _map.SegmentAtOutputTime(_playhead) is null)
        {
            SeekTo(0);
        }

        if (_map.SegmentAtOutputTime(_playhead) is not { } segment)
        {
            return;
        }

        try
        {
            _mediaPlayer.PlaybackSession.Position =
                TimeSpan.FromSeconds(segment.SourceTimeAt(_playhead));
            _mediaPlayer.PlaybackSession.PlaybackRate =
                PreviewRate(segment.PlaybackRate);
            _mediaPlayer.Play();
        }
        catch
        {
            SetStatus("预览暂时无法播放，请稍后重试");
            return;
        }

        _isPlaying = true;
        PlayIcon.Glyph = "\uE769";
        SyncAudio(_playhead, force: true);
        _timer.Start();
    }

    private void PausePlayback()
    {
        _isPlaying = false;
        _timer.Stop();
        PlayIcon.Glyph = "\uE768";
        try { _mediaPlayer?.Pause(); } catch { }
        try { _systemAudioPlayer?.Pause(); } catch { }
        try { _microphonePlayer?.Pause(); } catch { }
    }

    private void FinishPlayback()
    {
        _isPlaying = false;
        _timer.Stop();
        PlayIcon.Glyph = "\uE768";
        try { _mediaPlayer?.Pause(); } catch { }
        try { _systemAudioPlayer?.Pause(); } catch { }
        try { _microphonePlayer?.Pause(); } catch { }

        if (_map is not null)
        {
            _playhead = _map.OutputDuration;
            Timeline.SetPlayhead(_playhead, follow: true);
            UpdateTimeText();
            UpdatePreviewZoom();
        }
    }

    private void OnPlaybackTick()
    {
        if (!_isPlaying || _mediaPlayer is null || _map is null)
        {
            return;
        }

        double position = _mediaPlayer.PlaybackSession.Position.TotalSeconds;
        ResolvedRecordingSegment? current = SegmentAtSourcePosition(position);
        if (current is null)
        {
            ResolvedRecordingSegment? next = NextSegmentAfter(position);
            if (next is null)
            {
                FinishPlayback();
                return;
            }

            JumpToSegment(next.Value);
            return;
        }

        ResolvedRecordingSegment segment = current.Value;
        if (position >= segment.SourceEnd - 0.02)
        {
            ResolvedRecordingSegment? next = NextSegmentAfter(position);
            if (next is not null)
            {
                JumpToSegment(next.Value);
            }
            else
            {
                FinishPlayback();
            }

            return;
        }

        _playhead = Math.Clamp(
            segment.OutputStart
                + Math.Max(position - segment.SourceStart, 0) / segment.PlaybackRate,
            0,
            _map.OutputDuration);
        Timeline.SetPlayhead(_playhead, follow: true);
        UpdateTimeText();
        UpdatePreviewZoom();
        SyncAudio(_playhead, force: false);
    }

    private void JumpToSegment(ResolvedRecordingSegment segment)
    {
        if (_mediaPlayer is null)
        {
            return;
        }

        try
        {
            _mediaPlayer.PlaybackSession.Position =
                TimeSpan.FromSeconds(segment.SourceStart);
            _mediaPlayer.PlaybackSession.PlaybackRate =
                PreviewRate(segment.PlaybackRate);
        }
        catch
        {
            FinishPlayback();
        }
    }

    private ResolvedRecordingSegment? SegmentAtSourcePosition(double position)
    {
        if (_map is null)
        {
            return null;
        }

        foreach (ResolvedRecordingSegment segment in _map.Segments)
        {
            if (position >= segment.SourceStart - 0.001
                && position < segment.SourceEnd)
            {
                return segment;
            }
        }

        return null;
    }

    private ResolvedRecordingSegment? NextSegmentAfter(double sourcePosition)
    {
        if (_map is null)
        {
            return null;
        }

        ResolvedRecordingSegment? best = null;
        foreach (ResolvedRecordingSegment segment in _map.Segments)
        {
            if (segment.SourceStart <= sourcePosition)
            {
                continue;
            }

            if (best is null || segment.SourceStart < best.Value.SourceStart)
            {
                best = segment;
            }
        }

        return best;
    }

    private static double PreviewRate(double rate) => Math.Clamp(rate, 0.25, 16);

    private void SyncAudio(double outputTime, bool force)
    {
        _lastSystemSlice = SyncAudioTrack(
            _systemAudioPlayer,
            _systemAudioSlices,
            outputTime,
            force,
            _lastSystemSlice);
        _lastMicrophoneSlice = SyncAudioTrack(
            _microphonePlayer,
            _microphoneSlices,
            outputTime,
            force,
            _lastMicrophoneSlice);
    }

    private TimelineMediaSlice? SyncAudioTrack(
        MediaPlayer? player,
        IReadOnlyList<TimelineMediaSlice> slices,
        double outputTime,
        bool force,
        TimelineMediaSlice? last)
    {
        if (player is null)
        {
            return null;
        }

        TimelineMediaSlice? slice = TimelineMediaPlan.SliceAt(slices, outputTime);
        if (slice is null)
        {
            try { player.Pause(); } catch { }
            return null;
        }

        MediaPlaybackSession session = player.PlaybackSession;
        double desired = slice.Value.SourceTimeAt(outputTime) ?? slice.Value.SourceStart;
        bool crossedCut = last?.SegmentId != slice.Value.SegmentId;
        double drift = Math.Abs(session.Position.TotalSeconds - desired);
        if (force || crossedCut || drift > 0.35)
        {
            try
            {
                session.Position = TimeSpan.FromSeconds(desired);
            }
            catch
            {
                // 音频尚未打开时忽略定位。
            }
        }

        try
        {
            session.PlaybackRate = Math.Clamp(slice.Value.SourceTimeScale, 0.5, 4);
        }
        catch
        {
            // 某些 WAV 不支持变速，保持原速即可。
        }

        if (_isPlaying)
        {
            try
            {
                if (session.PlaybackState != MediaPlaybackState.Playing)
                {
                    player.Play();
                }
            }
            catch
            {
                // 播放失败不阻塞视频。
            }
        }
        else
        {
            try { player.Pause(); } catch { }
        }

        return slice;
    }

    private void RegisterShortcuts()
    {
        AddAccelerator(VirtualKey.Z, VirtualKeyModifiers.Control, Undo);
        AddAccelerator(
            VirtualKey.Z,
            VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            Redo);
        AddAccelerator(VirtualKey.Y, VirtualKeyModifiers.Control, Redo);
        AddAccelerator(VirtualKey.B, VirtualKeyModifiers.Control, SplitAtPlayhead);
        AddAccelerator(VirtualKey.S, VirtualKeyModifiers.Control, SaveNow);
        AddAccelerator(VirtualKey.Space, VirtualKeyModifiers.None, TogglePlayback);
        AddAccelerator(VirtualKey.Delete, VirtualKeyModifiers.None, DeleteSelected);
        AddAccelerator(VirtualKey.C, VirtualKeyModifiers.Control, CopySelectedZoom);
        AddAccelerator(
            VirtualKey.V,
            VirtualKeyModifiers.Control,
            () => PasteZoomClips(propertiesOnly: false));
        AddAccelerator(
            VirtualKey.V,
            VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            () => PasteZoomClips(propertiesOnly: true));
        AddAccelerator(VirtualKey.Left, VirtualKeyModifiers.None, () => StepFrames(-1));
        AddAccelerator(VirtualKey.Right, VirtualKeyModifiers.None, () => StepFrames(1));
        AddAccelerator(
            VirtualKey.Left,
            VirtualKeyModifiers.Shift,
            () => StepFrames(-5));
        AddAccelerator(
            VirtualKey.Right,
            VirtualKeyModifiers.Shift,
            () => StepFrames(5));
    }

    private void AddAccelerator(
        VirtualKey key,
        VirtualKeyModifiers modifiers,
        Action action)
    {
        var accelerator = new KeyboardAccelerator
        {
            Key = key,
            Modifiers = modifiers,
        };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            // ContentDialog 不拦截全局加速器：模态框打开期间短路所有编辑命令，
            // 避免在对话框背后偷偷改写工程。
            if (_modalDialogs > 0 || _exporting)
            {
                return;
            }

            action();
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private int _modalDialogs;

    /// <summary>带计数守卫的模态对话框展示；打开期间屏蔽全局快捷键。</summary>
    private async Task<ContentDialogResult> ShowDialogGuardedAsync(ContentDialog dialog)
    {
        _modalDialogs++;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _modalDialogs--;
        }
    }

    private void Undo()
    {
        if (_exporting || !_history.CanUndo)
        {
            return;
        }

        if (_isPlaying)
        {
            PausePlayback();
        }

        EditorState state = _history.Undo();
        CommitEdit(state.Sequence, state.ZoomClips, recordHistory: false);
        SetStatus("已撤销");
        SeekTo(_playhead);
    }

    private void Redo()
    {
        if (_exporting || !_history.CanRedo)
        {
            return;
        }

        if (_isPlaying)
        {
            PausePlayback();
        }

        EditorState state = _history.Redo();
        CommitEdit(state.Sequence, state.ZoomClips, recordHistory: false);
        SetStatus("已重做");
        SeekTo(_playhead);
    }

    private void UpdateControls()
    {
        _updatingControls = true;
        try
        {
            UndoButton.IsEnabled = !_exporting && _history.CanUndo;
            RedoButton.IsEnabled = !_exporting && _history.CanRedo;
            ExportButton.IsEnabled = !_exporting && _project is not null;

            bool hasSelection = _selectedSegmentId is not null;
            ZoomClip? zoomClip = SelectedZoomClip;
            bool hasZoomSelection = zoomClip is not null;
            DeleteButton.IsEnabled = !_exporting
                && (hasZoomSelection
                    || (hasSelection
                        && _map is not null
                        && _map.Segments.Count > 1));
            SpeedBox.IsEnabled = !_exporting && hasSelection;
            AddZoomButton.IsEnabled = !_exporting && _map is not null;
            ZoomBox.IsEnabled = !_exporting && hasZoomSelection;
            EasingBox.IsEnabled = !_exporting && hasZoomSelection;

            bool playheadInZoom = zoomClip is not null
                && IsPlayheadInsideZoomClip(zoomClip);
            KeyframeButton.IsEnabled = !_exporting && playheadInZoom;
            KeyframeButton.Content = zoomClip is not null
                && zoomClip.HasKeyframes
                && NearestKeyframeIndex(
                    zoomClip,
                    LocalZoomTime(zoomClip)) >= 0
                ? "删关键帧"
                : "加关键帧";

            bool canSplit = false;
            if (_map?.SegmentAtOutputTime(_playhead) is { } segment)
            {
                canSplit = _playhead > segment.OutputStart + TimelineMap.Epsilon
                    && _playhead < segment.OutputEnd - TimelineMap.Epsilon;
            }

            SplitButton.IsEnabled = !_exporting && canSplit;

            if (_selectedSegmentId is { } selected
                && _map?.SegmentForId(selected) is { } resolved)
            {
                int index = Array.FindIndex(
                    SpeedOptions,
                    rate => Math.Abs(rate - resolved.PlaybackRate) <= 0.001);
                SpeedBox.SelectedIndex = index;
            }
            else
            {
                SpeedBox.SelectedIndex = -1;
            }

            if (zoomClip is not null)
            {
                EasingBox.SelectedIndex = Array.IndexOf(
                    EasingOptions,
                    zoomClip.Easing);

                double displayScale;
                if (zoomClip.HasKeyframes)
                {
                    int keyframeIndex = NearestKeyframeIndex(
                        zoomClip,
                        LocalZoomTime(zoomClip));
                    displayScale = keyframeIndex >= 0
                        ? zoomClip.Keyframes![keyframeIndex].Scale
                        : ZoomTrack.EvaluateClip(zoomClip, _playhead).Scale;
                }
                else
                {
                    displayScale = zoomClip.Scale;
                }

                ZoomBox.SelectedIndex = Array.FindIndex(
                    ZoomScales,
                    scale => Math.Abs(scale - displayScale) <= 0.001);
            }
            else
            {
                ZoomBox.SelectedIndex = -1;
                EasingBox.SelectedIndex = -1;
            }

            UpdateTimeText();
        }
        finally
        {
            _updatingControls = false;
        }
    }

    private void UpdateTimeText()
    {
        TimeText.Text =
            $"{FormatClock(_playhead)} / {FormatClock(_map?.OutputDuration ?? 0)}";
    }

    private void UpdatePreviewZoom()
    {
        double viewWidth = Preview.ActualWidth;
        double viewHeight = Preview.ActualHeight;
        if (viewWidth <= 0 || viewHeight <= 0)
        {
            PreviewCursor.Visibility = Visibility.Collapsed;
            PreviewClick.Visibility = Visibility.Collapsed;
            PreviewFocus.Visibility = Visibility.Collapsed;
            return;
        }

        double videoWidth = _videoWidth > 0 ? _videoWidth : 16;
        double videoHeight = _videoHeight > 0 ? _videoHeight : 9;
        double fit = Math.Min(viewWidth / videoWidth, viewHeight / videoHeight);
        double drawWidth = videoWidth * fit;
        double drawHeight = videoHeight * fit;
        _videoRectLeft = (viewWidth - drawWidth) / 2;
        _videoRectTop = (viewHeight - drawHeight) / 2;
        _videoRectWidth = drawWidth;
        _videoRectHeight = drawHeight;

        var clip = new Rect(
            _videoRectLeft,
            _videoRectTop,
            _videoRectWidth,
            _videoRectHeight);
        if (PreviewSurface.Clip is not RectangleGeometry geometry
            || geometry.Rect != clip)
        {
            PreviewSurface.Clip = new RectangleGeometry { Rect = clip };
        }

        ZoomState zoom = _zoomTrack?.Evaluate(_playhead) ?? ZoomState.Identity;
        if (zoom.IsIdentity)
        {
            _previewZoomScale = 1;
            _previewZoomTranslateX = 0;
            _previewZoomTranslateY = 0;
        }
        else
        {
            ZoomCrop crop = ZoomCrop.For(zoom.Scale, zoom.Focus);
            _previewZoomScale = zoom.Scale;
            _previewZoomTranslateX = _videoRectLeft
                - zoom.Scale * (_videoRectLeft + crop.Left * _videoRectWidth);
            _previewZoomTranslateY = _videoRectTop
                - zoom.Scale * (_videoRectTop + crop.Top * _videoRectHeight);
        }

        PreviewZoomTransform.ScaleX = _previewZoomScale;
        PreviewZoomTransform.ScaleY = _previewZoomScale;
        PreviewZoomTransform.TranslateX = _previewZoomTranslateX;
        PreviewZoomTransform.TranslateY = _previewZoomTranslateY;

        UpdateFocusMarker();
        UpdateCursorOverlay();
    }

    private void UpdateFocusMarker()
    {
        if (_selectedZoomId is not { } zoomId
            || _zoomClips.FirstOrDefault(clip => clip.Id == zoomId)
                is not { } clip
            || _videoRectWidth <= 0
            || _videoRectHeight <= 0)
        {
            PreviewFocus.Visibility = Visibility.Collapsed;
            return;
        }

        ZoomState clipState = ZoomTrack.EvaluateClip(clip, _playhead);
        double rawX = _videoRectLeft + clipState.Focus.X * _videoRectWidth;
        double rawY = _videoRectTop + clipState.Focus.Y * _videoRectHeight;
        double x = _previewZoomScale * rawX + _previewZoomTranslateX;
        double y = _previewZoomScale * rawY + _previewZoomTranslateY;
        Canvas.SetLeft(PreviewFocus, x - PreviewFocus.Width / 2);
        Canvas.SetTop(PreviewFocus, y - PreviewFocus.Height / 2);
        PreviewFocus.Visibility = Visibility.Visible;
    }

    private void UpdateCursorOverlay()
    {
        if (_pointerTrack?.Evaluate(_playhead) is not { } sample
            || _videoRectWidth <= 0
            || _videoRectHeight <= 0)
        {
            PreviewCursor.Visibility = Visibility.Collapsed;
            PreviewClick.Visibility = Visibility.Collapsed;
            return;
        }

        double rawX = _videoRectLeft + sample.Location.X * _videoRectWidth;
        double rawY = _videoRectTop + sample.Location.Y * _videoRectHeight;
        double x = _previewZoomScale * rawX + _previewZoomTranslateX;
        double y = _previewZoomScale * rawY + _previewZoomTranslateY;
        if (x < _videoRectLeft
            || x > _videoRectLeft + _videoRectWidth
            || y < _videoRectTop
            || y > _videoRectTop + _videoRectHeight)
        {
            PreviewCursor.Visibility = Visibility.Collapsed;
            PreviewClick.Visibility = Visibility.Collapsed;
            return;
        }

        double cursorWidth = Math.Clamp(
            _videoRectHeight * 0.028 * _previewZoomScale,
            12,
            48);
        PreviewCursor.Width = cursorWidth;
        PreviewCursor.Height = cursorWidth * 20 / 11.5;
        Canvas.SetLeft(PreviewCursor, x);
        Canvas.SetTop(PreviewCursor, y);
        PreviewCursor.Visibility = Visibility.Visible;

        if (sample.ClickLocation is { } click && sample.ClickProgress < 1)
        {
            double clickX = _videoRectLeft + click.X * _videoRectWidth;
            double clickY = _videoRectTop + click.Y * _videoRectHeight;
            double screenX = _previewZoomScale * clickX + _previewZoomTranslateX;
            double screenY = _previewZoomScale * clickY + _previewZoomTranslateY;
            double size = (8 + 26 * sample.ClickProgress)
                * (cursorWidth / 22.0);
            PreviewClick.Width = size;
            PreviewClick.Height = size;
            Canvas.SetLeft(PreviewClick, screenX - size / 2);
            Canvas.SetTop(PreviewClick, screenY - size / 2);
            PreviewClick.Opacity = 1 - sample.ClickProgress;
            PreviewClick.Visibility = Visibility.Visible;
        }
        else
        {
            PreviewClick.Visibility = Visibility.Collapsed;
        }
    }

    private void PreviewPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_selectedZoomId is not { } zoomId
            || _zoomClips.All(clip => clip.Id != zoomId)
            || _videoRectWidth <= 0
            || _videoRectHeight <= 0)
        {
            return;
        }

        Point position = e.GetCurrentPoint(PreviewSurface).Position;
        double rawX = (position.X - _previewZoomTranslateX) / _previewZoomScale;
        double rawY = (position.Y - _previewZoomTranslateY) / _previewZoomScale;
        double focusX = (rawX - _videoRectLeft) / _videoRectWidth;
        double focusY = (rawY - _videoRectTop) / _videoRectHeight;
        if (focusX is < 0 or > 1 || focusY is < 0 or > 1)
        {
            return;
        }

        ApplyFocusToSelectedZoom(focusX, focusY);
        e.Handled = true;
    }

    private void PreviewSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdatePreviewZoom();

    private void ScheduleSave()
    {
        SavedText.Text = "正在保存…";
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow()
    {
        if (_project is null)
        {
            return;
        }

        try
        {
            SessionProjectStore.Save(_sessionDirectory, _project);
            SavedText.Text = $"已保存 {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception exception)
        {
            SavedText.Text = "保存失败";
            SetStatus($"保存失败：{exception.Message}");
        }
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
    }

    private void CenterOnWorkArea()
    {
        DisplayArea area = DisplayArea.GetFromWindowId(
            AppWindow.Id,
            DisplayAreaFallback.Primary);
        RectInt32 work = area.WorkArea;
        int width = Math.Min(1180, work.Width);
        int height = Math.Min(800, work.Height);
        AppWindow.Move(new PointInt32(
            work.X + Math.Max((work.Width - width) / 2, 0),
            work.Y + Math.Max((work.Height - height) / 2, 0)));
    }

    private async Task ShowErrorAsync(string title, string message, bool closeAfter)
    {
        // 窗口可能在导出/加载的异步收尾前就已关闭，此时 XamlRoot 为 null。
        if (Root.XamlRoot is null)
        {
            if (closeAfter)
            {
                Close();
            }

            return;
        }

        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "知道了",
            RequestedTheme = ElementTheme.Dark,
            XamlRoot = Root.XamlRoot,
        };

        try { await ShowDialogGuardedAsync(dialog); } catch { }
        if (closeAfter)
        {
            Close();
        }
    }

    private void PlayClick(object sender, RoutedEventArgs e) => TogglePlayback();

    private void SplitClick(object sender, RoutedEventArgs e) => SplitAtPlayhead();

    private void DeleteClick(object sender, RoutedEventArgs e) => DeleteSelected();

    private void UndoClick(object sender, RoutedEventArgs e) => Undo();

    private void RedoClick(object sender, RoutedEventArgs e) => Redo();

    private void ZoomInClick(object sender, RoutedEventArgs e) => Timeline.ZoomIn();

    private void ZoomOutClick(object sender, RoutedEventArgs e) => Timeline.ZoomOut();

    // ---------- 自动跟随 ----------

    /// <summary>
    /// 打开工程时自动生成运镜包络（对齐 macOS 版 ProjectOpening 行为）：
    /// 只对「从未编辑过且没有任何缩放片段」的工程生效；生成结果作为初始
    /// 状态提交（不入撤销栈），删除全部包络后重新打开会再次生成。
    /// </summary>
    private void TryAutoFollowOnOpen()
    {
        if (_map is null
            || _project is null
            || _exporting
            || !_project.Timeline.SourceSequence.IsFullRecording
            || _project.Timeline.ZoomClips.Count > 0
            || _pointerEvents.Count == 0)
        {
            return;
        }

        // 按录制内容自动选规划方式：有点击走点击推近（macOS 版行为），
        // 只有移动走跟随光标；两者都没有就不生成。
        IReadOnlyList<ZoomClip> planned;
        string message;
        int clickCount = _pointerEvents.Count(item =>
            item.Kind is PointerEventKind.LeftClick or PointerEventKind.RightClick);
        if (clickCount > 0)
        {
            planned = AutoZoomPlanner.Plan(_map, _pointerEvents);
            message = "已按点击自动生成运镜包络 · 选中包络后点击预览可调焦点";
        }
        else if (_pointerEvents.Count(item => item.Kind == PointerEventKind.Move)
            >= AutoZoomPlanner.FollowMinimumMoves)
        {
            planned = AutoZoomPlanner.PlanFollow(_map, _pointerEvents);
            message = "已按光标活动自动生成跟随包络 · 选中包络后点击预览可调焦点";
        }
        else
        {
            return;
        }

        if (planned.Count == 0)
        {
            return;
        }

        CommitEdit(_project.Timeline.SourceSequence, planned, recordHistory: false);
        // 自动包络属于初始状态：同步撤销基线，避免第一次 Ctrl+Z 把它整体抹掉。
        _history.Reset(new EditorState(
            _project.Timeline.SourceSequence,
            _project.Timeline.ZoomClips));
        SetStatus(message);
    }

    private async void AutoFollowClick(object sender, RoutedEventArgs e)
    {
        if (_map is null || _project is null || _exporting)
        {
            return;
        }

        if (_pointerEvents.Count == 0)
        {
            SetStatus("这次录制没有指针事件，无法生成自动跟随");
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "生成自动跟随",
            Content = "跟随光标：镜头按移动轨迹平滑追焦，光标停住后回落。"
                + "按点击：只在点击处推近（macOS 版行为）。",
            PrimaryButtonText = "跟随光标",
            SecondaryButtonText = "按点击",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
        };
        ContentDialogResult choice;
        try
        {
            choice = await dialog.ShowAsync();
        }
        catch
        {
            return;
        }

        if (choice == ContentDialogResult.None)
        {
            return;
        }

        IReadOnlyList<ZoomClip> planned = choice == ContentDialogResult.Primary
            ? AutoZoomPlanner.PlanFollow(_map, _pointerEvents)
            : AutoZoomPlanner.Plan(_map, _pointerEvents);
        string successMessage = choice == ContentDialogResult.Primary
            ? "已按光标活动生成跟随包络 · 可继续手动微调"
            : "已按点击生成自动跟随包络 · 可继续手动微调";

        if (planned.Count == 0)
        {
            if (_zoomClips.Count == 0)
            {
                SetStatus("没有可用的指针活动来生成自动跟随");
                return;
            }

            if (ApplyZoomEdit(
                    () => planned,
                    "已清空缩放片段：没有可用的指针活动"))
            {
                _selectedZoomId = null;
                Timeline.SetZoomSelection(null);
                UpdatePreviewZoom();
            }

            return;
        }

        if (ApplyZoomEdit(() => planned, successMessage))
        {
            _selectedZoomId = null;
            Timeline.SetZoomSelection(null);
            UpdatePreviewZoom();
        }
        else
        {
            SetStatus("自动跟随结果与当前缩放片段一致");
        }
    }

    // ---------- 编辑器内标记增删 ----------

    private void AddMarkerClick(object sender, RoutedEventArgs e) => AddMarkerAtPlayhead();

    private void DeleteMarkerClick(object sender, RoutedEventArgs e) => DeleteMarkerAtPlayhead();

    private void AddMarkerAtPlayhead()
    {
        if (_project is null || _map is null || _exporting)
        {
            return;
        }

        // 播放头在时间线末端时 SourceTimeAt 返回 null；回退到最后一段的末尾，
        // 并往回收一点保证 OutputTimeForSourceTime 能映射回输出时间（否则标记永久不可见）。
        double sourceTime = _map.SourceTimeAt(_playhead)
            ?? Math.Max(_map.Segments[^1].SourceEnd - TimelineMap.Epsilon * 2, 0);
        int nextNumber = _project.RecordingMarkers.Count == 0
            ? 1
            : _project.RecordingMarkers.Max(marker => marker.Number) + 1;
        var marker = new RecordingMarker(Guid.NewGuid(), sourceTime, nextNumber);
        _project = _project.WithRecordingMarkers(
        [
            .. _project.RecordingMarkers,
            marker,
        ]);
        RefreshTimeline();
        UpdateControls();
        ScheduleSave();
        SetStatus($"已在 {FormatClock(_playhead)} 添加标记 {marker.Number}");
    }

    private void DeleteMarkerAtPlayhead()
    {
        if (_project is null || _map is null || _exporting)
        {
            return;
        }

        const double tolerance = 0.35;
        RecordingMarker? target = null;
        double bestDistance = tolerance;
        foreach (RecordingMarker marker in _project.RecordingMarkers)
        {
            if (_map.OutputTimeForSourceTime(marker.SourceTime) is not { } outputTime)
            {
                continue;
            }

            double distance = Math.Abs(outputTime - _playhead);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                target = marker;
            }
        }

        if (target is null)
        {
            SetStatus("播放头附近没有标记");
            return;
        }

        _project = _project.WithRecordingMarkers(
            _project.RecordingMarkers
                .Where(marker => marker.Id != target.Id)
                .ToList());
        RefreshTimeline();
        UpdateControls();
        ScheduleSave();
        SetStatus($"已删除标记 {target.Number}");
    }

    // ---------- 逐帧步进 ----------

    private void StepFrames(int count)
    {
        if (_map is null || _exporting || _project is null)
        {
            return;
        }

        if (_isPlaying)
        {
            PausePlayback();
        }

        int frameRate = Math.Max((int)_project.Capture.CaptureFrameRate, 1);
        SeekTo(_playhead + count / (double)frameRate);
    }

    // ---------- 缩放片段复制粘贴 ----------

    private void CopySelectedZoom()
    {
        ZoomClip? clip = SelectedZoomClip;
        if (clip is null)
        {
            SetStatus("请先选中要复制的缩放片段");
            return;
        }

        var payload = new ZoomClipboardPayload(
            ZoomClipboardFormat,
            [clip]);
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(JsonSerializer.Serialize(
                payload,
                ProjectJson.IndentedOptions));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            SetStatus($"已复制缩放片段 {clip.Scale:0.##}×（Ctrl+V 粘贴 · Ctrl+Shift+V 仅粘贴属性）");
        }
        catch (Exception exception)
        {
            SetStatus($"复制失败：{exception.Message}");
        }
    }

    private async void PasteZoomClips(bool propertiesOnly)
    {
        try
        {
            Windows.ApplicationModel.DataTransfer.DataPackageView view =
                Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!view.Contains(
                    Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                SetStatus("剪贴板里没有缩放片段");
                return;
            }

            string text = await view.GetTextAsync();
            ZoomClipboardPayload? payload = JsonSerializer.Deserialize<ZoomClipboardPayload>(
                text,
                ProjectJson.Options);
            if (payload?.Format != ZoomClipboardFormat
                || payload.Clips.Count == 0)
            {
                SetStatus("剪贴板里没有缩放片段");
                return;
            }

            ZoomClip source = payload.Clips[0];
            if (propertiesOnly)
            {
                ZoomClip? target = SelectedZoomClip;
                if (target is null)
                {
                    SetStatus("请先选中要粘贴属性的缩放片段");
                    return;
                }

                UpdateSelectedZoomClip(
                    target with
                    {
                        Scale = source.Scale,
                        Easing = source.Easing,
                        FocusX = source.FocusX,
                        FocusY = source.FocusY,
                    },
                    "已粘贴缩放属性");
                return;
            }

            if (_map is null)
            {
                return;
            }

            // 粘贴到播放头：整组片段按播放头对齐，保留相对时序；
            // 末端放不下的部分截断，短到无法成立的片段丢弃。
            double offset = _playhead - source.StartTime;
            double total = _map.OutputDuration;
            var pasted = new List<ZoomClip>();
            foreach (ZoomClip clip in payload.Clips)
            {
                double start = Math.Clamp(clip.StartTime + offset, 0, total);
                double duration = Math.Min(clip.Duration, total - start);
                if (duration <= 0.05)
                {
                    continue;
                }

                IReadOnlyList<ZoomKeyframe>? keyframes = clip.Keyframes;
                if (keyframes is { Count: > 0 })
                {
                    keyframes = keyframes
                        .Where(keyframe => keyframe.Time <= duration)
                        .ToList();
                }

                pasted.Add(clip with
                {
                    Id = Guid.NewGuid(),
                    StartTime = start,
                    Duration = duration,
                    Keyframes = keyframes,
                });
            }

            if (pasted.Count == 0)
            {
                SetStatus("播放头之后放不下粘贴的缩放片段");
                return;
            }

            ApplyZoomEdit(
                () => [.. _zoomClips, .. pasted],
                "已粘贴缩放片段",
                pasted[0].Id);
        }
        catch (Exception exception)
        {
            SetStatus($"粘贴失败：{exception.Message}");
        }
    }

    private sealed record ZoomClipboardPayload(
        string Format,
        IReadOnlyList<ZoomClip> Clips);

    // ---------- 画面外观设置 ----------

    private Action? _propertiesApply;

    private void ShowPropertiesPanel(string title, UIElement content, Action apply)
    {
        PropertiesTitle.Text = title;
        PropertiesHost.Content = content;
        _propertiesApply = apply;
        PropertiesPanel.Visibility = Visibility.Visible;
    }

    private void PropertiesCloseClick(object sender, RoutedEventArgs e)
    {
        PropertiesPanel.Visibility = Visibility.Collapsed;
        _propertiesApply = null;
    }

    private void PropertiesApplyClick(object sender, RoutedEventArgs e)
    {
        _propertiesApply?.Invoke();
    }

    private void CanvasSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_exporting || _project is null)
        {
            return;
        }

        CanvasAppearance current = _project.Canvas;
        List<CanvasAspectRatio> ratios = [.. CanvasAspectRatioValues.All];
        var ratioBox = new ComboBox
        {
            ItemsSource = ratios.Select(item => item.ToRawValue()).ToList(),
            SelectedIndex = Math.Max(ratios.IndexOf(current.Ratio), 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var customRatioBox = new TextBox
        {
            Header = "自定义比例（宽/高，0.1–10）",
            Text = current.CustomRatio?.ToString("0.##") ?? "",
            PlaceholderText = "如 1.85",
            IsEnabled = current.Ratio == CanvasAspectRatio.Custom,
        };
        var paddingSlider = CreateSlider(
            "留白边距（% 画布短边）",
            current.PaddingFraction * 100,
            0,
            40,
            1);
        var backgroundBox = new TextBox
        {
            Header = "背景颜色（#RRGGBB）",
            Text = current.Background.HexString,
        };
        var cornerSlider = CreateSlider(
            "内容圆角（% 画布短边）",
            current.CornerRadiusFraction * 100,
            0,
            12,
            0.5);
        var borderSlider = CreateSlider(
            "描边宽度（% 画布短边）",
            current.BorderWidthFraction * 100,
            0,
            3,
            0.5);
        var borderColorBox = new TextBox
        {
            Header = "描边颜色（#RRGGBB）",
            Text = current.BorderColor.HexString,
        };
        var shadowSlider = CreateSlider(
            "阴影强度（%）",
            current.ShadowStrength * 100,
            0,
            100,
            1);
        var mockupToggle = new ToggleSwitch
        {
            Header = "窗口拟物外框",
            OnContent = "开",
            OffContent = "关",
            IsOn = current.Mockup == CanvasMockupKind.Window,
        };
        var blurSlider = CreateSlider(
            "壁纸模糊（%）",
            current.BackgroundBlur * 100,
            0,
            100,
            1);

        // 背景 tab：预览卡 + 素材类型（壁纸/纯色）+ 壁纸候选 + 模糊
        var canvasPreview = new Image
        {
            Height = 150,
            Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
            IsHitTestVisible = false,
        };
        var canvasPreviewBorder = new Border
        {
            Child = canvasPreview,
            CornerRadius = new CornerRadius(8),
            BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Windows.UI.Color.FromArgb(0xFF, 0xE4, 0xE7, 0xEB)),
            BorderThickness = new Thickness(1),
            Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry
            {
                Rect = new Windows.Foundation.Rect(0, 0, 320, 150),
            },
        };
        var wallpaperStack = new StackPanel { Spacing = 8 };
        var solidStack = new StackPanel { Spacing = 8 };
        solidStack.Children.Add(backgroundBox);

        bool useImage = current.BackgroundKind == CanvasBackgroundKind.Image;
        string imagePath = current.BackgroundImagePath ?? "";
        var tabHosts = new Dictionary<string, StackPanel>();
        StackPanel backgroundTab = new() { Spacing = 10 };
        StackPanel layoutTab = new() { Spacing = 10 };
        StackPanel mockupTab = new() { Spacing = 10 };
        tabHosts["背景"] = backgroundTab;
        tabHosts["布局"] = layoutTab;
        tabHosts["样机"] = mockupTab;

        void SetKind(bool image)
        {
            useImage = image;
            wallpaperStack.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
            solidStack.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
        }

        var kindWallpaperButton = new Button
        {
            Content = "壁纸",
            Style = (Style)Application.Current.Resources["EditorPrimaryButton"],
        };
        var kindSolidButton = new Button
        {
            Content = "纯色",
            Style = (Style)Application.Current.Resources["EditorToolButton"],
        };
        kindWallpaperButton.Click += (_, _) => SetKind(true);
        kindSolidButton.Click += (_, _) => SetKind(false);
        var kindRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
        };
        kindRow.Children.Add(kindWallpaperButton);
        kindRow.Children.Add(kindSolidButton);

        var wallpaperCandidates = WallpaperCandidates();
        var candidateRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        for (int index = 0; index < Math.Min(wallpaperCandidates.Count, 3); index++)
        {
            string candidate = wallpaperCandidates[index];
            string label = index == 0 ? "当前桌面" : $"候选 {index}";
            var pick = new Button { Content = label, Style = (Style)Application.Current.Resources["EditorToolButton"] };
            pick.Click += (_, _) =>
            {
                imagePath = candidate;
                SetKind(true);
                _ = UpdateCanvasPreviewCardAsync(canvasPreview, _previewContentFrame, _previewContentWidth, _previewContentHeight, () => BuildAppearanceFromControls());
            };
            candidateRow.Children.Add(pick);
        }

        if (wallpaperCandidates.Count == 0)
        {
            wallpaperStack.Children.Add(new TextBlock
            {
                Text = "未找到桌面壁纸文件。",
                FontSize = 11,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Windows.UI.Color.FromArgb(0xFF, 0x9A, 0xA0, 0xA8)),
            });
        }

        wallpaperStack.Children.Add(candidateRow);
        wallpaperStack.Children.Add(blurSlider);

        CanvasAppearance BuildAppearanceFromControls()
        {
            CanvasAspectRatio ratio = ratios[Math.Clamp(ratioBox.SelectedIndex, 0, ratios.Count - 1)];
            double? customRatio = null;
            bool customRatioUnparsed = false;
            if (ratio == CanvasAspectRatio.Custom)
            {
                string customText = customRatioBox.Text.Trim();
                if (customText.Length > 0
                    && double.TryParse(
                        customText,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double parsed))
                {
                    customRatio = parsed;
                }
                else
                {
                    customRatioUnparsed = customText.Length > 0;
                }
            }

            bool imageUsable = useImage && imagePath.Length > 0;
            var appearance = new CanvasAppearance(
                ratio: ratio,
                customRatio: customRatio,
                padding: paddingSlider.Value / 100,
                background: ParseColor(backgroundBox.Text, current.Background),
                cornerRadius: cornerSlider.Value / 100,
                borderWidth: borderSlider.Value / 100,
                borderColor: ParseColor(borderColorBox.Text, current.BorderColor),
                shadowStrength: shadowSlider.Value / 100,
                backgroundKind: imageUsable ? CanvasBackgroundKind.Image : CanvasBackgroundKind.SolidColor,
                backgroundImagePath: imageUsable ? imagePath : null,
                backgroundBlur: blurSlider.Value / 100,
                mockup: mockupToggle.IsOn ? CanvasMockupKind.Window : CanvasMockupKind.None);
            _ = customRatioUnparsed;
            return appearance;
        }

        void ApplyCanvasAppearance()
        {
            CanvasAppearance appearance = BuildAppearanceFromControls();
            _project = _project.WithCanvas(appearance);
            SaveNow();
            UpdatePreviewZoom();
            SetStatus(
                $"画面外观已更新 · {appearance.Ratio.ToRawValue()} · 留白 {appearance.PaddingFraction * 100:0}%"
                + (appearance.BackgroundKind == CanvasBackgroundKind.Image
                    ? " · 壁纸背景"
                    : ""));
            _ = UpdateCanvasPreviewCardAsync(
                canvasPreview,
                _previewContentFrame,
                _previewContentWidth,
                _previewContentHeight,
                () => appearance);
        }

        // 三 tab 的内容与切换
        backgroundTab.Children.Add(canvasPreviewBorder);
        backgroundTab.Children.Add(kindRow);
        backgroundTab.Children.Add(wallpaperStack);
        backgroundTab.Children.Add(solidStack);
        layoutTab.Children.Add(ratioBox);
        layoutTab.Children.Add(customRatioBox);
        layoutTab.Children.Add(paddingSlider);
        mockupTab.Children.Add(mockupToggle);
        mockupTab.Children.Add(cornerSlider);
        mockupTab.Children.Add(borderSlider);
        mockupTab.Children.Add(borderColorBox);
        mockupTab.Children.Add(shadowSlider);

        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var contentHost = new Grid();
        foreach ((string name, StackPanel host) in tabHosts)
        {
            var tab = new Button
            {
                Content = name,
                Style = (Style)Application.Current.Resources["EditorToolButton"],
                Tag = name,
            };
            tab.Click += (_, _) =>
            {
                foreach (var pair in tabHosts)
                {
                    pair.Value.Visibility = pair.Key == name ? Visibility.Visible : Visibility.Collapsed;
                }

                foreach (object child in tabRow.Children)
                {
                    if (child is Button button && ReferenceEquals(button.Tag, name))
                    {
                        button.Style = (Style)Application.Current.Resources["EditorPrimaryButton"];
                    }
                    else if (child is Button other)
                    {
                        other.Style = (Style)Application.Current.Resources["EditorToolButton"];
                    }
                }
            };
            tabRow.Children.Add(tab);
        }

        SetKind(useImage);

        var panel = new StackPanel { Spacing = 10, MinWidth = 280 };
        panel.Children.Add(tabRow);
        panel.Children.Add(contentHost);
        contentHost.Children.Add(backgroundTab);
        contentHost.Children.Add(layoutTab);
        contentHost.Children.Add(mockupTab);
        layoutTab.Visibility = Visibility.Collapsed;
        mockupTab.Visibility = Visibility.Collapsed;

        _propertiesApply = ApplyCanvasAppearance;
        ShowPropertiesPanel("画面外观", panel, _propertiesApply);
        _ = UpdateCanvasPreviewCardAsync(
            canvasPreview,
            _previewContentFrame,
            _previewContentWidth,
            _previewContentHeight,
            BuildAppearanceFromControls);
    }

    /// <summary>当前桌面壁纸与系统缓存的候选路径。</summary>
    private static List<string> WallpaperCandidates()
    {
        var candidates = new List<string>();
        try
        {
            string transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft",
                "Windows",
                "Themes",
                "TranscodedWallpaper");
            if (File.Exists(transcoded))
            {
                candidates.Add(transcoded);
            }
        }
        catch
        {
        }

        try
        {
            using Microsoft.Win32.RegistryKey? key =
                Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (key?.GetValue("Wallpaper") is string wallpaper
                && wallpaper.Length > 0
                && File.Exists(wallpaper))
            {
                candidates.Add(wallpaper);
            }
        }
        catch
        {
        }

        return candidates.Distinct().ToList();
    }

    /// <summary>
    /// 面板顶部的画布预览卡：用当前内容帧 + 外观走一遍真实合成，
    /// 所见即导出所得。内容帧缺失时跳过。
    /// </summary>
    private async Task UpdateCanvasPreviewCardAsync(
        Image preview,
        byte[]? content,
        int _previewContentWidth,
        int _previewContentHeight,
        Func<CanvasAppearance> appearanceProvider)
    {
        try
        {
            if (content is null || _previewContentWidth <= 0 || _previewContentHeight <= 0 || _project is null)
            {
                return;
            }

            CanvasAppearance appearance = appearanceProvider();
            var layout = CanvasLayoutSolver.Solve(appearance, _previewContentWidth, _previewContentHeight, _previewContentWidth, _previewContentHeight);
            var composer = new CanvasComposer(layout, appearance);
            byte[] canvas = composer.Compose(content, _previewContentWidth, _previewContentHeight, appearance.Mockup);
            byte[] bmp = EncodeBgraBmp(canvas, layout.CanvasWidth, layout.CanvasHeight);
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream))
            {
                writer.WriteBytes(bmp);
                _ = await writer.StoreAsync();
                _ = await writer.FlushAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await bitmap.SetSourceAsync(stream);
            preview.Source = bitmap;
        }
        catch
        {
            // 预览卡失败不影响编辑与导出。
        }
    }

    private static Slider CreateSlider(
        string header,
        double value,
        double minimum,
        double maximum,
        double step)
    {
        var slider = new Slider
        {
            Header = header,
            Minimum = minimum,
            Maximum = maximum,
            Value = Math.Clamp(value, minimum, maximum),
            StepFrequency = step,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        return slider;
    }

    private static HexColor ParseColor(string text, HexColor fallback) =>
        HexColor.TryParse(text, out HexColor color) ? color : fallback;

    // ---------- 光标设置 ----------

    private void CursorSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_exporting || _project is null)
        {
            return;
        }

        CursorAppearance current = _project.Cursor;
        var sizeSlider = CreateSlider("光标大小倍率", current.SizeScale, 0.25, 6, 0.05);
        var hideWhenIdle = new CheckBox
        {
            Content = "光标静止一段时间后隐藏",
            IsChecked = current.HideWhenIdle,
        };
        var idleSlider = CreateSlider("静止判定延迟（秒）", current.IdleDelay, 0.2, 8, 0.1);
        var offsetSlider = CreateSlider(
            "时间校准（秒 · 正值提前 / 负值延后）",
            current.TimeOffsetSeconds,
            -1,
            1,
            0.05);
        var clickColorBox = new TextBox
        {
            Header = "点击反馈颜色（#RRGGBB）",
            Text = current.ClickColor.HexString,
        };
        var clickOpacitySlider = CreateSlider(
            "点击反馈不透明度（%）",
            current.ClickOpacity * 100,
            5,
            100,
            1);
        var clickSizeSlider = CreateSlider(
            "点击反馈大小倍率",
            current.ClickSizeScale,
            0.4,
            3,
            0.05);

        var panel = new StackPanel { Spacing = 10, MinWidth = 280 };
        panel.Children.Add(sizeSlider);
        panel.Children.Add(hideWhenIdle);
        panel.Children.Add(idleSlider);
        panel.Children.Add(offsetSlider);
        panel.Children.Add(clickColorBox);
        panel.Children.Add(clickOpacitySlider);
        panel.Children.Add(clickSizeSlider);

        _propertiesApply = () =>
        {
            var cursor = new CursorAppearance(
                sizeScale: sizeSlider.Value,
                hideWhenIdle: hideWhenIdle.IsChecked == true,
                idleDelay: idleSlider.Value,
                timeOffset: offsetSlider.Value,
                clickColor: ParseColor(clickColorBox.Text, current.ClickColor),
                clickOpacity: clickOpacitySlider.Value / 100,
                clickSizeScale: clickSizeSlider.Value);
            _project = _project.WithCursor(cursor);
            SaveNow();
            SetStatus(
                $"光标设置已更新 · 大小 {cursor.SizeScale:0.##}×"
                + $"{(cursor.HideWhenIdle ? " · 静止隐藏" : "")}");
        };
        ShowPropertiesPanel("光标设置", panel, _propertiesApply);
    }

    // ---------- 主轨缩略图 ----------

    /// <summary>临时诊断：DOGSC_THUMB_DEBUG=1 时把缩略图链路写到临时日志。</summary>
    private static void ThumbLog(string message)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("DOGSC_THUMB_DEBUG") != "1")
            {
                return;
            }

            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "dogsc-thumb-debug.log"),
                $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    private const int ThumbnailWidth = 128;
    private const int ThumbnailHeight = 72;
    private const int MaxThumbnailsPerSegment = 12;

    private readonly Dictionary<string, List<Microsoft.UI.Xaml.Media.Imaging.BitmapImage>>
        _thumbnailCache = new();

    /// <summary>画布预览卡用的内容帧（缩略图解码时顺手保留第一帧 BGRA）。</summary>
    private byte[]? _previewContentFrame;
    private int _previewContentWidth;
    private int _previewContentHeight;
    private bool _thumbnailRefreshQueued;

    private void ScheduleThumbnailRefresh()
    {
        if (_project is null || _map is null || _thumbnailRefreshQueued)
        {
            return;
        }

        // 缓存字典只在 UI 线程访问；后台线程只负责解码。
        var pending = new List<(Guid Id, double SourceStart, double SourceDuration)>();
        foreach (ResolvedRecordingSegment segment in _map.Segments)
        {
            if (segment.SourceDuration <= 0.05)
            {
                continue;
            }

            string key = $"{segment.SourceStart:F2}:{segment.SourceDuration:F2}";
            if (!_thumbnailCache.ContainsKey(key))
            {
                pending.Add((segment.Id, segment.SourceStart, segment.SourceDuration));
            }
        }

        _thumbnailRefreshQueued = true;
        ThumbLog($"schedule: pending={pending.Count} queued=true");
        if (pending.Count == 0)
        {
            _thumbnailRefreshQueued = false;
            return;
        }

        string videoPath = Path.Combine(
            _sessionDirectory,
            _project.Media.Screen.RelativePath);
        ThumbLog($"schedule: video={videoPath} exists={File.Exists(videoPath)}");
        _ = Task.Run(() =>
        {
            var decoded = new List<(Guid Id, string Key, List<byte[]> Frames)>();
            foreach ((Guid id, double sourceStart, double sourceDuration) in pending)
            {
                List<byte[]> frames = DecodeThumbnails(
                    videoPath,
                    id,
                    sourceStart,
                    sourceDuration);
                ThumbLog($"decode: seg {id} frames={frames.Count}");
                if (frames.Count > 0)
                {
                    decoded.Add((id, $"{sourceStart:F2}:{sourceDuration:F2}", frames));
                }
            }

            // 标志复位放在 UI 回调末尾：解码完成后、位图入缓存前仍有新编辑时，
            // 下一轮刷新会在本轮回调提交后再启动，避免与缓存写入并发。
            bool enqueued = DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    foreach ((_, string key, List<byte[]> frames) in decoded)
                    {
                        var bitmaps = new List<Microsoft.UI.Xaml.Media.Imaging.BitmapImage>();
                        foreach (byte[] frame in frames)
                        {
                            Microsoft.UI.Xaml.Media.Imaging.BitmapImage? bitmap =
                                await CreateThumbnailBitmapAsync(frame);
                            if (bitmap is not null)
                            {
                                bitmaps.Add(bitmap);
                            }
                        }

                        ThumbLog($"callback: key={key} bitmaps={bitmaps.Count}");
                        if (_previewContentFrame is null && frames.Count > 0)
                        {
                            _previewContentFrame = frames[0];
                            _previewContentWidth = ThumbnailWidth;
                            _previewContentHeight = ThumbnailHeight;
                        }

                        if (bitmaps.Count > 0)
                        {
                            _thumbnailCache[key] = bitmaps;
                        }
                    }

                    PublishThumbnails();
                }
                finally
                {
                    _thumbnailRefreshQueued = false;
                }
            });
            ThumbLog($"schedule: enqueued={enqueued}");
        });
    }

    private static List<byte[]> DecodeThumbnails(
        string videoPath,
        Guid segmentId,
        double sourceStart,
        double sourceDuration)
    {
        var frames = new List<byte[]>();
        try
        {
            using var reader = new Mp4VideoFrameReader(
                videoPath,
                ThumbnailWidth,
                ThumbnailHeight);
            reader.BeginSegment(segmentId, sourceStart);
            int count = Math.Clamp(
                (int)Math.Ceiling(sourceDuration * 2),
                3,
                MaxThumbnailsPerSegment);
            for (int index = 0; index < count; index++)
            {
                double sourceTime = sourceStart
                    + sourceDuration * (index + 0.5) / count;
                try
                {
                    byte[] frame = reader.FrameAt(sourceTime);
                    if (frame.Length == ThumbnailWidth * ThumbnailHeight * 4)
                    {
                        frames.Add(frame);
                    }
                }
                catch
                {
                    // 单帧失败跳过，不阻塞整段缩略图。
                }
            }
        }
        catch
        {
            // 解码器不可用时保持无缩略图状态。
        }

        return frames;
    }

    /// <summary>
    /// 把 BGRA 帧包装成自上而下的 32bpp BMP，再用 BitmapImage 解码。
    /// 避免依赖 Windows.Graphics.Imaging 的编码器（投影不可用）。
    /// </summary>
    private static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> CreateThumbnailBitmapAsync(
        byte[] bgra)
    {
        try
        {
            byte[] bmp = EncodeBgraBmp(bgra, ThumbnailWidth, ThumbnailHeight);
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream))
            {
                writer.WriteBytes(bmp);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }

            // DataWriter 写完后流位置在末尾；BitmapImage 从当前位置读，
            // 不回卷会直接 COMException。
            stream.Seek(0);
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch (Exception exception)
        {
            ThumbLog($"bitmap: EXC {exception.GetType().Name} {exception.Message}");
            return null;
        }
    }

    private static byte[] EncodeBgraBmp(byte[] bgra, int width, int height)
    {
        int pixelDataSize = bgra.Length;
        var bmp = new byte[54 + pixelDataSize];
        // BITMAPFILEHEADER
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        // BITMAPINFOHEADER：负高表示自上而下，像素数据保持 BGRA 顺序。
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(width).CopyTo(bmp, 18);
        BitConverter.GetBytes(-height).CopyTo(bmp, 22);
        bmp[26] = 1;
        BitConverter.GetBytes((short)32).CopyTo(bmp, 28);
        BitConverter.GetBytes(pixelDataSize).CopyTo(bmp, 34);
        bgra.CopyTo(bmp, 54);
        return bmp;
    }

    private void PublishThumbnails()
    {
        if (_map is null)
        {
            return;
        }

        var thumbnails = new List<SegmentThumbnails>();
        foreach (ResolvedRecordingSegment segment in _map.Segments)
        {
            string key = $"{segment.SourceStart:F2}:{segment.SourceDuration:F2}";
            if (_thumbnailCache.TryGetValue(key, out var frames) && frames.Count > 0)
            {
                thumbnails.Add(new SegmentThumbnails(segment.Id, frames));
            }
        }

        Timeline.SetThumbnails(thumbnails);
        ThumbLog($"publish: segments={thumbnails.Count} frames={thumbnails.Sum(item => item.Frames.Count)}");
    }

    // ---------- 音频波形 ----------

    private float[]? _systemAudioPeaks;
    private float[]? _microphonePeaks;

    private void ScheduleWaveformLoad()
    {
        if (_project is null)
        {
            return;
        }

        string directory = _sessionDirectory;
        double sourceDuration = _project.SourceDuration;
        EditorMediaReference? systemAudio = _project.Media.SystemAudio;
        EditorMediaReference? microphone = _project.Media.Microphone;
        _ = Task.Run(() =>
        {
            float[]? systemPeaks = ComputeWaveformPeaks(systemAudio, directory, sourceDuration);
            float[]? microPeaks = ComputeWaveformPeaks(microphone, directory, sourceDuration);
            DispatcherQueue.TryEnqueue(() =>
            {
                _systemAudioPeaks = systemPeaks;
                _microphonePeaks = microPeaks;
                Timeline.SetWaveforms(_systemAudioPeaks, _microphonePeaks, sourceDuration);
            });
        });
    }

    private static float[]? ComputeWaveformPeaks(
        EditorMediaReference? reference,
        string directory,
        double sourceDuration)
    {
        if (reference is null || sourceDuration <= 0)
        {
            return null;
        }

        string path = Path.Combine(directory, reference.RelativePath);
        if (!File.Exists(path))
        {
            return null;
        }

        const int buckets = 2400;
        try
        {
            using var reader = new NAudio.Wave.AudioFileReader(path);
            if (reader.WaveFormat.Channels <= 0 || reader.WaveFormat.SampleRate <= 0)
            {
                return null;
            }

            var peaks = new float[buckets];
            var buffer = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels];
            long totalFrames = 0;
            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                int channels = reader.WaveFormat.Channels;
                for (int frame = 0; frame < read / channels; frame++)
                {
                    float amplitude = 0;
                    for (int channel = 0; channel < channels; channel++)
                    {
                        amplitude = Math.Max(
                            amplitude,
                            Math.Abs(buffer[frame * channels + channel]));
                    }

                    long frameIndex = totalFrames + frame;
                    double position = frameIndex / (double)reader.WaveFormat.SampleRate
                        / Math.Max(sourceDuration, 0.001);
                    int bucket = Math.Clamp(
                        (int)(position * buckets),
                        0,
                        buckets - 1);
                    peaks[bucket] = Math.Max(peaks[bucket], amplitude);
                }

                totalFrames += read / channels;
            }

            return peaks;
        }
        catch
        {
            return null;
        }
    }

    // ---------- 拖拽重排提交 ----------

    private void TimelineReorderCommitted(Guid segmentId, double dropTime)
    {
        if (_map is null || _project is null)
        {
            return;
        }

        // 以「其他片段的中点是否在释放位置之前」计算目标插入位。
        int targetIndex = _map.Segments
            .Count(segment => segment.Id != segmentId
                && segment.OutputStart + segment.OutputDuration / 2 < dropTime);
        if (ApplyEdit(
                () => TimelineEditing.MoveSegment(
                    _project.Timeline.SourceSequence,
                    segmentId,
                    targetIndex,
                    _project.SourceDuration),
                "已移动片段顺序"))
        {
            SeekTo(_playhead);
        }
    }

    private async void ExportClick(object sender, RoutedEventArgs e)
    {
        if (_exporting || _exportSettingsDialogOpen || _project is null)
        {
            return;
        }

        if (_isPlaying)
        {
            PausePlayback();
        }

        ExportChoice? choice;
        _exportSettingsDialogOpen = true;
        try
        {
            choice = await PromptExportSettingsAsync();
        }
        finally
        {
            _exportSettingsDialogOpen = false;
        }

        if (choice is null || _project is null)
        {
            return;
        }

        _project = _project.WithExportSettings(choice.Settings);
        SaveNow();
        await StartExportAsync(choice);
    }

    private sealed record ExportChoice(
        ExportSettings Settings,
        bool AudioOnly,
        ExportTimeRange? Range);

    private async Task<ExportChoice?> PromptExportSettingsAsync()
    {
        if (_project is null)
        {
            return null;
        }

        List<CanvasResolution> resolutions = [.. CanvasResolutionValues.All];
        List<OutputFrameRate> frameRates =
            [.. OutputFrameRateValues.ExportProductChoices];
        List<ExportQuality> qualities = [.. ExportQualities];
        ExportSettings current = _project.ExportSettings;

        var resolutionBox = new ComboBox
        {
            ItemsSource = resolutions.Select(item => item.ToRawValue()).ToList(),
            SelectedIndex = Math.Max(resolutions.IndexOf(current.Resolution), 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var frameRateBox = new ComboBox
        {
            ItemsSource = frameRates.Select(item => item.Label()).ToList(),
            SelectedIndex = Math.Max(frameRates.IndexOf(current.FrameRate), 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var qualityBox = new ComboBox
        {
            ItemsSource = qualities.Select(QualityLabel).ToList(),
            SelectedIndex = Math.Max(qualities.IndexOf(current.Quality), 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(resolutionBox, "导出分辨率");
        AutomationProperties.SetName(frameRateBox, "导出帧率");
        AutomationProperties.SetName(qualityBox, "导出质量");

        bool audioOnly = false;
        var audioOnlyToggle = new ToggleSwitch
        {
            Header = "仅音频（导出 M4A）",
            OnContent = "仅音频",
            OffContent = "视频成片",
        };
        audioOnlyToggle.Toggled += (_, _) =>
        {
            audioOnly = audioOnlyToggle.IsOn;
            qualityBox.IsEnabled = !audioOnly;
            resolutionBox.IsEnabled = !audioOnly;
            frameRateBox.IsEnabled = !audioOnly;
        };
        var rangeBox = new ComboBox
        {
            ItemsSource = new List<string> { "整片", "播放头所在片段" },
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(rangeBox, "导出范围");
        rangeBox.IsEnabled = _map is not null
            && _map.SegmentAtOutputTime(_playhead) is not null;

        var estimateText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.45,
            TextWrapping = TextWrapping.Wrap,
        };

        var panel = new StackPanel { Spacing = 8, MinWidth = 320 };
        panel.Children.Add(new TextBlock
        {
            Text = "分辨率",
            FontSize = 12,
            Opacity = 0.6,
        });
        panel.Children.Add(resolutionBox);
        panel.Children.Add(new TextBlock
        {
            Text = "帧率",
            FontSize = 12,
            Opacity = 0.6,
            Margin = new Thickness(0, 6, 0, 0),
        });
        panel.Children.Add(frameRateBox);
        panel.Children.Add(new TextBlock
        {
            Text = "质量",
            FontSize = 12,
            Opacity = 0.6,
            Margin = new Thickness(0, 6, 0, 0),
        });
        panel.Children.Add(qualityBox);
        panel.Children.Add(new TextBlock
        {
            Text = "范围",
            FontSize = 12,
            Opacity = 0.6,
            Margin = new Thickness(0, 6, 0, 0),
        });
        panel.Children.Add(rangeBox);
        panel.Children.Add(audioOnlyToggle);
        panel.Children.Add(estimateText);
        panel.Children.Add(new TextBlock
        {
            Text = $"导出到录制目录的 exports 文件夹 · 时长 {FormatClock(_map?.OutputDuration ?? 0)}",
            FontSize = 11,
            Opacity = 0.45,
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });

        void UpdateEstimate()
        {
            int resolutionIndex = Math.Clamp(
                resolutionBox.SelectedIndex,
                0,
                resolutions.Count - 1);
            int frameRateIndex = Math.Clamp(
                frameRateBox.SelectedIndex,
                0,
                frameRates.Count - 1);
            int qualityIndex = Math.Clamp(
                qualityBox.SelectedIndex,
                0,
                qualities.Count - 1);
            var preview = new ExportSettings(
                frameRates[frameRateIndex],
                resolutions[resolutionIndex],
                qualities[qualityIndex]);
            int sourceWidth = _videoWidth > 0 ? (int)_videoWidth : 1920;
            int sourceHeight = _videoHeight > 0 ? (int)_videoHeight : 1080;
            (int width, int height) = preview.ResolveSize(
                sourceWidth,
                sourceHeight);
            int bitrate = preview.ResolveVideoBitrate(
                width,
                height,
                (int)preview.FrameRate);
            // 预估时长跟随所选范围（整片 / 播放头所在片段）。
            double seconds = rangeBox.SelectedIndex == 1
                && _map?.SegmentAtOutputTime(_playhead) is { } rangedSegment
                ? rangedSegment.OutputDuration
                : _map?.OutputDuration ?? 0;
            if (audioOnly)
            {
                long audioBytes = (long)(192_000 * seconds / 8);
                estimateText.Text = $"仅音频 M4A · AAC 192kbps · 参考 {FormatBytes(audioBytes)}";
                return;
            }

            long bytes = (long)((bitrate + 192_000) * seconds / 8);
            estimateText.Text = $"目标 {width}×{height} · 质量优先 VBR"
                + $" · 参考 {bitrate / 1_000_000.0:0.0} Mbps / {FormatBytes(bytes)}";
        }

        resolutionBox.SelectionChanged += (_, _) => UpdateEstimate();
        frameRateBox.SelectionChanged += (_, _) => UpdateEstimate();
        qualityBox.SelectionChanged += (_, _) => UpdateEstimate();
        rangeBox.SelectionChanged += (_, _) => UpdateEstimate();
        audioOnlyToggle.Toggled += (_, _) => UpdateEstimate();
        UpdateEstimate();

        var dialog = new ContentDialog
        {
            Title = "导出设置",
            Content = panel,
            PrimaryButtonText = "开始导出",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark,
            XamlRoot = Root.XamlRoot,
        };

        try
        {
            ContentDialogResult choice = await ShowDialogGuardedAsync(dialog);
            if (choice != ContentDialogResult.Primary)
            {
                return null;
            }
        }
        catch
        {
            return null;
        }

        int resolutionIndex = Math.Clamp(
            resolutionBox.SelectedIndex,
            0,
            resolutions.Count - 1);
        int frameRateIndex = Math.Clamp(
            frameRateBox.SelectedIndex,
            0,
            frameRates.Count - 1);
        int qualityIndex = Math.Clamp(
            qualityBox.SelectedIndex,
            0,
            qualities.Count - 1);
        var settings = new ExportSettings(
            frameRates[frameRateIndex],
            resolutions[resolutionIndex],
            qualities[qualityIndex]);

        ExportTimeRange? range = null;
        if (rangeBox.SelectedIndex == 1 && _map is not null)
        {
            if (_map.SegmentAtOutputTime(_playhead) is { } segment)
            {
                range = new ExportTimeRange(segment.OutputStart, segment.OutputEnd);
            }
            else
            {
                SetStatus("播放头不在任何片段内，已回退为整片导出");
            }
        }

        return new ExportChoice(settings, audioOnly, range);
    }

    private static string QualityLabel(ExportQuality quality) => quality switch
    {
        ExportQuality.Compact => "省空间",
        ExportQuality.High => "高质量",
        _ => "标准",
    };

    private async Task StartExportAsync(ExportChoice choice)
    {
        if (_project is null)
        {
            return;
        }

        bool audioOnly = choice.AudioOnly;
        _exporting = true;
        _exportCts = new CancellationTokenSource();
        CancellationToken token = _exportCts.Token;

        ExportButton.IsEnabled = false;
        ExportOverlay.Visibility = Visibility.Visible;
        ExportTitle.Text = "正在导出";
        ExportProgressBar.Value = 0;
        ExportPercent.Text = "0%";
        CancelExportButton.IsEnabled = true;

        EditorProject project = _project;
        string sessionDirectory = _sessionDirectory;
        ExportTimeRange? range = choice.Range;

        try
        {
            // 目录不可写、路径超长等异常必须落在 try 内，
            // 否则会从 async void 事件处理器逃逸并终止进程。
            string outputPath = audioOnly
                ? CreateAudioExportPath()
                : CreateExportPath();
            ExportDetail.Text = audioOnly
                ? $"{Path.GetFileName(outputPath)} · 仅音频 M4A · AAC 192kbps"
                : $"{Path.GetFileName(outputPath)}"
                    + $" · {choice.Settings.Resolution.ToRawValue()}"
                    + $" · {(int)choice.Settings.FrameRate} FPS"
                    + $" · {QualityLabel(choice.Settings.Quality)}"
                    + " · 质量优先 VBR"
                    + (choice.Range is not null ? " · 选定片段" : "");
            SetStatus(audioOnly ? "正在导出音频…" : "正在导出视频…");

            if (audioOnly)
            {
                var audioProgress =
                    new DispatcherProgress<AudioExportProgress>(
                        DispatcherQueue,
                        UpdateAudioExportProgress);
                AudioExportResult result = await Task.Run(
                    () => AudioExporter.Export(
                        project,
                        sessionDirectory,
                        outputPath,
                        range,
                        audioProgress,
                        token),
                    token);

                HideExportOverlay();
                SetStatus(
                    $"已导出音频 {FormatClock(result.Duration)}"
                    + $" · {FormatBytes(result.FileSize)}");
                await ShowAudioExportSuccessAsync(result);
            }
            else
            {
                var progress = new DispatcherProgress<ExportProgress>(
                    DispatcherQueue,
                    UpdateExportProgress);
                ExportResult result = await Task.Run(
                    () => TimelineExporter.Export(
                        project,
                        sessionDirectory,
                        outputPath,
                        choice.Settings,
                        range,
                        progress,
                        token),
                    token);

                HideExportOverlay();
                SetStatus(
                    $"已导出 {FormatClock(result.Duration)} · {FormatBytes(result.FileSize)}");
                await ShowExportSuccessAsync(result);
            }
        }
        catch (OperationCanceledException)
        {
            HideExportOverlay();
            SetStatus("已取消导出");
        }
        catch (Exception exception)
        {
            HideExportOverlay();
            await ShowExportErrorAsync(exception);
        }
        finally
        {
            _exporting = false;
            ExportButton.IsEnabled = true;
            _exportCts?.Dispose();
            _exportCts = null;
        }
    }

    private void CancelExportClick(object sender, RoutedEventArgs e)
    {
        _exportCts?.Cancel();
        CancelExportButton.IsEnabled = false;
        ExportDetail.Text = "正在取消…";
    }

    private void UpdateExportProgress(ExportProgress progress)
    {
        if (!_exporting || Root.XamlRoot is null)
        {
            return;
        }

        double fraction = Math.Clamp(progress.Fraction, 0, 1);
        ExportProgressBar.Value = fraction;
        ExportPercent.Text =
            $"{fraction * 100:F0}% · {progress.FrameIndex}/{progress.TotalFrames} 帧";
    }

    private void UpdateAudioExportProgress(AudioExportProgress progress)
    {
        if (!_exporting || Root.XamlRoot is null)
        {
            return;
        }

        double fraction = Math.Clamp(progress.Fraction, 0, 1);
        ExportProgressBar.Value = fraction;
        ExportPercent.Text = $"{fraction * 100:F0}%";
    }

    private void HideExportOverlay()
    {
        if (Root.XamlRoot is null)
        {
            return;
        }

        ExportOverlay.Visibility = Visibility.Collapsed;
        ExportProgressBar.Value = 0;
        CancelExportButton.IsEnabled = true;
    }

    private async Task ShowAudioExportSuccessAsync(AudioExportResult result)
    {
        if (Root.XamlRoot is null)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "音频导出完成",
            Content = $"M4A · {result.SampleRate / 1000.0:F0} kHz"
                + $" · {FormatClock(result.Duration)} · {FormatBytes(result.FileSize)}"
                + $"{Environment.NewLine}{result.OutputPath}",
            PrimaryButtonText = "打开音频",
            SecondaryButtonText = "打开文件夹",
            CloseButtonText = "完成",
            RequestedTheme = ElementTheme.Dark,
            XamlRoot = Root.XamlRoot,
        };

        try
        {
            ContentDialogResult choice = await ShowDialogGuardedAsync(dialog);
            if (choice == ContentDialogResult.Primary)
            {
                Process.Start(new ProcessStartInfo(result.OutputPath)
                {
                    UseShellExecute = true,
                });
            }
            else if (choice == ContentDialogResult.Secondary)
            {
                Process.Start(new ProcessStartInfo(
                    "explorer.exe",
                    $"/select,\"{result.OutputPath}\"")
                {
                    UseShellExecute = true,
                });
            }
        }
        catch
        {
            // 打开失败时文件仍然已经生成。
        }
    }

    private async Task ShowExportSuccessAsync(ExportResult result)
    {
        if (Root.XamlRoot is null)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "导出完成",
            Content = $"{result.Width}×{result.Height} · {result.FrameRate} FPS"
                + $" · {FormatClock(result.Duration)} · {FormatBytes(result.FileSize)}"
                + $" · {(result.QualityVbr ? "质量优先 VBR" : "平均码率")}"
                + $" · 参考 {result.VideoBitrate / 1_000_000.0:0.0} Mbps"
                + $"{Environment.NewLine}"
                + $"{(result.HasAudio ? "含音频" : "无音频")}"
                + $" · {(result.HasPointer ? "含指针" : "无指针")}"
                + $" · {(result.HasZoom ? "含缩放" : "无缩放")}"
                + $"{Environment.NewLine}{result.OutputPath}",
            PrimaryButtonText = "打开视频",
            SecondaryButtonText = "打开文件夹",
            CloseButtonText = "完成",
            RequestedTheme = ElementTheme.Dark,
            XamlRoot = Root.XamlRoot,
        };

        try
        {
            ContentDialogResult choice = await ShowDialogGuardedAsync(dialog);
            if (choice == ContentDialogResult.Primary)
            {
                Process.Start(new ProcessStartInfo(result.OutputPath)
                {
                    UseShellExecute = true,
                });
            }
            else if (choice == ContentDialogResult.Secondary)
            {
                Process.Start(new ProcessStartInfo(
                    "explorer.exe",
                    $"/select,\"{result.OutputPath}\"")
                {
                    UseShellExecute = true,
                });
            }
        }
        catch
        {
            // 打开失败时文件仍然已经生成。
        }
    }

    private async Task ShowExportErrorAsync(Exception exception)
    {
        if (Root.XamlRoot is null)
        {
            return;
        }

        SetStatus("导出失败");
        var dialog = new ContentDialog
        {
            Title = "导出失败",
            Content = exception.Message,
            CloseButtonText = "知道了",
            RequestedTheme = ElementTheme.Dark,
            XamlRoot = Root.XamlRoot,
        };

        try { await ShowDialogGuardedAsync(dialog); } catch { }
    }

    private string CreateExportPath()
    {
        return CreateExportPathWithExtension(".mp4");
    }

    private string CreateAudioExportPath()
    {
        return CreateExportPathWithExtension(".m4a");
    }

    private string CreateExportPathWithExtension(string extension)
    {
        string exports = Path.Combine(_sessionDirectory, "exports");
        Directory.CreateDirectory(exports);
        string title = SanitizeFileName(_project?.Title ?? "DogSC");
        string baseName = $"{title}-{DateTime.Now:yyyyMMdd-HHmmss}";
        string candidate = Path.Combine(exports, $"{baseName}{extension}");
        int suffix = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(exports, $"{baseName}-{suffix}{extension}");
            suffix++;
        }

        return candidate;
    }

    private static string SanitizeFileName(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (char character in value)
        {
            builder.Append(invalid.Contains(character) ? '-' : character);
        }

        string result = builder.ToString().Trim().Trim('.');
        return string.IsNullOrWhiteSpace(result) ? "DogSC-导出" : result;
    }

    private static string FormatBytes(long bytes)
    {
        return bytes >= 1_048_576
            ? $"{bytes / 1_048_576.0:F1} MB"
            : $"{bytes / 1024.0:F0} KB";
    }

    private sealed class DispatcherProgress<T> : IProgress<T>
    {
        private readonly DispatcherQueue _dispatcher;
        private readonly Action<T> _handler;

        public DispatcherProgress(
            DispatcherQueue dispatcher,
            Action<T> handler)
        {
            _dispatcher = dispatcher;
            _handler = handler;
        }

        public void Report(T value)
        {
            _dispatcher.TryEnqueue(() => _handler(value));
        }
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnClosed(object sender, WindowEventArgs args)
    {
        try { _exportCts?.Cancel(); } catch { }
        _timer.Stop();
        _saveTimer.Stop();
        if (_project is not null)
        {
            try
            {
                SessionProjectStore.Save(_sessionDirectory, _project);
            }
            catch
            {
                // 关闭阶段的保存失败不再打断退出。
            }
        }

        try { _mediaPlayer?.Dispose(); } catch { }
        try { _systemAudioPlayer?.Dispose(); } catch { }
        try { _microphonePlayer?.Dispose(); } catch { }
        _mediaPlayer = null;
        _systemAudioPlayer = null;
        _microphonePlayer = null;
    }

    private static string FormatClock(double seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Max(seconds, 0));
        if (value.TotalHours >= 1)
        {
            return $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}";
        }

        return $"{value.Minutes:00}:{value.Seconds:00}.{value.Milliseconds / 100}";
    }
}
