using System.Text.Json;
using DogSC.Capture.Editor;
using DogSC.Capture.Encoding;
using DogSC.Capture.Export;
using DogSC.Capture.Recording;
using DogSC.Core.Editor;
using DogSC.Core.Export;
using DogSC.Core.Media;
using DogSC.Core.Project;
using DogSC.Core.Serialization;
using NAudio.Wave;
using Xunit;

namespace DogSC.Capture.Tests;

public class TimelineExporterTests
{
    [Fact]
    public void 导出剪切变速与混音后的MP4()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 2, width: 160, height: 120, fps: 30);
        session.WriteSineWav("media/system-audio.wav", seconds: 2);
        session.WriteManifest(duration: 2, systemAudio: "media/system-audio.wav");

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        Guid rightId = Guid.NewGuid();
        SourceSequence split = TimelineEditing.Split(
            project.Timeline.SourceSequence,
            1,
            rightId,
            project.SourceDuration);
        project = project.WithSourceSequence(
            TimelineEditing.SetPlaybackRate(split, rightId, 2, project.SourceDuration));

        string output = Path.Combine(session.Path, "exports", "result.mp4");
        ExportResult result = TimelineExporter.Export(
            project,
            session.Path,
            output);

        Assert.True(File.Exists(output));
        Assert.True(result.FileSize > 0);
        Assert.True(result.HasAudio);
        Assert.Equal(160, result.Width);
        Assert.Equal(120, result.Height);
        Assert.Equal(30, result.FrameRate);
        Assert.Equal(45, result.FrameCount);
        Assert.Equal(1.5, result.Duration, precision: 3);

        using (var reader = new Mp4VideoFrameReader(output))
        {
            Assert.Equal(160, reader.Width);
            Assert.Equal(120, reader.Height);
            reader.BeginSegment(Guid.NewGuid(), 0);
            byte[] frame = reader.FrameAt(0);
            Assert.Equal(160 * 120 * 4, frame.Length);
        }

        using var audio = new MediaFoundationReader(output);
        Assert.Equal(2, audio.WaveFormat.Channels);
        Assert.InRange(audio.TotalTime.TotalSeconds, 1.35, 1.65);
        Assert.True(MaxAmplitude(audio) > 1_000, "导出的音频不应为静音。");
    }

    [Fact]
    public void 没有音轨时导出纯视频()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 1, width: 96, height: 64, fps: 30);
        session.WriteManifest(duration: 1);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        string output = Path.Combine(session.Path, "exports", "silent.mp4");
        ExportResult result = TimelineExporter.Export(project, session.Path, output);

        Assert.True(File.Exists(output));
        Assert.False(result.HasAudio);
        Assert.Equal(30, result.FrameCount);
        Assert.Equal(1, result.Duration, precision: 3);
    }

    [Fact]
    public void 音频跟随剪切点跳过被删除区间()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 2, width: 96, height: 64, fps: 30);
        session.WriteToneAfterSilence(
            "media/system-audio.wav",
            silenceSeconds: 1,
            toneSeconds: 1);
        session.WriteManifest(duration: 2, systemAudio: "media/system-audio.wav");

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        // 删掉开头 1 秒：输出应直接从有声区间开始。
        project = project.WithSourceSequence(
            TimelineEditing.TrimLeft(
                project.Timeline.SourceSequence,
                TimelineMap.FullRecordingSegmentId,
                1,
                project.SourceDuration));

        string output = Path.Combine(session.Path, "exports", "cut-audio.mp4");
        ExportResult result = TimelineExporter.Export(project, session.Path, output);

        Assert.Equal(30, result.FrameCount);
        using var audio = new MediaFoundationReader(output);
        double first = MaxAmplitudeInRange(audio, 0.25);
        Assert.True(first > 1_000, $"剪切后的开头应为有声区间，实际振幅 {first:F0}。");
    }

    [Fact]
    public void 同时混合系统声音与麦克风()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 1, width: 96, height: 64, fps: 30);
        session.WriteSineWav("media/system-audio.wav", seconds: 1);
        session.WriteSineWav("media/microphone.wav", seconds: 1);
        session.WriteManifest(
            duration: 1,
            systemAudio: "media/system-audio.wav",
            microphone: "media/microphone.wav");

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        string output = Path.Combine(session.Path, "exports", "mixed.mp4");
        ExportResult result = TimelineExporter.Export(project, session.Path, output);

        Assert.True(result.HasAudio);
        using var audio = new MediaFoundationReader(output);
        Assert.True(MaxAmplitude(audio) > 1_000, "双轨混音不应为静音。");
    }

    [Fact]
    public void 麦克风启动偏移在导出中保持()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 1, width: 96, height: 64, fps: 30);
        session.WriteSineWav("media/microphone.wav", seconds: 0.7);
        session.WriteManifest(
            duration: 1,
            microphone: "media/microphone.wav",
            microphoneStart: 0.3);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        string output = Path.Combine(session.Path, "exports", "offset.mp4");
        ExportResult result = TimelineExporter.Export(project, session.Path, output);

        Assert.True(result.HasAudio);
        using var audio = new MediaFoundationReader(output);
        Assert.True(
            MaxAmplitudeInRange(audio, 0.1) < 300,
            "麦克风启动前应保持静音。");
        audio.CurrentTime = TimeSpan.FromSeconds(0.35);
        Assert.True(
            MaxAmplitudeInRange(audio, 0.2) > 1_000,
            "麦克风启动后应有声音。");
    }

    [Fact]
    public void 解码器支持直接输出目标尺寸()
    {
        using var session = new ExportTestSession();
        session.WriteSolidVideo(seconds: 0.5, width: 160, height: 120, fps: 30);
        string video = Path.Combine(session.Path, "media", "screen-0001.mp4");

        using var reader = new Mp4VideoFrameReader(video, 96, 64);

        Assert.Equal(96, reader.Width);
        Assert.Equal(64, reader.Height);
    }

    [Fact]
    public void 缩放片段被渲染进导出画面()
    {
        using var session = new ExportTestSession();
        session.WriteQuadrantVideo(seconds: 2, width: 160, height: 120, fps: 30);
        session.WriteManifest(duration: 2);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path)
            .WithTimeline(
                SourceSequence.CreateFullRecording(),
                [new ZoomClip(Guid.NewGuid(), 0, 2, 2, 0.75, 0.25)]);

        string output = Path.Combine(session.Path, "exports", "zoom.mp4");
        ExportResult result = TimelineExporter.Export(project, session.Path, output);

        Assert.True(result.HasZoom);
        using var reader = new Mp4VideoFrameReader(output);
        reader.BeginSegment(Guid.NewGuid(), 0);
        byte[] frame = reader.FrameAt(1);
        (double red, double green, double blue) = AverageColor(
            frame,
            160,
            120);
        Assert.True(green > red + 50, $"缩放后应以绿色为主，实际 R={red:F0} G={green:F0}。");
        Assert.True(green > blue + 50, $"缩放后应以绿色为主，实际 G={green:F0} B={blue:F0}。");
    }

    [Fact]
    public void 边缘焦点缩放按夹边区域取样()
    {
        using var session = new ExportTestSession();
        session.WriteQuadrantVideo(seconds: 2, width: 160, height: 120, fps: 30);
        session.WriteManifest(duration: 2);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path)
            .WithTimeline(
                SourceSequence.CreateFullRecording(),
                [new ZoomClip(Guid.NewGuid(), 0, 2, 2, 0.05, 0.05)]);

        string output = Path.Combine(session.Path, "exports", "zoom-edge.mp4");
        ExportResult result = TimelineExporter.Export(project, session.Path, output);

        Assert.True(result.HasZoom);
        using var reader = new Mp4VideoFrameReader(output);
        reader.BeginSegment(Guid.NewGuid(), 0);
        byte[] frame = reader.FrameAt(1);
        (double red, double green, double blue) = AverageColor(
            frame,
            160,
            120);
        Assert.True(red > green + 50, $"左上边缘应采到红色区域，实际 R={red:F0} G={green:F0}。");
        Assert.True(red > blue + 50, $"左上边缘应采到红色区域，实际 R={red:F0} B={blue:F0}。");
    }

    private static (double Red, double Green, double Blue) AverageColor(
        byte[] bgra,
        int width,
        int height)
    {
        double red = 0;
        double green = 0;
        double blue = 0;
        int pixels = width * height;
        for (int index = 0; index < pixels * 4; index += 4)
        {
            blue += bgra[index];
            green += bgra[index + 1];
            red += bgra[index + 2];
        }

        return (red / pixels, green / pixels, blue / pixels);
    }

    [Fact]
    public void 导出预设缩放并提升帧率()
    {
        using var session = new ExportTestSession();
        session.WriteSolidVideo(seconds: 1, width: 160, height: 120, fps: 30);
        session.WriteManifest(duration: 1);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        string output = Path.Combine(session.Path, "exports", "preset.mp4");
        ExportResult result = TimelineExporter.Export(
            project,
            session.Path,
            output,
            new ExportSettings(
                OutputFrameRate.Fps60,
                CanvasResolution.FullHD,
                ExportQuality.High));

        Assert.Equal(1440, result.Width);
        Assert.Equal(1080, result.Height);
        Assert.Equal(60, result.FrameRate);
        Assert.Equal(60, result.FrameCount);
        Assert.Equal(1, result.Duration, precision: 3);
        Assert.True(result.VideoBitrate > 0);

        using var reader = new Mp4VideoFrameReader(output);
        Assert.Equal(1440, reader.Width);
        Assert.Equal(1080, reader.Height);
    }

    [Fact]
    public void 指针轨道被烧录进导出画面()
    {
        using var session = new ExportTestSession();
        session.WriteSolidVideo(seconds: 1, width: 160, height: 120, fps: 30);
        session.WritePointerEvents(
        [
            new PointerEventRecord(
                0,
                new NormalizedPoint(0.5, 0.5),
                PointerEventKind.Move),
            new PointerEventRecord(
                1,
                new NormalizedPoint(0.5, 0.5),
                PointerEventKind.Move),
        ]);
        session.WriteManifest(duration: 1);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        string output = Path.Combine(session.Path, "exports", "pointer.mp4");
        ExportResult result = TimelineExporter.Export(project, session.Path, output);

        Assert.True(result.HasPointer);
        using var reader = new Mp4VideoFrameReader(output);
        reader.BeginSegment(Guid.NewGuid(), 0);
        byte[] frame = reader.FrameAt(0.5);
        Assert.True(
            MaxBrightness(
                frame,
                160,
                120,
                left: 75,
                top: 55,
                sampleWidth: 20,
                sampleHeight: 20) > 180,
            "指针位置应出现白色箭头像素。");
    }

    [Fact]
    public void 综合时间线导出包含剪切变速缩放指针与混音()
    {
        using var session = new ExportTestSession();
        session.WriteQuadrantVideo(seconds: 4, width: 320, height: 180, fps: 30);
        session.WriteSineWav("media/system-audio.wav", seconds: 4);
        session.WriteSineWav("media/microphone.wav", seconds: 4);
        session.WritePointerEvents(
        [
            new PointerEventRecord(
                0,
                new NormalizedPoint(0.5, 0.5),
                PointerEventKind.Move),
            new PointerEventRecord(
                4,
                new NormalizedPoint(0.5, 0.5),
                PointerEventKind.Move),
        ]);
        session.WriteManifest(
            duration: 4,
            systemAudio: "media/system-audio.wav",
            microphone: "media/microphone.wav");

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        Guid rightId = Guid.NewGuid();
        SourceSequence sequence = TimelineEditing.SetPlaybackRate(
            TimelineEditing.Split(
                project.Timeline.SourceSequence,
                2,
                rightId,
                project.SourceDuration),
            rightId,
            2,
            project.SourceDuration);
        var zoom = new ZoomClip(
            Guid.NewGuid(),
            0,
            2.8,
            1,
            0.5,
            0.5,
            ZoomEasing.Linear,
            [
                new ZoomKeyframe(0, 1, 0.5, 0.5),
                new ZoomKeyframe(1.3, 3, 0.75, 0.25),
                new ZoomKeyframe(2.6, 1, 0.5, 0.5),
            ]);
        project = project.WithTimeline(sequence, [zoom]);

        string output = Path.Combine(session.Path, "exports", "pipeline.mp4");
        ExportResult result = TimelineExporter.Export(
            project,
            session.Path,
            output,
            new ExportSettings(
                OutputFrameRate.Fps30,
                CanvasResolution.FullHD,
                ExportQuality.High));

        Assert.True(File.Exists(output));
        Assert.Equal(1920, result.Width);
        Assert.Equal(1080, result.Height);
        Assert.Equal(30, result.FrameRate);
        Assert.Equal(90, result.FrameCount);
        Assert.Equal(3, result.Duration, precision: 3);
        Assert.True(result.HasAudio);
        Assert.True(result.HasPointer);
        Assert.True(result.HasZoom);
        Assert.True(result.VideoBitrate > 10_000_000);

        using (var reader = new Mp4VideoFrameReader(output))
        {
            reader.BeginSegment(Guid.NewGuid(), 0);
            byte[] frame = reader.FrameAt(1.3);
            (double red, double green, double blue) = AverageColor(
                frame,
                1920,
                1080);
            Assert.True(green > red + 40, $"关键帧缩放后应以绿色为主，R={red:F0} G={green:F0}。");
            Assert.True(green > blue + 40, $"关键帧缩放后应以绿色为主，G={green:F0} B={blue:F0}。");
        }

        using var audio = new MediaFoundationReader(output);
        Assert.True(MaxAmplitude(audio) > 1_000, "综合时间线导出音频不应为静音。");
    }

    [Fact]
    public void 取消导出会清理临时文件()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 1, width: 160, height: 120, fps: 30);
        session.WriteManifest(duration: 1);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        string output = Path.Combine(session.Path, "exports", "cancel.mp4");
        using var cts = new CancellationTokenSource();
        var progress = new CancelOnFirstProgress(cts);

        Assert.ThrowsAny<OperationCanceledException>(() =>
            TimelineExporter.Export(
                project,
                session.Path,
                output,
                progress: progress,
                cancellationToken: cts.Token));

        Assert.False(File.Exists(output));
        string directory = Path.GetDirectoryName(output)!;
        Assert.Empty(Directory.GetFiles(directory, "*.tmp.mp4"));
    }

    [Fact]
    public void 缺少主录屏时报告明确错误()
    {
        using var session = new ExportTestSession();
        session.WriteSolidVideo(seconds: 1, width: 96, height: 64, fps: 30);
        session.WriteManifest(duration: 1);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        File.Delete(Path.Combine(session.Path, "media", "screen-0001.mp4"));
        string output = Path.Combine(session.Path, "exports", "missing.mp4");

        FileNotFoundException error = Assert.Throws<FileNotFoundException>(
            () => TimelineExporter.Export(project, session.Path, output));

        Assert.Contains("屏幕视频", error.Message);
    }

    private sealed class CancelOnFirstProgress : IProgress<ExportProgress>
    {
        private readonly CancellationTokenSource _cts;

        public CancelOnFirstProgress(CancellationTokenSource cts)
        {
            _cts = cts;
        }

        public void Report(ExportProgress value) => _cts.Cancel();
    }

    [Fact]
    public void 损坏的指针行被跳过()
    {
        using var session = new ExportTestSession();
        session.WriteRawPointerEvents(
            """
            {"time":0,"location":{"x":0.2,"y":0.2},"kind":"move","modifiers":[]}
            { 这不是合法 JSON }
            {"time":0.5,"location":{"x":0.8,"y":0.8},"kind":"leftClick","modifiers":[]}
            """);

        var events = PointerEventStore.Load(session.Path, null);

        Assert.Equal(2, events.Count);
        Assert.Equal(PointerEventKind.LeftClick, events[1].Kind);
    }

    private static int MaxBrightness(
        byte[] bgra,
        int width,
        int height,
        int left,
        int top,
        int sampleWidth,
        int sampleHeight)
    {
        int max = 0;
        int right = Math.Min(left + sampleWidth, width);
        int bottom = Math.Min(top + sampleHeight, height);
        for (int y = Math.Max(top, 0); y < bottom; y++)
        {
            for (int x = Math.Max(left, 0); x < right; x++)
            {
                int offset = (y * width + x) * 4;
                max = Math.Max(max, Math.Max(bgra[offset], Math.Max(
                    bgra[offset + 1],
                    bgra[offset + 2])));
            }
        }

        return max;
    }

    private static double MaxAmplitude(MediaFoundationReader reader)
    {
        WaveFormat format = reader.WaveFormat;
        byte[] buffer = new byte[Math.Max(format.AverageBytesPerSecond, 4096)];
        double max = 0;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            max = Math.Max(max, SampleAmplitude(buffer, read, format));
        }

        return max;
    }

    private static double MaxAmplitudeInRange(
        MediaFoundationReader reader,
        double seconds)
    {
        WaveFormat format = reader.WaveFormat;
        byte[] buffer = new byte[Math.Max(format.AverageBytesPerSecond / 4, 4096)];
        long limit = (long)(format.AverageBytesPerSecond * seconds);
        long total = 0;
        double max = 0;
        while (total < limit)
        {
            int read = reader.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                break;
            }

            max = Math.Max(max, SampleAmplitude(buffer, read, format));
            total += read;
        }

        return max;
    }

    private static double SampleAmplitude(byte[] buffer, int read, WaveFormat format)
    {
        double max = 0;
        if (format.Encoding == WaveFormatEncoding.IeeeFloat
            && format.BitsPerSample == 32)
        {
            for (int index = 0; index + 4 <= read; index += 4)
            {
                max = Math.Max(
                    max,
                    Math.Abs(BitConverter.ToSingle(buffer, index)) * short.MaxValue);
            }
        }
        else if (format.BitsPerSample == 16)
        {
            for (int index = 0; index + 2 <= read; index += 2)
            {
                max = Math.Max(
                    max,
                    Math.Abs((double)BitConverter.ToInt16(buffer, index)));
            }
        }
        else if (format.BitsPerSample == 32)
        {
            for (int index = 0; index + 4 <= read; index += 4)
            {
                max = Math.Max(
                    max,
                    Math.Abs((double)BitConverter.ToInt32(buffer, index)) / 65_536);
            }
        }

        return max;
    }

    private sealed class ExportTestSession : IDisposable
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
}
