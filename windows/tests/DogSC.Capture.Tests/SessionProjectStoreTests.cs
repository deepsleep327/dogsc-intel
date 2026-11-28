using System.Text.Json;
using DogSC.Capture.Editor;
using DogSC.Capture.Recording;
using DogSC.Core.Editor;
using DogSC.Core.Project;
using DogSC.Core.Serialization;
using NAudio.Wave;
using Xunit;

namespace DogSC.Capture.Tests;

public class SessionProjectStoreTests
{
    [Fact]
    public void 音轨与指针偏移按视频首帧对齐()
    {
        using var session = new TempSession();
        session.WriteVideo();
        session.WriteWav("media/system-audio.wav", seconds: 2);
        session.WriteWav("media/microphone.wav", seconds: 2);
        session.WriteManifest(
            duration: 3,
            systemAudio: "media/system-audio.wav",
            microphone: "media/microphone.wav",
            screenStart: 0.02);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);

        Assert.Equal(0.03, project.Media.SystemAudio!.StartOffset, precision: 6);
        Assert.Equal(0.06, project.Media.Microphone!.StartOffset, precision: 6);
        Assert.Equal(0, project.Media.PointerEvents!.StartOffset, precision: 6);
        Assert.Equal(0.01, project.Media.PointerEvents.SourceStartTime, precision: 6);
    }

    [Fact]
    public void 早于视频首帧的音轨跳过开头而不是延后播放()
    {
        using var session = new TempSession();
        session.WriteVideo();
        session.WriteWav("media/system-audio.wav", seconds: 2);
        session.WriteManifest(
            duration: 3,
            systemAudio: "media/system-audio.wav",
            screenStart: 0.5,
            pointerStart: 0.1,
            systemAudioStart: 0.2);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);

        Assert.Equal(0, project.Media.SystemAudio!.StartOffset, precision: 6);
        Assert.Equal(0.3, project.Media.SystemAudio.SourceStartTime, precision: 6);
        Assert.Equal(0.4, project.Media.PointerEvents!.SourceStartTime, precision: 6);
    }

    [Fact]
    public void 旧清单没有屏幕起点时保持原有偏移()
    {
        using var session = new TempSession();
        session.WriteVideo();
        session.WriteWav("media/system-audio.wav", seconds: 2);
        session.WriteManifest(
            duration: 3,
            systemAudio: "media/system-audio.wav");

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);

        Assert.Equal(0.05, project.Media.SystemAudio!.StartOffset, precision: 6);
    }

    [Fact]
    public void 首次打开会话生成工程并记录音轨时长()
    {
        using var session = new TempSession();
        session.WriteVideo();
        session.WriteWav("media/system-audio.wav", seconds: 1.5);
        session.WriteWav("media/microphone.wav", seconds: 0);
        session.WriteManifest(
            duration: 4,
            systemAudio: "media/system-audio.wav",
            microphone: "media/microphone.wav");

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);

        Assert.Equal(4, project.SourceDuration);
        Assert.True(project.Timeline.SourceSequence.IsFullRecording);
        Assert.NotNull(project.Media.SystemAudio);
        Assert.Equal(1.5, project.Media.SystemAudio!.Duration!.Value, precision: 2);
        // WASAPI 回环没有采到声音时只留下空 WAV，不应进入时间线。
        Assert.Null(project.Media.Microphone);
        Assert.True(File.Exists(Path.Combine(session.Path, "project.json")));
    }

    [Fact]
    public void 已有工程文件优先于会话清单()
    {
        using var session = new TempSession();
        session.WriteVideo();
        session.WriteManifest(duration: 4);

        EditorProject saved = EditorProject.Create(
            "手动标题",
            DateTimeOffset.Now,
            new CaptureConfiguration(),
            new EditorMediaManifest(
                new EditorMediaReference("media/screen-0001.mp4", duration: 6)));
        EditorProjectJson.Save(
            Path.Combine(session.Path, "project.json"),
            saved);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);

        Assert.Equal("手动标题", project.Title);
        Assert.Equal(6, project.SourceDuration);
    }

    [Fact]
    public void 缺少会话清单时拒绝打开()
    {
        using var session = new TempSession();
        session.WriteVideo();

        Assert.Throws<FileNotFoundException>(
            () => SessionProjectStore.LoadOrCreate(session.Path));
    }

    [Fact]
    public void 找不到屏幕视频时拒绝打开()
    {
        using var session = new TempSession();
        session.WriteManifest(duration: 4);

        Assert.Throws<FileNotFoundException>(
            () => SessionProjectStore.LoadOrCreate(session.Path));
    }

    [Fact]
    public void 会话清单中的标记写入工程()
    {
        using var session = new TempSession();
        session.WriteVideo();
        Guid markerId = Guid.NewGuid();
        session.WriteManifest(
            duration: 4,
            markers: [new RecordingMarker(markerId, 1.25, 1)]);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);

        RecordingMarker marker = Assert.Single(project.RecordingMarkers);
        Assert.Equal(markerId, marker.Id);
        Assert.Equal(1.25, marker.SourceTime);
    }

    private sealed class TempSession : IDisposable
    {
        public TempSession()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"dogsc-session-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void WriteVideo(string relativePath = "media/screen-0001.mp4")
        {
            string fullPath = System.IO.Path.Combine(Path, relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
            File.WriteAllBytes(fullPath, [0, 0, 0, 24, 0x66, 0x74, 0x79, 0x70]);
        }

        public void WriteWav(string relativePath, double seconds)
        {
            string fullPath = System.IO.Path.Combine(Path, relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
            var format = new WaveFormat(16_000, 16, 1);
            using var writer = new WaveFileWriter(fullPath, format);
            if (seconds <= 0)
            {
                return;
            }

            int sampleCount = (int)Math.Round(format.SampleRate * seconds);
            writer.Write(new byte[sampleCount * 2], 0, sampleCount * 2);
        }

        public void WriteManifest(
            double duration,
            string? systemAudio = null,
            string? microphone = null,
            IReadOnlyList<RecordingMarker>? markers = null,
            double? screenStart = null,
            double pointerStart = 0.01,
            double systemAudioStart = 0.05)
        {
            var manifest = new RecordingSessionManifest
            {
                Title = "会话测试",
                CreatedAt = new DateTimeOffset(
                    2026,
                    11,
                    16,
                    10,
                    0,
                    0,
                    TimeSpan.FromHours(8)),
                Capture = new CaptureConfiguration(recordsSystemAudio: systemAudio is not null),
                Target = new RecordingTargetDescriptor
                {
                    Kind = "display",
                    Id = 1,
                    Name = "显示器 1",
                    Bounds = new RecordingBounds
                    {
                        X = 0,
                        Y = 0,
                        Width = 1920,
                        Height = 1080,
                    },
                },
                Media = new RecordingMediaFiles
                {
                    Screen = "media/screen-0001.mp4",
                    SystemAudio = systemAudio,
                    Microphone = microphone,
                    PointerEvents = "events/pointer.jsonl",
                },
                Tracks = new RecordingTrackOffsets
                {
                    ScreenStart = screenStart,
                    SystemAudioStart = systemAudio is null ? null : systemAudioStart,
                    MicrophoneStart = microphone is null ? null : 0.08,
                    PointerStart = pointerStart,
                },
                Duration = duration,
                RecordingMarkers = markers ?? [],
            };

            File.WriteAllText(
                System.IO.Path.Combine(Path, "session.json"),
                JsonSerializer.Serialize(manifest, ProjectJson.IndentedOptions));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch
            {
                // 测试清理失败不影响断言。
            }
        }
    }
}
