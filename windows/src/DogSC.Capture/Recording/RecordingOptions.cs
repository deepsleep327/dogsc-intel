using System.Text.Json.Serialization;
using DogSC.Capture.Graphics;
using DogSC.Core.Project;

namespace DogSC.Capture.Recording;

public enum RecordingTargetKind
{
    Display,
    Window,
    Area,
}

public sealed record RecordingTarget(
    RecordingTargetKind Kind,
    uint Id,
    string Name,
    IntPtr Handle,
    PixelRect Bounds,
    NormalizedRect? Area = null);

public sealed record RecordingOptions(
    RecordingTarget Target,
    string PackageDirectory,
    CaptureConfiguration Capture,
    bool RecordSystemAudio,
    bool RecordMicrophone,
    int FrameRate,
    CaptureCodec Codec = CaptureCodec.H264);

public sealed record RecordingTargetDescriptor
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("id")]
    public uint Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("bounds")]
    public RecordingBounds Bounds { get; init; } = new();

    [JsonPropertyName("area")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NormalizedRect? Area { get; init; }
}

public sealed record RecordingBounds
{
    [JsonPropertyName("x")]
    public int X { get; init; }

    [JsonPropertyName("y")]
    public int Y { get; init; }

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }
}

public sealed record RecordingMediaFiles
{
    [JsonPropertyName("screen")]
    public string Screen { get; init; } = string.Empty;

    [JsonPropertyName("systemAudio")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SystemAudio { get; init; }

    [JsonPropertyName("microphone")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Microphone { get; init; }

    [JsonPropertyName("pointerEvents")]
    public string PointerEvents { get; init; } = string.Empty;
}

public sealed record RecordingTrackOffsets
{
    /// <summary>屏幕视频首帧在录制时钟上的起点，用于对齐音频与指针轨。</summary>
    [JsonPropertyName("screenStart")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ScreenStart { get; init; }

    [JsonPropertyName("systemAudioStart")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SystemAudioStart { get; init; }

    [JsonPropertyName("microphoneStart")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MicrophoneStart { get; init; }

    [JsonPropertyName("pointerStart")]
    public double PointerStart { get; init; }
}

/// <summary>Windows 录制包清单。编辑工程模型接入后由 project.json 接管。</summary>
public sealed record RecordingSessionManifest
{
    [JsonPropertyName("version")]
    public int Version { get; init; } = 1;

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("capture")]
    public CaptureConfiguration Capture { get; init; } = new();

    [JsonPropertyName("target")]
    public RecordingTargetDescriptor Target { get; init; } = new();

    [JsonPropertyName("media")]
    public RecordingMediaFiles Media { get; init; } = new();

    [JsonPropertyName("tracks")]
    public RecordingTrackOffsets Tracks { get; init; } = new();

    [JsonPropertyName("duration")]
    public double Duration { get; init; }

    [JsonPropertyName("recordingMarkers")]
    public IReadOnlyList<RecordingMarker> RecordingMarkers { get; init; } = [];
}

public sealed record RecordingResult(
    string PackageDirectory,
    RecordingSessionManifest Manifest,
    string VideoPath,
    string? SystemAudioPath,
    string? MicrophonePath,
    string PointerEventsPath,
    long VideoFrameCount)
{
    /// <summary>录制过程中未能恢复的轨道异常，供界面提示。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
