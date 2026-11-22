using System.Text.Json;
using DogSC.Core.Editor;
using DogSC.Core.Media;
using DogSC.Core.Serialization;

namespace DogSC.Capture.Export;

/// <summary>读取录制包内的 pointer.jsonl；损坏的行会被跳过而不是中断导出。</summary>
public static class PointerEventStore
{
    public const string DefaultRelativePath = "events/pointer.jsonl";

    public static IReadOnlyList<PointerEventRecord> Load(
        string sessionDirectory,
        EditorMediaReference? reference)
    {
        string relativePath = string.IsNullOrWhiteSpace(reference?.RelativePath)
            ? DefaultRelativePath
            : reference.RelativePath;
        string path = Path.Combine(
            Path.GetFullPath(sessionDirectory),
            relativePath);
        if (!File.Exists(path))
        {
            return [];
        }

        var events = new List<PointerEventRecord>();
        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                PointerEventRecord? record = JsonSerializer.Deserialize<PointerEventRecord>(
                    line,
                    ProjectJson.Options);
                if (record is not null)
                {
                    events.Add(record);
                }
            }
            catch (JsonException)
            {
                // 单行损坏不应让整条指针轨失效。
            }
        }

        return events;
    }
}
