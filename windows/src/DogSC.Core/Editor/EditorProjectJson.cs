using System.Text;
using System.Text.Json;
using DogSC.Core.Serialization;

namespace DogSC.Core.Editor;

public sealed class EditorProjectVersionException : Exception
{
    public EditorProjectVersionException(int version)
        : base(
            version > EditorProject.CurrentVersion
                ? $"工程版本 {version} 来自更新的应用；当前只支持版本 {EditorProject.CurrentVersion}。"
                : $"工程版本 {version} 不受支持；当前只支持版本 {EditorProject.CurrentVersion}。")
    {
        Version = version;
    }

    public int Version { get; }
}

/// <summary>编辑器工程 JSON 读写。写入使用缩进格式，中文保持原样。</summary>
public static class EditorProjectJson
{
    public static string Serialize(EditorProject project) =>
        JsonSerializer.Serialize(project, ProjectJson.IndentedOptions);

    public static EditorProject Deserialize(string json)
    {
        int version;
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("version", out JsonElement versionElement)
                || !versionElement.TryGetInt32(out version))
            {
                throw new JsonException("工程文件缺少有效的 version 字段。");
            }
        }

        if (version != EditorProject.CurrentVersion)
        {
            throw new EditorProjectVersionException(version);
        }

        EditorProject project =
            JsonSerializer.Deserialize<EditorProject>(json, ProjectJson.Options)
            ?? throw new JsonException("工程文件为空。");
        if (project.SourceDuration <= 0)
        {
            throw new JsonException("工程缺少主录屏时长，无法建立时间线。");
        }

        // JSON 路径绕过构造钳制（可空值类型参数无法参与 STJ 绑定），
        // 在加载入口统一重夹画布与光标，拦截手工编辑的越界值。
        project = project
            .WithCanvas(project.Canvas.Normalized())
            .WithCursor(project.Cursor.Normalized());

        TimelineMap map = TimelineMap.Create(
            project.Timeline.SourceSequence,
            project.SourceDuration);
        _ = ZoomTrack.Create(project.Timeline.ZoomClips, map.OutputDuration);
        return project;
    }

    public static EditorProject Load(string path) =>
        Deserialize(File.ReadAllText(path, Encoding.UTF8));

    public static void Save(string path, EditorProject project)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(
            path,
            Serialize(project),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
