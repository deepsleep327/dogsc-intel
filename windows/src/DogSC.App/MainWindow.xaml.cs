using System.Diagnostics;
using DogSC.Capture.Graphics;
using DogSC.Capture.Recording;
using DogSC.Core.Export;
using DogSC.Core.Project;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using Windows.UI;

namespace DogSC.App;

/// <summary>
/// 录制浮岛。待机、录制、完成三种形态共用同一窗口，切换时保持窗口中心并按内容收缩。
/// </summary>
public sealed partial class MainWindow : Window
{
    private const int IdleWidth = 418;
    private const int IdleHeight = 56;
    private const int RecordingWidth = 248;
    private const int RecordingHeight = 48;
    private const int CompletionWidth = 448;
    private const int CompletionHeight = 56;
    private const int SettingsWidth = 420;
    private const int SettingsHeight = 648;

    private readonly RecorderController _controller = new();
    private readonly DispatcherTimer _timer = new();
    private readonly DispatcherTimer _positionSaveTimer = new();
    private readonly List<RecordingMarker> _markers = [];
    private readonly HashSet<Guid> _markerIds = [];

    private List<DisplayTarget> _displays = [];
    private List<WindowTarget> _windows = [];
    private RecordingResult? _lastResult;
    private NormalizedRect? _area;
    private uint? _areaDisplayId;
    private CaptureSource _mode = CaptureSource.Display;
    private Storyboard? _dotStoryboard;
    private EditorWindow? _editorWindow;
    private string? _editorSessionDirectory;
    private bool _busy;
    private bool _closeAfterStop;
    private bool _dragging;
    private bool _hideIslandFromCapture;
    private string _codec = "h264";
    private NotesWindow? _notesWindow;
    private uint _islandDpi;
    private XamlRoot? _hookedXamlRoot;
    private (int Width, int Height, double Corner) _islandMetrics =
        (IdleWidth, IdleHeight, 28);
    private PointInt32 _dragCursor;
    private PointInt32 _dragWindow;

    public MainWindow()
    {
        InitializeComponent();
        IslandWindow.Configure(this);
        ApplyBackdropIfSupported();

        // 会话类型（本地/RDP）可能在运行中切换：轮询刷新防捕获状态，
        // 远程会话下浮岛对用户可见，回到本地自动恢复防拍入。
        var captureExclusionTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        captureExclusionTimer.Tick += (_, _) =>
        {
            IslandWindow.UpdateCaptureExclusion(this, _hideIslandFromCapture);
            if (_notesWindow is not null)
            {
                IslandWindow.UpdateCaptureExclusion(_notesWindow, _hideIslandFromCapture);
            }
        };
        captureExclusionTimer.Start();

        IslandWindow.IslandSettings settings = IslandWindow.LoadSettings();
        _hideIslandFromCapture = settings.HideFromCapture;
        _codec = settings.Codec;

        _islandDpi = IslandWindow.GetDpi(this);
        IslandRoot.Loaded += OnIslandRootLoaded;

        _controller.MarkerAdded += OnMarkerAdded;
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) => UpdateElapsed();
        _positionSaveTimer.Interval = TimeSpan.FromMilliseconds(500);
        _positionSaveTimer.Tick += (_, _) =>
        {
            _positionSaveTimer.Stop();
            IslandWindow.SaveCenter(this);
        };
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange)
            {
                _positionSaveTimer.Stop();
                _positionSaveTimer.Start();

                // 跨不同缩放比例的显示器时，按新 DPI 重新计算浮岛尺寸。
                uint dpi = IslandWindow.GetDpi(this);
                if (dpi != _islandDpi)
                {
                    _islandDpi = dpi;
                    ReapplyIslandSize();
                }
            }
        };
        AppWindow.Closing += OnAppWindowClosing;

        SetMode(CaptureSource.Display);
        UpdateAudioIcons();
        PointInt32? savedCenter = IslandWindow.LoadSavedCenter();
        ApplyIslandSize(
            IdleWidth,
            IdleHeight,
            28,
            centerOnWorkArea: savedCenter is null,
            savedCenter: savedCenter);

        Closed += async (_, _) =>
        {
            _timer.Stop();
            _positionSaveTimer.Stop();
            StopDotAnimation();
            if (_hookedXamlRoot is not null)
            {
                _hookedXamlRoot.Changed -= OnXamlRootChanged;
                _hookedXamlRoot = null;
            }

            IslandWindow.SaveCenter(this);
            _controller.MarkerAdded -= OnMarkerAdded;
            // 收尾通常已在 Closing 中完成；这里兜底并等待同一收尾任务。
            try { await _controller.StopAsync(); } catch { }
        };
    }

    /// <summary>
    /// Win11 上给浮岛挂 Mica 背景并把根底色改半透明，露出材质；
    /// Win10 不支持 Mica，保持不透明深色底（无逐像素透明可用）。
    /// </summary>
    private void ApplyBackdropIfSupported()
    {
        if (Environment.OSVersion.Version.Build < 22000)
        {
            return;
        }

        try
        {
            SystemBackdrop = new MicaBackdrop();
            IslandRoot.Background = new SolidColorBrush(Color.FromArgb(0xD2, 0xFF, 0xFF, 0xFF));
        }
        catch
        {
            // Mica 不可用（远程会话/驱动不支持）时保持原底色。
        }
    }

    private void SetMode(CaptureSource mode)
    {
        _mode = mode;
        ModeLabel.Text = mode switch
        {
            CaptureSource.Window => "窗口",
            CaptureSource.Area => "区域",
            _ => "显示器",
        };
        DisplayGlyphPath.Visibility = mode == CaptureSource.Display ? Visibility.Visible : Visibility.Collapsed;
        WindowGlyphPath.Visibility = mode == CaptureSource.Window ? Visibility.Visible : Visibility.Collapsed;
        AreaGlyphPath.Visibility = mode == CaptureSource.Area ? Visibility.Visible : Visibility.Collapsed;
        RefreshTargets();
    }

    private void ModeClick(object sender, RoutedEventArgs e)
    {
        CaptureSource next = _mode switch
        {
            CaptureSource.Display => CaptureSource.Window,
            CaptureSource.Window => CaptureSource.Area,
            _ => CaptureSource.Display,
        };
        SetMode(next);

        if (_mode == CaptureSource.Area && _area is null && !_controller.IsRecording)
        {
            ShowSettingsState();
        }
    }

    private void RefreshTargets()
    {
        int previousIndex = TargetList?.SelectedIndex ?? -1;
        _displays = CaptureTargetCatalog.GetDisplays().ToList();

        List<string> labels;
        int count;
        if (_mode == CaptureSource.Window)
        {
            _windows = CaptureTargetCatalog.GetWindows().ToList();
            labels = _windows
                .Select(window => $"{window.ProcessName} · {Truncate(window.Title, 40)}")
                .ToList();
            count = _windows.Count;
        }
        else
        {
            labels = _displays.Select(display => display.DisplayName).ToList();
            count = _displays.Count;
        }

        if (TargetList is not null)
        {
            TargetList.ItemsSource = labels;
            if (count > 0)
            {
                int index = Math.Clamp(previousIndex, 0, count - 1);
                if (_mode == CaptureSource.Area && _areaDisplayId is { } displayId)
                {
                    int match = _displays.FindIndex(display => display.Id == displayId);
                    if (match >= 0)
                    {
                        index = match;
                    }
                }

                TargetList.SelectedIndex = index;
            }
        }

        UpdateAreaText();
    }

    /// <summary>列出本机注册的硬件编码器；纯 NVIDIA 机器会得到空列表。</summary>
    private void UpdateHardwareEncodersText()
    {
        try
        {
            var hardware = DogSC.Capture.Encoding.EncoderProbe.HardwareEncoderNames();
            HardwareEncodersText.Text = hardware.Count > 0
                ? "硬件编码：" + string.Join("、", hardware)
                : "硬件编码：未检测到（使用软件编码）";
        }
        catch
        {
            HardwareEncodersText.Text = "硬件编码：探测失败（不影响录制）";
        }
    }

    /// <summary>备忘录浮窗与浮岛共享防捕获偏好（提词器不进画面）。</summary>
    public void OpenNotes()
    {
        if (_notesWindow is null)
        {
            _notesWindow = new NotesWindow();
            _notesWindow.Closed += (_, _) => _notesWindow = null;
            _notesWindow.Activate();
            IslandWindow.UpdateCaptureExclusion(_notesWindow, _hideIslandFromCapture);
            return;
        }

        _notesWindow.Activate();
    }

    private void OpenNotesClick(object sender, RoutedEventArgs e) => OpenNotes();

    /// <summary>浮岛上的提词器开关：开着的备忘录点一下收起，收起时点一下弹出。</summary>
    private void ToggleNotesClick(object sender, RoutedEventArgs e)
    {
        if (_notesWindow is not null)
        {
            _notesWindow.Close();
            return;
        }

        OpenNotes();
    }

    private void CodecChecked(object sender, RoutedEventArgs e)
    {
        _codec = CodecHevc.IsChecked == true ? "hevc" : "h264";
        IslandWindow.SaveSettings(new IslandWindow.IslandSettings(_hideIslandFromCapture, _codec));
    }

    /// <summary>打开最近一次录制的会话目录（按工程文件修改时间）。</summary>
    private void ContinueLastProjectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string root = ResolveRecordingsRoot();
            if (!Directory.Exists(root))
            {
                _ = ShowErrorAsync("继续上次项目", "还没有任何录制记录。");
                return;
            }

            string? latest = Directory
                .EnumerateDirectories(root)
                .Select(directory => Path.Combine(directory, "project.json"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTime)
                .FirstOrDefault();
            if (latest is null)
            {
                _ = ShowErrorAsync("继续上次项目", "还没有任何录制记录。");
                return;
            }

            string sessionDirectory = Path.GetDirectoryName(latest)!;
            if (_editorWindow is not null)
            {
                if (_editorSessionDirectory == sessionDirectory)
                {
                    _editorWindow.Activate();
                    return;
                }

                _editorWindow.Close();
                _editorWindow = null;
                _editorSessionDirectory = null;
            }

            var editor = new EditorWindow(sessionDirectory);
            editor.Closed += (_, _) =>
            {
                if (_editorWindow == editor)
                {
                    _editorWindow = null;
                    _editorSessionDirectory = null;
                }
            };
            _editorWindow = editor;
            _editorSessionDirectory = sessionDirectory;
            editor.Activate();
        }
        catch (Exception exception)
        {
            _ = ShowErrorAsync("继续上次项目失败", exception.Message);
        }
    }

    private void RefreshTargetsClick(object sender, RoutedEventArgs e) => RefreshTargets();

    private void HideFromCaptureToggled(object sender, RoutedEventArgs e)
    {
        // ShowSettingsState 里程序化赋值 IsOn 也会触发 Toggled：
        // 只有值真的变了（用户手动切换）才落盘，避免状态被回写翻转。
        if (HideFromCaptureToggle.IsOn == _hideIslandFromCapture)
        {
            return;
        }

        _hideIslandFromCapture = HideFromCaptureToggle.IsOn;
        IslandWindow.SaveSettings(new IslandWindow.IslandSettings(_hideIslandFromCapture, _codec));
        IslandWindow.UpdateCaptureExclusion(this, _hideIslandFromCapture);
        if (_notesWindow is not null)
        {
            IslandWindow.UpdateCaptureExclusion(_notesWindow, _hideIslandFromCapture);
        }
    }

    private void SettingsClick(object sender, RoutedEventArgs e) => ShowSettingsState();

    private void CloseSettingsClick(object sender, RoutedEventArgs e) => ShowIdleState();

    private void ShowSettingsState()
    {
        if (_controller.IsRecording)
        {
            return;
        }

        IdleIsland.Visibility = Visibility.Collapsed;
        RecordingIsland.Visibility = Visibility.Collapsed;
        CompletionIsland.Visibility = Visibility.Collapsed;
        SettingsIsland.Visibility = Visibility.Visible;
        RefreshTargets();
        SaveLocationText.Text = $"保存到 {ResolveRecordingsRoot()}";
        HideFromCaptureToggle.IsOn = _hideIslandFromCapture;
        CodecH264.IsChecked = _codec != "hevc";
        CodecHevc.IsChecked = _codec == "hevc";
        UpdateHardwareEncodersText();
        UpdateAudioIcons();
        UpdateAreaText();
        ApplyIslandSize(SettingsWidth, SettingsHeight, 28);
    }

    private async void SelectAreaClick(object sender, RoutedEventArgs e)
    {
        DisplayTarget? display = null;
        if (_mode == CaptureSource.Window)
        {
            display = _displays.FirstOrDefault(candidate => candidate.IsPrimary) ?? _displays.FirstOrDefault();
        }
        else if (TargetList.SelectedIndex >= 0 && TargetList.SelectedIndex < _displays.Count)
        {
            display = _displays[TargetList.SelectedIndex];
        }

        if (display is null)
        {
            await ShowErrorAsync("无法选择区域", "没有找到可用的显示器。");
            return;
        }

        SettingsIsland.Visibility = Visibility.Collapsed;
        var selector = new AreaSelectionWindow(display.Bounds, display.DisplayName);
        NormalizedRect? area = await selector.PickAsync();
        SettingsIsland.Visibility = Visibility.Visible;

        if (area is null)
        {
            return;
        }

        _area = area;
        _areaDisplayId = display.Id;
        SetMode(CaptureSource.Area);
        UpdateAreaText();
    }

    private void UpdateAreaText()
    {
        if (AreaText is null)
        {
            return;
        }

        AreaText.Text = _area is null
            ? "尚未选择区域"
            : $"区域宽 {_area.Width * 100:F0}% · 高 {_area.Height * 100:F0}%";
    }

    private void MicClick(object sender, RoutedEventArgs e)
    {
        MicrophoneToggle.IsOn = !MicrophoneToggle.IsOn;
        UpdateAudioIcons();
    }

    private void SystemAudioClick(object sender, RoutedEventArgs e)
    {
        SystemAudioToggle.IsOn = !SystemAudioToggle.IsOn;
        UpdateAudioIcons();
    }

    private void AudioToggleChanged(object sender, RoutedEventArgs e) => UpdateAudioIcons();

    private void UpdateAudioIcons()
    {
        if (MicrophoneToggle is null
            || SystemAudioToggle is null
            || MicIcon is null
            || MicSlash is null
            || SystemAudioIcon is null)
        {
            return;
        }

        bool microphone = MicrophoneToggle.IsOn;
        MicIcon.Opacity = microphone ? 0.95 : 0.35;
        MicSlash.Visibility = microphone ? Visibility.Collapsed : Visibility.Visible;

        bool systemAudio = SystemAudioToggle.IsOn;
        SystemAudioIcon.Glyph = systemAudio ? "\uE767" : "\uE74F";
        SystemAudioIcon.Opacity = systemAudio ? 0.95 : 0.4;
    }

    private async void RecordClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        if (!TryBuildPlan(out RecordingTarget? target, out CaptureConfiguration? capture, out string? error))
        {
            await ShowErrorAsync("无法开始录制", error ?? "录制设置不完整。");
            return;
        }

        bool systemAudio = SystemAudioToggle.IsOn;
        bool microphone = MicrophoneToggle.IsOn;
        int frameRate = FrameRate30.IsChecked == true ? 30 : 60;
        string title = $"DogSC {DateTime.Now:yyyy-MM-dd HH-mm-ss}";
        var options = new RecordingOptions(
            target!,
            Path.Combine(ResolveRecordingsRoot(), title),
            capture!,
            RecordSystemAudio: systemAudio,
            RecordMicrophone: microphone,
            FrameRate: frameRate,
            Codec: _codec == "hevc" ? CaptureCodec.Hevc : CaptureCodec.H264);

        _busy = true;
        RecordButton.IsEnabled = false;

        try
        {
            await _controller.StartAsync(options);
            _markers.Clear();
            _markerIds.Clear();
            UpdateMarkerBadge();
            ShowRecordingState();
        }
        catch (OperationCanceledException)
        {
            // 关闭窗口时主动中止启动，不再向已关闭的窗口弹错误。
        }
        catch (Exception exception)
        {
            await ShowErrorAsync("启动失败", exception.Message);
        }
        finally
        {
            _busy = false;
            RecordButton.IsEnabled = true;
        }
    }

    private bool TryBuildPlan(
        out RecordingTarget? target,
        out CaptureConfiguration? capture,
        out string? error)
    {
        target = null;
        capture = null;
        error = null;

        int frameRate = FrameRate30.IsChecked == true ? 30 : 60;
        OutputFrameRate rate = frameRate == 30 ? OutputFrameRate.Fps30 : OutputFrameRate.Fps60;
        bool systemAudio = SystemAudioToggle.IsOn;
        bool microphone = MicrophoneToggle.IsOn;

        if (_mode == CaptureSource.Window)
        {
            int index = TargetList.SelectedIndex;
            if (index < 0 || index >= _windows.Count)
            {
                error = "请选择一个可录制的窗口。";
                return false;
            }

            WindowTarget window = _windows[index];
            target = new RecordingTarget(
                RecordingTargetKind.Window,
                window.Id,
                window.Title,
                window.Handle,
                window.Bounds);
            capture = new CaptureConfiguration(
                source: CaptureSource.Window,
                windowID: window.Id,
                windowName: window.Title,
                selectedApplicationName: window.ProcessName,
                captureFrameRate: rate,
                captureCodec: _codec == "hevc" ? CaptureCodec.Hevc : CaptureCodec.H264,
                recordsSystemAudio: systemAudio,
                recordsMicrophone: microphone,
                microphoneDeviceID: microphone ? "default" : null,
                microphoneDeviceName: microphone ? "默认麦克风" : null);
            return true;
        }

        int displayIndex = TargetList.SelectedIndex;
        if (displayIndex < 0 || displayIndex >= _displays.Count)
        {
            error = "请选择一台显示器。";
            return false;
        }

        DisplayTarget display = _displays[displayIndex];
        if (_mode == CaptureSource.Area)
        {
            if (_area is null)
            {
                error = "请先在设置中选择区域。";
                return false;
            }

            target = new RecordingTarget(
                RecordingTargetKind.Area,
                display.Id,
                $"{display.DisplayName} · 区域",
                display.Handle,
                display.Bounds,
                _area);
            capture = new CaptureConfiguration(
                source: CaptureSource.Area,
                displayID: display.Id,
                displayName: display.DisplayName,
                area: _area,
                captureFrameRate: rate,
                captureCodec: _codec == "hevc" ? CaptureCodec.Hevc : CaptureCodec.H264,
                recordsSystemAudio: systemAudio,
                recordsMicrophone: microphone,
                microphoneDeviceID: microphone ? "default" : null,
                microphoneDeviceName: microphone ? "默认麦克风" : null);
            return true;
        }

        target = new RecordingTarget(
            RecordingTargetKind.Display,
            display.Id,
            display.DisplayName,
            display.Handle,
            display.Bounds);
        capture = new CaptureConfiguration(
            source: CaptureSource.Display,
            displayID: display.Id,
            displayName: display.DisplayName,
            captureFrameRate: rate,
            captureCodec: CaptureCodec.H264,
            recordsSystemAudio: systemAudio,
            recordsMicrophone: microphone,
            microphoneDeviceID: microphone ? "default" : null,
            microphoneDeviceName: microphone ? "默认麦克风" : null);
        return true;
    }

    private void ShowRecordingState()
    {
        IdleIsland.Visibility = Visibility.Collapsed;
        SettingsIsland.Visibility = Visibility.Collapsed;
        CompletionIsland.Visibility = Visibility.Collapsed;
        RecordingIsland.Visibility = Visibility.Visible;
        ApplyIslandSize(RecordingWidth, RecordingHeight, 24);
        _timer.Start();
        UpdateElapsed();
        StartDotAnimation();
    }

    private void ApplyIslandSize(
        int width,
        int height,
        double corner,
        bool centerOnWorkArea = false,
        PointInt32? savedCenter = null)
    {
        _islandMetrics = (width, height, corner);
        IslandWindow.SetIslandSize(
            this,
            width,
            height,
            corner,
            centerOnWorkArea,
            savedCenter);
    }

    private void OnIslandRootLoaded(object sender, RoutedEventArgs e)
    {
        if (_hookedXamlRoot is not null || IslandRoot.XamlRoot is not { } root)
        {
            return;
        }

        _hookedXamlRoot = root;
        root.Changed += OnXamlRootChanged;
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        uint dpi = IslandWindow.GetDpi(this);
        if (dpi != _islandDpi)
        {
            _islandDpi = dpi;
            ReapplyIslandSize();
        }
    }

    private void ReapplyIslandSize()
    {
        (int width, int height, double corner) = _islandMetrics;
        ApplyIslandSize(width, height, corner);
    }

    private void ShowCompletionState(RecordingResult result)
    {
        RecordingIsland.Visibility = Visibility.Collapsed;
        IdleIsland.Visibility = Visibility.Collapsed;
        SettingsIsland.Visibility = Visibility.Collapsed;
        CompletionIsland.Visibility = Visibility.Visible;
        SavedText.Text = $"已保存 {FormatElapsed(result.Manifest.Duration)} · {result.VideoFrameCount} 帧";
        OpenFolderButton.IsEnabled = true;
        EditRecordingButton.IsEnabled = true;
        ApplyIslandSize(CompletionWidth, CompletionHeight, 28);
    }

    private void ShowIdleState()
    {
        RecordingIsland.Visibility = Visibility.Collapsed;
        CompletionIsland.Visibility = Visibility.Collapsed;
        SettingsIsland.Visibility = Visibility.Collapsed;
        IdleIsland.Visibility = Visibility.Visible;
        _timer.Stop();
        StopDotAnimation();
        ApplyIslandSize(IdleWidth, IdleHeight, 28);
    }

    private async void StopClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        StopButton.IsEnabled = false;
        _timer.Stop();
        StopDotAnimation();

        try
        {
            RecordingResult? result = await _controller.StopAsync();
            if (result is null)
            {
                ShowIdleState();
                return;
            }

            _lastResult = result;
            ShowCompletionState(result);
            if (result.Warnings.Count > 0)
            {
                await ShowErrorAsync(
                    "录制已完成，但部分轨道异常",
                    string.Join(Environment.NewLine, result.Warnings));
            }
        }
        catch (Exception exception)
        {
            ShowIdleState();
            await ShowErrorAsync("保存失败", exception.Message);
        }
        finally
        {
            _busy = false;
            StopButton.IsEnabled = true;
        }
    }

    private void MarkerClick(object sender, RoutedEventArgs e)
    {
        RecordingMarker? marker = _controller.AddMarker();
        if (marker is not null)
        {
            AddMarkerToList(marker);
        }
    }

    private void AddMarkerAcceleratorInvoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (!_controller.IsRecording)
        {
            return;
        }

        _controller.AddMarker();
    }

    private void OnMarkerAdded(RecordingMarker marker)
    {
        DispatcherQueue.TryEnqueue(() => AddMarkerToList(marker));
    }

    private void AddMarkerToList(RecordingMarker marker)
    {
        if (!_markerIds.Add(marker.Id))
        {
            return;
        }

        _markers.Add(marker);
        UpdateMarkerBadge();
    }

    private void UpdateMarkerBadge()
    {
        MarkerCount.Text = _markers.Count.ToString();
        MarkerBadge.Visibility = _markers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DismissCompletionClick(object sender, RoutedEventArgs e) => ShowIdleState();

    private void OpenFolderClick(object sender, RoutedEventArgs e)
    {
        if (_lastResult is null)
        {
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_lastResult.PackageDirectory}\"")
        {
            UseShellExecute = true,
        });
    }

    private void EditRecordingClick(object sender, RoutedEventArgs e)
    {
        if (_lastResult is null)
        {
            return;
        }

        // 已打开的编辑器属于另一次录制时，关闭旧实例再打开当前录制。
        if (_editorWindow is not null)
        {
            if (_editorSessionDirectory == _lastResult.PackageDirectory)
            {
                _editorWindow.Activate();
                return;
            }

            _editorWindow.Close();
            _editorWindow = null;
            _editorSessionDirectory = null;
        }

        var editor = new EditorWindow(_lastResult.PackageDirectory);
        editor.Closed += (_, _) =>
        {
            if (_editorWindow == editor)
            {
                _editorWindow = null;
                _editorSessionDirectory = null;
            }
        };
        _editorWindow = editor;
        _editorSessionDirectory = _lastResult.PackageDirectory;
        editor.Activate();
    }

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        IslandWindow.SaveCenter(this);
        if (_closeAfterStop)
        {
            return;
        }

        // 录制或启动尚未收尾时先取消关闭，等待 StopAsync 完成后再真正关闭，
        // 避免进程提前退出导致编码器与 session.json 被截断。
        if (!_controller.IsBusy)
        {
            return;
        }

        args.Cancel = true;
        _closeAfterStop = true;
        try
        {
            await _controller.StopAsync();
        }
        catch
        {
            // 收尾失败的细节由停止录制流程提示，不阻止窗口关闭。
        }

        Close();
    }

    private async void ExitClick(object sender, RoutedEventArgs e)
    {
        // StopAsync 会等待可能正在进行的收尾，再退出进程。
        try { await _controller.StopAsync(); } catch { }
        Close();
    }

    private void GripPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UIElement element)
        {
            return;
        }

        _dragging = true;
        _dragCursor = IslandWindow.GetCursorPosition();
        _dragWindow = AppWindow.Position;
        element.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void GripMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        PointInt32 cursor = IslandWindow.GetCursorPosition();
        IslandWindow.MoveTo(
            this,
            _dragWindow.X + (cursor.X - _dragCursor.X),
            _dragWindow.Y + (cursor.Y - _dragCursor.Y));
        e.Handled = true;
    }

    private void GripReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        if (sender is UIElement element)
        {
            element.ReleasePointerCapture(e.Pointer);
        }

        IslandWindow.ClampToWorkArea(this);
        IslandWindow.SaveCenter(this);
        e.Handled = true;
    }

    private void GripCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
    }

    private void UpdateElapsed()
    {
        ElapsedText.Text = FormatElapsed(_controller.ElapsedSeconds);
    }

    private void StartDotAnimation()
    {
        var animation = new DoubleAnimation
        {
            From = 1,
            To = 0.32,
            Duration = new Duration(TimeSpan.FromSeconds(0.9)),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, RecordingDot);
        Storyboard.SetTargetProperty(animation, "Opacity");
        _dotStoryboard = new Storyboard();
        _dotStoryboard.Children.Add(animation);
        _dotStoryboard.Begin();
    }

    private void StopDotAnimation()
    {
        _dotStoryboard?.Stop();
        _dotStoryboard = null;
        RecordingDot.Opacity = 1;
    }

    private async Task ShowErrorAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "知道了",
            XamlRoot = IslandRoot.XamlRoot,
        };

        try { await dialog.ShowAsync(); } catch { }
    }

    private static string ResolveRecordingsRoot()
    {
        string? overrideDirectory = Environment.GetEnvironmentVariable("DOGSC_RECORDINGS_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return overrideDirectory;
        }

        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrWhiteSpace(videos))
        {
            videos = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        return Path.Combine(videos, "DogSC");
    }

    private static string FormatElapsed(double seconds)
    {
        var elapsed = TimeSpan.FromSeconds(Math.Max(seconds, 0));
        if (elapsed.TotalHours >= 1)
        {
            return $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        }

        return $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private static string Truncate(string value, int length)
    {
        return value.Length <= length ? value : value[..length] + "…";
    }
}
