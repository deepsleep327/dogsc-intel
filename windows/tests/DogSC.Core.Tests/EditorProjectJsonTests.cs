using System.Text;
using System.Text.Json;
using DogSC.Core.Editor;
using DogSC.Core.Project;
using DogSC.Core.Serialization;
using Xunit;

namespace DogSC.Core.Tests;

public class EditorProjectJsonTests
{
    [Theory]
    [InlineData("../outside.mp4")]
    [InlineData("media/../../outside.mp4")]
    [InlineData(@"C:\Windows\notepad.exe")]
    [InlineData(@"\\server\share\outside.mp4")]
    [InlineData("media/screen.mp4:stream")]
    public void 媒体路径拒绝越出工程目录(string path)
    {
        Assert.Throws<JsonException>(() => new EditorMediaReference(path));
    }

    [Fact]
    public void 媒体路径允许工程内相对路径()
    {
        var reference = new EditorMediaReference("media/screen-0001.mp4");

        Assert.Equal("media/screen-0001.mp4", reference.RelativePath);
    }

    [Fact]
    public void 原子保存覆盖旧文件且不残留临时文件()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "dogsc-atomic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string path = Path.Combine(directory, "project.json");
            File.WriteAllText(path, "旧内容");

            AtomicFile.WriteAllText(path, "新内容", new UTF8Encoding(false));

            Assert.Equal("新内容", File.ReadAllText(path, Encoding.UTF8));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    [Fact]
    public void 工程JSON往返保持字段与中文标题()
    {
        SourceSequence edited = SourceSequence.CreateEdited(
        [
            new RecordingSegment(Guid.NewGuid(), 0, 2, 1),
            new RecordingSegment(Guid.NewGuid(), 4, 6, 4),
        ]);
        EditorProject project = CreateProject().WithSourceSequence(edited);

        string json = EditorProjectJson.Serialize(project);
        Assert.Contains("测试录制", json);
        Assert.Contains("\"kind\": \"edited\"", json);

        EditorProject decoded = EditorProjectJson.Deserialize(json);
        Assert.Equal("测试录制", decoded.Title);
        Assert.Equal(10, decoded.SourceDuration);
        Assert.Equal(2, decoded.Timeline.SourceSequence.AuthoredSegments.Count);
        Assert.Equal(4, decoded.Timeline.SourceSequence.AuthoredSegments[1].PlaybackRate);
        Assert.Equal(0.25, decoded.Media.Microphone?.StartOffset);
        RecordingMarker marker = Assert.Single(decoded.RecordingMarkers);
        Assert.Equal(3.5, marker.SourceTime);
        Assert.Equal(1, marker.Number);
    }

    [Fact]
    public void 整段录制写出fullRecording且不带segments()
    {
        string json = EditorProjectJson.Serialize(CreateProject());
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement sequence = document.RootElement
            .GetProperty("timeline")
            .GetProperty("sourceSequence");

        Assert.Equal("fullRecording", sequence.GetProperty("kind").GetString());
        Assert.False(sequence.TryGetProperty("segments", out _));
    }

    [Fact]
    public void 未来版本工程拒绝打开()
    {
        string json = EditorProjectJson.Serialize(CreateProject())
            .Replace("\"version\": 1", "\"version\": 2");

        EditorProjectVersionException error = Assert.Throws<EditorProjectVersionException>(
            () => EditorProjectJson.Deserialize(json));
        Assert.Equal(2, error.Version);
        Assert.Contains("更新的应用", error.Message);
    }

    [Fact]
    public void 缺少主录屏时长拒绝打开()
    {
        const string json = """
        {
          "version": 1,
          "title": "缺时长",
          "createdAt": "2026-11-16T10:00:00+08:00",
          "capture": { "source": "整块屏幕" },
          "media": {
            "screen": { "relativePath": "media/screen-0001.mp4" }
          },
          "timeline": { "sourceSequence": { "kind": "fullRecording" } },
          "recordingMarkers": []
        }
        """;

        JsonException error = Assert.Throws<JsonException>(
            () => EditorProjectJson.Deserialize(json));
        Assert.Contains("主录屏时长", error.Message);
    }

    [Fact]
    public void 重叠片段工程拒绝打开()
    {
        SourceSequence sequence = SourceSequence.CreateEdited(
        [
            new RecordingSegment(Guid.NewGuid(), 0, 4),
            new RecordingSegment(Guid.NewGuid(), 3, 3),
        ]);
        EditorProject project = CreateProject().WithSourceSequence(sequence);

        Assert.Throws<TimelineMapException>(
            () => EditorProjectJson.Deserialize(EditorProjectJson.Serialize(project)));
    }

    [Fact]
    public void 保存与读取工程文件()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"dogsc-editor-test-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "project.json");
        try
        {
            EditorProject project = CreateProject();
            EditorProjectJson.Save(path, project);

            Assert.True(File.Exists(path));
            EditorProject loaded = EditorProjectJson.Load(path);
            Assert.Equal(project.Title, loaded.Title);
            Assert.Equal(project.SourceDuration, loaded.SourceDuration);
            Assert.Equal("media/screen-0001.mp4", loaded.Media.Screen.RelativePath);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static EditorProject CreateProject()
    {
        return EditorProject.Create(
            "测试录制",
            new DateTimeOffset(2026, 11, 16, 10, 0, 0, TimeSpan.FromHours(8)),
            new CaptureConfiguration(recordsMicrophone: true),
            new EditorMediaManifest(
                new EditorMediaReference("media/screen-0001.mp4", duration: 10),
                microphone: new EditorMediaReference(
                    "media/microphone.wav",
                    startOffset: 0.25),
                pointerEvents: new EditorMediaReference("events/pointer.jsonl")),
            [
                new RecordingMarker(Guid.NewGuid(), 3.5, 1),
            ]);
    }
}

public class EditorHistoryTests
{
    [Fact]
    public void 撤销重做恢复快照()
    {
        var history = new EditorHistory<string>();
        history.Reset("A");
        Assert.True(history.Record("B"));
        Assert.True(history.Record("C"));

        Assert.Equal("B", history.Undo());
        Assert.Equal("A", history.Undo());
        Assert.False(history.CanUndo);
        Assert.Equal("B", history.Redo());
        Assert.Equal("C", history.Redo());
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void 撤销后提交新编辑丢弃重做分支()
    {
        var history = new EditorHistory<string>();
        history.Reset("A");
        history.Record("B");
        history.Record("C");
        history.Undo();

        Assert.True(history.Record("D"));
        Assert.False(history.CanRedo);
        Assert.Equal("D", history.Current);
    }

    [Fact]
    public void 重复快照不重复入栈()
    {
        var history = new EditorHistory<string>();
        history.Reset("A");

        Assert.False(history.Record("A"));
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void 超出容量丢弃最旧快照()
    {
        var history = new EditorHistory<int>(capacity: 3);
        history.Reset(0);
        history.Record(1);
        history.Record(2);
        history.Record(3);

        Assert.Equal(3, history.Current);
        Assert.Equal(2, history.Undo());
        Assert.Equal(1, history.Undo());
        Assert.False(history.CanUndo);
    }
}
