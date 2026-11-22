using System.Text.Json;
using System.Text.Json.Serialization;
using DogSC.Core.Export;
using DogSC.Core.Project;

namespace DogSC.Core.Editor;

/// <summary>
/// Windows 编辑器工程（project.json v1），与 P1 录制会话同目录保存。
/// 结构沿用 macOS 工程的核心字段（title / createdAt / capture / media / timeline /
/// recordingMarkers），但只包含当前编辑器实际使用的子集；完整 v27 互通留待后续阶段。
/// </summary>
public sealed record EditorProject
{
    public const int CurrentVersion = 1;

    [JsonConstructor]
    public EditorProject(
        int version,
        string? title,
        DateTimeOffset createdAt,
        CaptureConfiguration? capture,
        EditorMediaManifest? media,
        ProjectTimeline? timeline = null,
        IReadOnlyList<RecordingMarker>? recordingMarkers = null,
        ExportSettings? exportSettings = null,
        CanvasAppearance? canvas = null,
        CursorAppearance? cursor = null)
    {
        Version = version;
        Title = string.IsNullOrWhiteSpace(title) ? "未命名录制" : title;
        CreatedAt = createdAt;
        Capture = capture ?? new CaptureConfiguration();
        Media = media ?? throw new JsonException("工程缺少媒体清单。");
        Timeline = timeline ?? new ProjectTimeline();
        RecordingMarkers = recordingMarkers ?? [];
        ExportSettings = exportSettings
            ?? new ExportSettings(Capture.CaptureFrameRate, CanvasResolution.Source);
        Canvas = canvas ?? new CanvasAppearance();
        Cursor = cursor ?? new CursorAppearance();
    }

    [JsonPropertyName("version")]
    public int Version { get; }

    [JsonPropertyName("title")]
    public string Title { get; }

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; }

    [JsonPropertyName("capture")]
    public CaptureConfiguration Capture { get; }

    [JsonPropertyName("media")]
    public EditorMediaManifest Media { get; }

    [JsonPropertyName("timeline")]
    public ProjectTimeline Timeline { get; init; }

    [JsonPropertyName("recordingMarkers")]
    public IReadOnlyList<RecordingMarker> RecordingMarkers { get; init; }

    [JsonPropertyName("exportSettings")]
    public ExportSettings ExportSettings { get; init; }

    /// <summary>画布外观（比例、留白、背景、圆角、描边、阴影）。</summary>
    [JsonPropertyName("canvas")]
    public CanvasAppearance Canvas { get; init; }

    /// <summary>光标渲染选项（大小、静止隐藏、时间校准、点击反馈）。</summary>
    [JsonPropertyName("cursor")]
    public CursorAppearance Cursor { get; init; }

    /// <summary>主录屏的原始总时长，时间线所有源时间都以它为边界。</summary>
    [JsonIgnore]
    public double SourceDuration => Media.Screen.Duration ?? 0;

    public static EditorProject Create(
        string title,
        DateTimeOffset createdAt,
        CaptureConfiguration capture,
        EditorMediaManifest media,
        IReadOnlyList<RecordingMarker>? recordingMarkers = null) =>
        new(
            CurrentVersion,
            title,
            createdAt,
            capture,
            media,
            new ProjectTimeline(SourceSequence.CreateFullRecording()),
            recordingMarkers);

    /// <summary>把一条已提交的主录屏序列写入工程。</summary>
    public EditorProject WithSourceSequence(SourceSequence sequence) =>
        this with { Timeline = Timeline with { SourceSequence = sequence } };

    /// <summary>同时写入主录屏序列与缩放片段。</summary>
    public EditorProject WithTimeline(
        SourceSequence sequence,
        IReadOnlyList<ZoomClip> zoomClips) =>
        this with
        {
            Timeline = Timeline with
            {
                SourceSequence = sequence,
                ZoomClips = zoomClips,
            },
        };

    public EditorProject WithExportSettings(ExportSettings settings) =>
        this with { ExportSettings = settings };

    /// <summary>写入录制标记集合（编辑器内新增或删除标记）。</summary>
    public EditorProject WithRecordingMarkers(IReadOnlyList<RecordingMarker> markers) =>
        this with { RecordingMarkers = markers };

    public EditorProject WithCanvas(CanvasAppearance canvas) =>
        this with { Canvas = canvas };

    public EditorProject WithCursor(CursorAppearance cursor) =>
        this with { Cursor = cursor };
}
