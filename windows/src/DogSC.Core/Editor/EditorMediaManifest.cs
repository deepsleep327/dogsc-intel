using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC.Core.Editor;

/// <summary>
/// 工程包内的媒体引用。路径相对录制目录，与 macOS 版 ProjectMediaReference 对齐；
/// <c>duration</c> 是 Windows 编辑器补充的主录屏时长，macOS 解码时会忽略未知字段。
/// </summary>
public sealed record EditorMediaReference
{
    [JsonConstructor]
    public EditorMediaReference(
        string relativePath,
        double startOffset = 0,
        double sourceStartTime = 0,
        double? duration = null)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new JsonException("媒体引用缺少相对路径。");
        }

        if (!IsSafeRelativePath(relativePath))
        {
            throw new JsonException(
                $"媒体引用必须是工程目录内的相对路径：{relativePath}");
        }

        RelativePath = relativePath;
        StartOffset = double.IsFinite(startOffset) ? Math.Max(startOffset, 0) : 0;
        SourceStartTime =
            double.IsFinite(sourceStartTime) ? Math.Max(sourceStartTime, 0) : 0;
        Duration = duration is { } value && double.IsFinite(value) && value > 0
            ? value
            : null;
    }

    [JsonPropertyName("relativePath")]
    public string RelativePath { get; }

    /// <summary>素材在录制时钟上的放置偏移。</summary>
    [JsonPropertyName("startOffset")]
    public double StartOffset { get; }

    /// <summary>素材文件开头需要跳过的时长。</summary>
    [JsonPropertyName("sourceStartTime")]
    public double SourceStartTime { get; }

    /// <summary>源素材可用时长；主录屏必填，音轨可省略。</summary>
    [JsonPropertyName("duration")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Duration { get; }

    private static bool IsSafeRelativePath(string path)
    {
        // 拒绝绝对路径、盘符/备用数据流和任何向上一级目录的片段，
        // 防止打开外部工程时读取录制目录之外的文件。
        if (Path.IsPathRooted(path) || path.Contains(':'))
        {
            return false;
        }

        foreach (string segment in path.Split('/', '\\'))
        {
            if (segment == "..")
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>录制工程的媒体清单。</summary>
public sealed record EditorMediaManifest
{
    [JsonConstructor]
    public EditorMediaManifest(
        EditorMediaReference? screen,
        EditorMediaReference? systemAudio = null,
        EditorMediaReference? microphone = null,
        EditorMediaReference? pointerEvents = null)
    {
        if (screen is null)
        {
            // 与工程加载链上其它格式错误保持同一异常契约。
            throw new JsonException("工程缺少屏幕媒体引用。");
        }

        Screen = screen;
        SystemAudio = systemAudio;
        Microphone = microphone;
        PointerEvents = pointerEvents;
    }

    [JsonPropertyName("screen")]
    public EditorMediaReference Screen { get; }

    [JsonPropertyName("systemAudio")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EditorMediaReference? SystemAudio { get; }

    [JsonPropertyName("microphone")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EditorMediaReference? Microphone { get; }

    [JsonPropertyName("pointerEvents")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EditorMediaReference? PointerEvents { get; }
}
