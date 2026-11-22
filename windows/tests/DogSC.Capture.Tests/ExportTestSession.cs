using System.Text.Json;
using DogSC.Capture.Encoding;
using DogSC.Capture.Recording;
using DogSC.Core.Export;
using DogSC.Core.Media;
using DogSC.Core.Project;
using DogSC.Core.Serialization;
using NAudio.Wave;

namespace DogSC.Capture.Tests;

/// <summary>导出端到端测试共用的录制会话夹具：生成视频、音轨、指针事件与清单。</summary>
internal sealed class ExportTestSession : IDisposable
{
    public ExportTestSession()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"dogsc-export-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void WriteSolidVideo(double seconds, int width, int height, int fps)
    {
        string fullPath = System.IO.Path.Combine(Path, "media", "screen-0001.mp4");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        int frames = Math.Max((int)Math.Round(seconds * fps), 1);
        using var writer = new H264Mp4Writer(fullPath, width, height, fps);
        byte[] bgra = new byte[width * height * 4];
        for (int frame = 0; frame < frames; frame++)
        {
            writer.WriteFrame(bgra, width, height, Timestamp(frame, fps));
        }
    }

    public void WriteQuadrantVideo(double seconds, int width, int height, int fps)
    {
        string fullPath = System.IO.Path.Combine(Path, "media", "screen-0001.mp4");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        int frames = Math.Max((int)Math.Round(seconds * fps), 1);
        using var writer = new H264Mp4Writer(fullPath, width, height, fps);
        byte[] bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width + x) * 4;
                bool right = x >= width / 2;
                bool bottom = y >= height / 2;
                if (!right && !bottom)
                {
                    bgra[offset + 2] = 255;
                }
                else if (right && !bottom)
                {
                    bgra[offset + 1] = 255;
                }
                else if (!right)
                {
                    bgra[offset] = 255;
                }
                else
                {
                    bgra[offset] = 255;
                    bgra[offset + 1] = 255;
                    bgra[offset + 2] = 255;
                }

                bgra[offset + 3] = 255;
            }
        }

        for (int frame = 0; frame < frames; frame++)
        {
            writer.WriteFrame(bgra, width, height, Timestamp(frame, fps));
        }
    }

    public void WritePointerEvents(IReadOnlyList<PointerEventRecord> events)
    {
        string fullPath = System.IO.Path.Combine(Path, "events", "pointer.jsonl");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        File.WriteAllLines(
            fullPath,
            events.Select(item => JsonSerializer.Serialize(
                item,
                ProjectJson.Options)));
    }

    public void WriteRawPointerEvents(string content)
    {
        string fullPath = System.IO.Path.Combine(Path, "events", "pointer.jsonl");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    private static long Timestamp(int frame, int fps) =>
        (long)Math.Round(frame * 10_000_000.0 / fps);

    public void WriteVideo(double seconds, int width, int height, int fps)
    {
        string fullPath = System.IO.Path.Combine(Path, "media", "screen-0001.mp4");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        int frames = Math.Max((int)Math.Round(seconds * fps), 1);
        using var writer = new H264Mp4Writer(fullPath, width, height, fps);
        byte[] bgra = new byte[width * height * 4];
        for (int frame = 0; frame < frames; frame++)
        {
            byte tint = (byte)(frame * 5 % 256);
            for (int index = 0; index < bgra.Length; index += 4)
            {
                bgra[index] = tint;
                bgra[index + 1] = (byte)(255 - tint);
                bgra[index + 2] = 120;
                bgra[index + 3] = 255;
            }

            long timestamp = (long)Math.Round(frame * 10_000_000.0 / fps);
            writer.WriteFrame(bgra, width, height, timestamp);
        }
    }

    public void WriteSineWav(string relativePath, double seconds)
    {
        string fullPath = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        var format = new WaveFormat(48_000, 16, 2);
        using var writer = new WaveFileWriter(fullPath, format);
        int sampleFrames = (int)Math.Round(48_000 * seconds);
        var samples = new short[sampleFrames * 2];
        for (int frame = 0; frame < sampleFrames; frame++)
        {
            short value = (short)(
                Math.Sin(2 * Math.PI * 440 * frame / 48_000.0) * 8_000);
            samples[frame * 2] = value;
            samples[frame * 2 + 1] = value;
        }

        byte[] bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        writer.Write(bytes, 0, bytes.Length);
    }

    public void WriteToneAfterSilence(
        string relativePath,
        double silenceSeconds,
        double toneSeconds)
    {
        string fullPath = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        var format = new WaveFormat(48_000, 16, 2);
        using var writer = new WaveFileWriter(fullPath, format);
        int silenceFrames = (int)Math.Round(48_000 * silenceSeconds);
        int toneFrames = (int)Math.Round(48_000 * toneSeconds);
        var samples = new short[(silenceFrames + toneFrames) * 2];
        for (int frame = 0; frame < toneFrames; frame++)
        {
            short value = (short)(
                Math.Sin(2 * Math.PI * 440 * frame / 48_000.0) * 8_000);
            int target = (silenceFrames + frame) * 2;
            samples[target] = value;
            samples[target + 1] = value;
        }

        byte[] bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        writer.Write(bytes, 0, bytes.Length);
    }

    public void WriteManifest(
        double duration,
        string? systemAudio = null,
        string? microphone = null,
        double systemAudioStart = 0,
        double microphoneStart = 0)
    {
        var manifest = new RecordingSessionManifest
        {
            Title = "导出测试",
            CreatedAt = DateTimeOffset.Now,
            Capture = new CaptureConfiguration(
                captureFrameRate: OutputFrameRate.Fps30,
                captureCodec: CaptureCodec.H264,
                recordsSystemAudio: systemAudio is not null,
                recordsMicrophone: microphone is not null),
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
                SystemAudioStart = systemAudio is null ? null : systemAudioStart,
                MicrophoneStart = microphone is null ? null : microphoneStart,
                PointerStart = 0,
            },
            Duration = duration,
            RecordingMarkers = [],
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
            // 清理失败不影响断言。
        }
    }
}
