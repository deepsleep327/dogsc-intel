using System.Text;
using System.Text.Json;
using DogSC.Capture.Audio;
using DogSC.Capture.Encoding;
using DogSC.Capture.Graphics;
using DogSC.Capture.Input;
using DogSC.Core.Project;
using DogSC.Core.Serialization;

namespace DogSC.Capture.Recording;

/// <summary>
/// 一次录制的生命周期：指针事件、音频轨与屏幕视频同时启动，按相反顺序收尾。
/// 产物目录结构与 macOS 版一致：media/ 与 events/。
/// </summary>
public sealed class RecordingSession : IDisposable
{
    private readonly RecordingOptions _options;
    private readonly RecordingClock _clock = new();
    private readonly List<RecordingMarker> _markers = [];
    private readonly object _markerGate = new();
    private readonly object _stopGate = new();

    private PointerEventRecorder? _pointer;
    private WavTrackRecorder? _systemAudio;
    private WavTrackRecorder? _microphone;
    private H264Mp4Writer? _writer;
    private CaptureCodec _codecInUse = CaptureCodec.H264;
    private bool _codecFallback;
    private ScreenCaptureEngine? _engine;
    private double? _systemAudioStart;
    private double? _microphoneStart;
    private double _screenStart;
    private double _pointerStart;
    private DateTimeOffset _createdAt;
    private string _videoPath = string.Empty;
    private string _systemAudioPath = string.Empty;
    private string _microphonePath = string.Empty;
    private string _pointerPath = string.Empty;
    private RecordingResult? _result;
    private bool _stopped;

    private RecordingSession(RecordingOptions options)
    {
        _options = options;
    }

    public event Action<RecordingMarker>? MarkerAdded;

    public double ElapsedSeconds => _clock.ElapsedSeconds;

    public IReadOnlyList<RecordingMarker> Markers
    {
        get
        {
            lock (_markerGate)
            {
                return _markers.ToArray();
            }
        }
    }

    public static RecordingSession Start(RecordingOptions options)
    {
        var session = new RecordingSession(options);
        try
        {
            session.StartTracks();
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private void StartTracks()
    {
        string package = Path.GetFullPath(_options.PackageDirectory);
        string mediaDirectory = Path.Combine(package, "media");
        string eventsDirectory = Path.Combine(package, "events");
        Directory.CreateDirectory(mediaDirectory);
        Directory.CreateDirectory(eventsDirectory);

        _videoPath = Path.Combine(mediaDirectory, "screen-0001.mp4");
        _systemAudioPath = Path.Combine(mediaDirectory, "system-audio.wav");
        _microphonePath = Path.Combine(mediaDirectory, "microphone.wav");
        _pointerPath = Path.Combine(eventsDirectory, "pointer.jsonl");
        _createdAt = DateTimeOffset.Now;

        _clock.Start();

        _pointer = new PointerEventRecorder(
            _pointerPath,
            _options.Target.Bounds,
            _clock,
            () => AddMarker());
        _pointerStart = _clock.ElapsedSeconds;

        if (_options.RecordSystemAudio)
        {
            _systemAudio = WavTrackRecorder.StartSystemAudio(_systemAudioPath);
            _systemAudioStart = _clock.ElapsedSeconds;
        }

        if (_options.RecordMicrophone)
        {
            _microphone = WavTrackRecorder.StartMicrophone(_microphonePath);
            _microphoneStart = _clock.ElapsedSeconds;
        }

        (int width, int height, PixelRect? crop) = ResolveCaptureSize();
        try
        {
            _writer = new H264Mp4Writer(_videoPath, width, height, _options.FrameRate, _options.Codec);
            _codecInUse = _options.Codec;
        }
        catch when (_options.Codec == CaptureCodec.Hevc)
        {
            // HEVC 编码器不可用（无硬件编码或驱动不支持）：回退 H.264 并提示。
            _writer = new H264Mp4Writer(_videoPath, width, height, _options.FrameRate, CaptureCodec.H264);
            _codecInUse = CaptureCodec.H264;
            _codecFallback = true;
        }

        IntPtr monitor = _options.Target.Kind == RecordingTargetKind.Window
            ? IntPtr.Zero
            : _options.Target.Handle;
        IntPtr window = _options.Target.Kind == RecordingTargetKind.Window
            ? _options.Target.Handle
            : IntPtr.Zero;

        _screenStart = _clock.ElapsedSeconds;
        _engine = new ScreenCaptureEngine(_writer, crop, monitor, window);
    }

    private (int Width, int Height, PixelRect? Crop) ResolveCaptureSize()
    {
        PixelRect bounds = _options.Target.Bounds;
        if (_options.Target.Kind != RecordingTargetKind.Area || _options.Target.Area is null)
        {
            return (MakeEven(bounds.Width), MakeEven(bounds.Height), null);
        }

        NormalizedRect area = _options.Target.Area.Constrained();
        int cropX = Math.Clamp((int)Math.Round(bounds.Width * area.X), 0, Math.Max(bounds.Width - 2, 0));
        int cropY = Math.Clamp((int)Math.Round(bounds.Height * area.Y), 0, Math.Max(bounds.Height - 2, 0));
        int cropWidth = MakeEven(Math.Min(
            Math.Max((int)Math.Round(bounds.Width * area.Width), 2),
            Math.Max(bounds.Width - cropX, 2)));
        int cropHeight = MakeEven(Math.Min(
            Math.Max((int)Math.Round(bounds.Height * area.Height), 2),
            Math.Max(bounds.Height - cropY, 2)));
        return (cropWidth, cropHeight, new PixelRect(cropX, cropY, cropWidth, cropHeight));
    }

    private static int MakeEven(int value) => Math.Max(value / 2 * 2, 2);

    public RecordingMarker AddMarker()
    {
        lock (_markerGate)
        {
            var marker = new RecordingMarker(
                Guid.NewGuid(),
                _clock.ElapsedSeconds,
                _markers.Count + 1);
            _markers.Add(marker);
            MarkerAdded?.Invoke(marker);
            return marker;
        }
    }

    public RecordingResult Stop()
    {
        lock (_stopGate)
        {
            if (_result is not null)
            {
                return _result;
            }

            _stopped = true;
        }

        // 先停全部采集轨道与编码引擎，再计量时长与帧数：
        // 引擎收尾还会写入尾帧，提前停止时钟会让 manifest 时长略小于实际媒体时长。
        var warnings = new List<string>();
        try { _engine?.Stop(); }
        catch (Exception exception) { warnings.Add($"屏幕采集停止失败：{exception.Message}"); }

        string? captureError = _engine?.LastFrameError;
        try { _engine?.Dispose(); }
        catch (Exception exception) { warnings.Add($"屏幕采集释放失败：{exception.Message}"); }
        _engine = null;
        if (!string.IsNullOrWhiteSpace(captureError))
        {
            string summary = captureError.Split('\n')[0].Trim();
            warnings.Add($"屏幕采集中断：{summary}");
        }

        long frameCount = _writer?.FrameCount ?? 0;

        try { _writer?.Dispose(); }
        catch (Exception exception) { warnings.Add($"视频编码器收尾失败：{exception.Message}"); }
        _writer = null;

        StopAudioTrack(_systemAudio, "系统声音", warnings);
        _systemAudio = null;

        StopAudioTrack(_microphone, "麦克风", warnings);
        _microphone = null;

        try { _pointer?.Stop(); }
        catch (Exception exception) { warnings.Add($"指针事件收尾失败：{exception.Message}"); }
        _pointer = null;

        _clock.Stop();
        double duration = _clock.ElapsedSeconds;

        string package = Path.GetFullPath(_options.PackageDirectory);
        RecordingMarker[] markers;
        lock (_markerGate)
        {
            markers = _markers.ToArray();
        }

        var manifest = new RecordingSessionManifest
        {
            Title = new DirectoryInfo(package).Name,
            CreatedAt = _createdAt,
            Capture = _options.Capture,
            Target = new RecordingTargetDescriptor
            {
                Kind = _options.Target.Kind.ToString().ToLowerInvariant(),
                Id = _options.Target.Id,
                Name = _options.Target.Name,
                Bounds = new RecordingBounds
                {
                    X = _options.Target.Bounds.X,
                    Y = _options.Target.Bounds.Y,
                    Width = _options.Target.Bounds.Width,
                    Height = _options.Target.Bounds.Height,
                },
                Area = _options.Target.Area,
            },
            Media = new RecordingMediaFiles
            {
                Screen = "media/screen-0001.mp4",
                SystemAudio = _systemAudioStart is null ? null : "media/system-audio.wav",
                Microphone = _microphoneStart is null ? null : "media/microphone.wav",
                PointerEvents = "events/pointer.jsonl",
            },
            Tracks = new RecordingTrackOffsets
            {
                ScreenStart = _screenStart,
                SystemAudioStart = _systemAudioStart,
                MicrophoneStart = _microphoneStart,
                PointerStart = _pointerStart,
            },
            Duration = duration,
            RecordingMarkers = markers,
        };

        string manifestPath = Path.Combine(package, "session.json");
        AtomicFile.WriteAllText(
            manifestPath,
            JsonSerializer.Serialize(manifest, ProjectJson.IndentedOptions),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (frameCount <= 0
            || !File.Exists(_videoPath)
            || new FileInfo(_videoPath).Length == 0)
        {
            throw new InvalidOperationException(
                "录制没有产生任何视频画面，可能采集被系统中断；"
                + "会话目录已保留，可在其中查看 session.json 与媒体文件。");
        }

        if (_codecFallback)
        {
            warnings.Add("HEVC 编码器不可用，本次录制已回退 H.264。");
        }

        _result = new RecordingResult(
            package,
            manifest,
            _videoPath,
            _systemAudioStart is null ? null : _systemAudioPath,
            _microphoneStart is null ? null : _microphonePath,
            _pointerPath,
            frameCount)
        {
            Warnings = warnings,
        };
        return _result;
    }

    private static void StopAudioTrack(
        WavTrackRecorder? track,
        string name,
        List<string> warnings)
    {
        if (track is null)
        {
            return;
        }

        try { track.Stop(); }
        catch (Exception exception) { warnings.Add($"{name}停止失败：{exception.Message}"); }

        if (track.Error is { } error)
        {
            warnings.Add($"{name}录制异常：{error.Message}");
        }
    }

    public void Dispose()
    {
        if (!_stopped)
        {
            try { Stop(); } catch { }
        }
    }
}
