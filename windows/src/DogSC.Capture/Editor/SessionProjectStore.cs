using System.Text.Json;
using DogSC.Capture.Recording;
using DogSC.Core.Editor;
using DogSC.Core.Serialization;
using NAudio.Wave;

namespace DogSC.Capture.Editor;

/// <summary>
/// 编辑器工程与 P1 录制会话之间的桥梁。
/// 首次打开会话时从 session.json 生成 project.json，之后以 project.json 为准。
/// </summary>
public static class SessionProjectStore
{
    public const string ProjectFileName = "project.json";

    public static string ProjectPath(string sessionDirectory) =>
        Path.Combine(sessionDirectory, ProjectFileName);

    public static EditorProject LoadOrCreate(string sessionDirectory)
    {
        string directory = Path.GetFullPath(sessionDirectory);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"录制目录不存在：{directory}");
        }

        string projectPath = ProjectPath(directory);
        if (File.Exists(projectPath))
        {
            return ValidateMedia(EditorProjectJson.Load(projectPath), directory);
        }

        EditorProject project = ValidateMedia(CreateFromSession(directory), directory);
        EditorProjectJson.Save(projectPath, project);
        return project;
    }

    public static void Save(string sessionDirectory, EditorProject project)
    {
        EditorProjectJson.Save(ProjectPath(Path.GetFullPath(sessionDirectory)), project);
    }

    public static EditorProject CreateFromSession(string sessionDirectory)
    {
        string directory = Path.GetFullPath(sessionDirectory);
        string manifestPath = Path.Combine(directory, "session.json");
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException(
                "录制目录缺少 session.json，无法建立编辑器工程。",
                manifestPath);
        }

        RecordingSessionManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<RecordingSessionManifest>(
                File.ReadAllText(manifestPath),
                ProjectJson.Options)
                ?? throw new JsonException("session.json 为空。");
        }
        catch (JsonException exception)
        {
            throw new JsonException(
                $"session.json 解析失败：{exception.Message}",
                exception);
        }

        if (manifest.Version != 1)
        {
            throw new JsonException($"不支持的录制清单版本 {manifest.Version}。");
        }

        if (manifest.Duration <= 0)
        {
            throw new JsonException("录制清单缺少有效的总时长。");
        }

        if (string.IsNullOrWhiteSpace(manifest.Media.Screen))
        {
            throw new JsonException("录制清单缺少屏幕视频路径。");
        }

        return EditorProject.Create(
            manifest.Title,
            manifest.CreatedAt,
            manifest.Capture,
            new EditorMediaManifest(
                new EditorMediaReference(
                    manifest.Media.Screen,
                    duration: manifest.Duration),
                systemAudio: CreateAudioReference(
                    directory,
                    manifest.Media.SystemAudio,
                    manifest.Tracks.SystemAudioStart),
                microphone: CreateAudioReference(
                    directory,
                    manifest.Media.Microphone,
                    manifest.Tracks.MicrophoneStart),
                pointerEvents: CreateAuxiliary(
                    manifest.Media.PointerEvents,
                    manifest.Tracks.PointerStart)),
            manifest.RecordingMarkers);
    }

    private static EditorMediaReference? CreateAudioReference(
        string directory,
        string? relativePath,
        double? start)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        double? duration = ReadWavDuration(Path.Combine(directory, relativePath));
        // WASAPI 回环在没有声音时只会留下空文件，此时不把该轨放进时间线。
        if (duration is <= 0)
        {
            return null;
        }

        return new EditorMediaReference(
            relativePath,
            startOffset: start ?? 0,
            duration: duration);
    }

    private static double? ReadWavDuration(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var reader = new WaveFileReader(path);
            return reader.TotalTime.TotalSeconds;
        }
        catch
        {
            return null;
        }
    }

    private static EditorMediaReference? CreateAuxiliary(string? path, double? start)
    {
        return string.IsNullOrWhiteSpace(path)
            ? null
            : new EditorMediaReference(path, startOffset: start ?? 0);
    }

    private static EditorProject ValidateMedia(EditorProject project, string directory)
    {
        if (project.SourceDuration <= 0)
        {
            throw new JsonException("工程缺少主录屏时长，无法建立时间线。");
        }

        string videoPath = Path.Combine(directory, project.Media.Screen.RelativePath);
        if (!File.Exists(videoPath))
        {
            throw new FileNotFoundException("找不到工程引用的屏幕视频。", videoPath);
        }

        return project;
    }
}
