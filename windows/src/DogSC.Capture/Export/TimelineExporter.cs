using DogSC.Core.Editor;
using DogSC.Core.Export;
using DogSC.Core.Media;
using DogSC.Core.Project;

namespace DogSC.Capture.Export;

public sealed record ExportProgress(double Fraction, int FrameIndex, int TotalFrames);

public sealed record ExportResult(
    string OutputPath,
    int Width,
    int Height,
    int FrameRate,
    double Duration,
    int FrameCount,
    bool HasAudio,
    bool HasPointer,
    bool HasZoom,
    bool QualityVbr,
    int VideoBitrate,
    long FileSize);

/// <summary>
/// 把编辑后的工程重编码为单个 MP4：按 <see cref="ExportPlan"/> 逐帧取样视频，
/// 同时按时间线混音系统声音与麦克风，最后原子地落到目标路径。
/// </summary>
public static class TimelineExporter
{
    private const int AudioSampleRate = ExportMp4Writer.AudioSampleRate;

    public static ExportResult Export(
        EditorProject project,
        string sessionDirectory,
        string outputPath,
        ExportSettings? settings = null,
        ExportTimeRange? range = null,
        IProgress<ExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        string directory = Path.GetFullPath(sessionDirectory);
        string videoPath = Path.Combine(directory, project.Media.Screen.RelativePath);
        if (!File.Exists(videoPath))
        {
            throw new FileNotFoundException("找不到工程引用的屏幕视频。", videoPath);
        }

        string fullOutput = Path.GetFullPath(outputPath);
        if (!string.Equals(Path.GetExtension(fullOutput), ".mp4", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "视频导出目前只支持 .mp4 容器。",
                nameof(outputPath));
        }

        if (string.Equals(fullOutput, videoPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("导出文件不能覆盖原始录屏。");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullOutput)!);
        string tempPath = Path.Combine(
            Path.GetDirectoryName(fullOutput)!,
            $".{Path.GetFileNameWithoutExtension(fullOutput)}-{Guid.NewGuid():N}.tmp.mp4");

        try
        {
            TimelineMap map = TimelineMap.Create(
                project.Timeline.SourceSequence,
                project.SourceDuration);
            ExportSettings effective = settings ?? project.ExportSettings;
            int frameRate = Math.Clamp((int)effective.FrameRate, 1, 120);
            ExportTimeRange? clampedRange = null;
            if (range is { } requested)
            {
                if (!requested.IsValid)
                {
                    throw new ArgumentOutOfRangeException(nameof(range), "导出区间无效。");
                }

                double start = Math.Clamp(requested.Start, 0, map.OutputDuration);
                double end = Math.Clamp(requested.End, 0, map.OutputDuration);
                if (end - start <= TimelineMap.Epsilon)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(range),
                        "导出区间必须落在时间线内。");
                }

                clampedRange = new ExportTimeRange(start, end);
            }

            var plan = clampedRange is { } exportRange
                ? new ExportPlan(map, frameRate, exportRange.Start, exportRange.End)
                : new ExportPlan(map, frameRate);

            (int sourceWidth, int sourceHeight) =
                Mp4VideoFrameReader.ProbeDimensions(videoPath);
            (int baseWidth, int baseHeight) =
                effective.ResolveSize(sourceWidth, sourceHeight);
            CanvasLayout layout = CanvasLayoutSolver.Solve(
                project.Canvas,
                sourceWidth,
                sourceHeight,
                baseWidth,
                baseHeight);
            bool useCanvas = !layout.IsIdentity;
            int targetWidth = layout.CanvasWidth;
            int targetHeight = layout.CanvasHeight;
            int contentWidth = Math.Max(
                (int)Math.Round(layout.ContentWidth) / 2 * 2,
                2);
            int contentHeight = Math.Max(
                (int)Math.Round(layout.ContentHeight) / 2 * 2,
                2);
            int decodeWidth = useCanvas ? contentWidth : targetWidth;
            int decodeHeight = useCanvas ? contentHeight : targetHeight;
            int videoBitrate = effective.ResolveVideoBitrate(
                targetWidth,
                targetHeight,
                frameRate);

            Mp4VideoFrameReader reader;
            try
            {
                reader = new Mp4VideoFrameReader(
                    videoPath,
                    decodeWidth,
                    decodeHeight);
            }
            catch
            {
                // 源解码器不支持目标尺寸时退回源尺寸，再在 CPU 上缩放。
                reader = new Mp4VideoFrameReader(videoPath);
            }

            using (reader)
            {
                bool needsScale = reader.Width != decodeWidth
                    || reader.Height != decodeHeight;

                using var mixer = new TimelineAudioMixer(project, map, directory);
                IReadOnlyList<PointerEventRecord> pointerEvents =
                    PointerEventStore.Load(directory, project.Media.PointerEvents);
                PointerTrack? pointerTrack = pointerEvents.Count > 0
                    ? PointerTrack.Create(map, pointerEvents)
                    : null;
                ZoomTrack zoomTrack = ZoomTrack.Create(
                    project.Timeline.ZoomClips,
                    map.OutputDuration);
                CanvasComposer? composer = useCanvas
                    ? new CanvasComposer(layout, project.Canvas)
                    : null;
                byte[]? canvasBuffer = composer is not null
                    ? new byte[targetWidth * targetHeight * 4]
                    : null;

                int audioCapacity =
                    ((int)Math.Ceiling(AudioSampleRate / (double)frameRate) + 2) * 2;
                short[] audioBuffer = new short[audioCapacity];
                // 区间导出时音频时间戳从 0 重新计起，混音仍按全局输出时间取样。
                // 用 long 计量绝对样本号：约 12.4 小时以上的录制 int 会溢出为负。
                long audioSampleOffset = AudioSampleAtFrame(plan.FirstFrame, frameRate);

                int writtenFrames;
                bool qualityVbr;
                using (var writer = new ExportMp4Writer(
                           tempPath,
                           targetWidth,
                           targetHeight,
                           frameRate,
                           mixer.HasAudio,
                           videoBitrate,
                           effective.ResolveEncoderQuality()))
                {
                    Guid activeSegmentId = Guid.Empty;
                    for (int index = 0; index < plan.TotalFrames; index++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        ExportFrame? frame = plan.FrameAt(index);
                        if (frame is null)
                        {
                            break;
                        }

                        if (frame.Value.SegmentId != activeSegmentId)
                        {
                            ResolvedRecordingSegment segment =
                                map.SegmentForId(frame.Value.SegmentId)
                                ?? throw new TimelineMapException(
                                    TimelineMapErrorKind.InvalidSegment,
                                    "导出帧引用了不存在的主片段。",
                                    frame.Value.SegmentId);
                            reader.BeginSegment(segment.Id, segment.SourceStart);
                            activeSegmentId = segment.Id;
                        }

                        byte[] bgra = reader.FrameAt(frame.Value.SourceTime);
                        if (needsScale)
                        {
                            bgra = BgraScaler.Scale(
                                bgra,
                                reader.Width,
                                reader.Height,
                                decodeWidth,
                                decodeHeight);
                        }

                        ZoomState zoom = zoomTrack.Evaluate(frame.Value.OutputTime);
                        if (!zoom.IsIdentity)
                        {
                            bgra = BgraZoomRenderer.Apply(
                                bgra,
                                decodeWidth,
                                decodeHeight,
                                zoom.Scale,
                                zoom.Focus);
                        }

                        if (pointerTrack is not null
                            && pointerTrack.Evaluate(
                                frame.Value.OutputTime,
                                project.Cursor.TimeOffsetSeconds,
                                project.Cursor.HideWhenIdle,
                                project.Cursor.IdleDelay) is { } pointer
                            && TransformPointer(pointer, zoom) is { } adjusted)
                        {
                            // 没做缩放时 bgra 可能直接指向解码器的复用缓冲；
                            // 光标是原地绘制，必须先复制，避免同一源帧被
                            // 多个输出帧重复叠加光标/点击波纹。
                            if (!needsScale && zoom.IsIdentity)
                            {
                                bgra = (byte[])bgra.Clone();
                            }

                            // 画布模式下光标画在内容帧上，随圆角一起裁切。
                            CursorRenderer.Draw(
                                bgra,
                                decodeWidth,
                                decodeHeight,
                                adjusted,
                                zoom.Scale,
                                project.Cursor);
                        }

                        if (composer is not null)
                        {
                            composer.ComposeInto(
                                bgra,
                                decodeWidth,
                                decodeHeight,
                                canvasBuffer!,
                                project.Canvas.Mockup);
                            bgra = canvasBuffer!;
                        }

                        long videoTime = TimestampAtFrame(index, frameRate);
                        long videoEnd = TimestampAtFrame(index + 1, frameRate);
                        writer.WriteVideoFrame(bgra, videoTime, videoEnd - videoTime);

                        if (mixer.HasAudio)
                        {
                            long globalSampleStart = AudioSampleAtFrame(
                                plan.FirstFrame + index,
                                frameRate);
                            long sampleStart = globalSampleStart - audioSampleOffset;
                            long sampleEnd = AudioSampleAtFrame(
                                plan.FirstFrame + index + 1,
                                frameRate)
                                - audioSampleOffset;
                            int sampleCount = (int)(sampleEnd - sampleStart);
                            if (sampleCount > 0)
                            {
                                mixer.FillSamples(
                                    globalSampleStart / (double)AudioSampleRate,
                                    sampleCount,
                                    audioBuffer);
                                long audioTime = TimestampAtSample(sampleStart);
                                long audioEnd = TimestampAtSample(sampleEnd);
                                writer.WriteAudio(
                                    audioBuffer,
                                    sampleCount * ExportMp4Writer.AudioChannels,
                                    audioTime,
                                    audioEnd - audioTime);
                            }
                        }

                        if (index % 4 == 0 || index == plan.TotalFrames - 1)
                        {
                            progress?.Report(new ExportProgress(
                                (index + 1) / (double)plan.TotalFrames,
                                index + 1,
                                plan.TotalFrames));
                        }
                    }

                    writtenFrames = writer.FrameCount;
                    qualityVbr = writer.UsesQualityVbr;
                    if (writtenFrames == 0)
                    {
                        throw new InvalidOperationException("时间线中没有可导出的画面。");
                    }
                }

                File.Move(tempPath, fullOutput, overwrite: true);
                long fileSize = new FileInfo(fullOutput).Length;
                return new ExportResult(
                    fullOutput,
                    targetWidth,
                    targetHeight,
                    frameRate,
                    writtenFrames / (double)frameRate,
                    writtenFrames,
                    mixer.HasAudio,
                    pointerTrack?.HasPointer ?? false,
                    zoomTrack.HasZoom,
                    qualityVbr,
                    videoBitrate,
                    fileSize);
            }
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static PointerSample? TransformPointer(
        PointerSample sample,
        ZoomState zoom)
    {
        if (zoom.IsIdentity)
        {
            return sample;
        }

        ZoomCrop crop = ZoomCrop.For(zoom.Scale, zoom.Focus);
        NormalizedPoint? location = TransformPoint(sample.Location, crop);
        if (location is null)
        {
            return null;
        }

        NormalizedPoint? click = sample.ClickLocation is { } clickLocation
            ? TransformPoint(clickLocation, crop)
            : null;
        return new PointerSample(location.Value, click, sample.ClickProgress);
    }

    private static NormalizedPoint? TransformPoint(
        NormalizedPoint point,
        ZoomCrop crop)
    {
        if (!crop.Contains(point))
        {
            return null;
        }

        return crop.MapPoint(point);
    }

    private static long TimestampAtFrame(int frameIndex, int frameRate) =>
        (long)Math.Round(frameIndex * 10_000_000.0 / frameRate);

    private static long AudioSampleAtFrame(long frameIndex, int frameRate) =>
        (long)Math.Round(frameIndex * (double)AudioSampleRate / frameRate);

    private static long TimestampAtSample(long sampleIndex) =>
        (long)Math.Round(sampleIndex * 10_000_000.0 / AudioSampleRate);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 清理失败不能掩盖原始导出错误。
        }
    }
}
