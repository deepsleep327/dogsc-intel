using DogSC.Core.Editor;

namespace DogSC.Capture.Export;

public sealed record AudioExportProgress(double Fraction);

public sealed record AudioExportResult(
    string OutputPath,
    double Duration,
    int SampleRate,
    long FileSize);

/// <summary>
/// 把编辑后的时间线导出为仅音频 M4A：混音逻辑与视频导出完全一致
/// （系统声音 + 麦克风、剪切切片、倍速重采样），支持区间导出。
/// </summary>
public static class AudioExporter
{
    private const int AudioSampleRate = M4aAudioWriter.AudioSampleRate;

    public static AudioExportResult Export(
        EditorProject project,
        string sessionDirectory,
        string outputPath,
        ExportTimeRange? range = null,
        IProgress<AudioExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        string directory = Path.GetFullPath(sessionDirectory);
        string fullOutput = Path.GetFullPath(outputPath);
        if (!fullOutput.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase))
        {
            fullOutput += ".m4a";
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullOutput)!);
        string tempPath = Path.Combine(
            Path.GetDirectoryName(fullOutput)!,
            $".{Path.GetFileNameWithoutExtension(fullOutput)}-{Guid.NewGuid():N}.tmp.m4a");

        try
        {
            TimelineMap map = TimelineMap.Create(
                project.Timeline.SourceSequence,
                project.SourceDuration);
            double start = 0;
            double end = map.OutputDuration;
            if (range is { } requested)
            {
                if (!requested.IsValid)
                {
                    throw new ArgumentOutOfRangeException(nameof(range), "导出区间无效。");
                }

                start = Math.Clamp(requested.Start, 0, map.OutputDuration);
                end = Math.Clamp(requested.End, 0, map.OutputDuration);
                if (end - start <= TimelineMap.Epsilon)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(range),
                        "导出区间必须落在时间线内。");
                }
            }

            using var mixer = new TimelineAudioMixer(project, map, directory);
            if (!mixer.HasAudio)
            {
                throw new InvalidOperationException("工程没有可导出的音轨。");
            }

            long totalSamples = (long)Math.Ceiling((end - start) * AudioSampleRate);
            if (totalSamples <= 0)
            {
                throw new InvalidOperationException("导出区间内没有音频内容。");
            }

            int blockSamples = AudioSampleRate;
            short[] buffer = new short[blockSamples * M4aAudioWriter.AudioChannels];
            long writtenSamples = 0;
            using (var writer = new M4aAudioWriter(tempPath))
            {
                while (writtenSamples < totalSamples)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(blockSamples, totalSamples - writtenSamples);
                    mixer.FillSamples(
                        start + writtenSamples / (double)AudioSampleRate,
                        count,
                        buffer);
                    writer.WritePcm(buffer, count * M4aAudioWriter.AudioChannels);
                    writtenSamples += count;
                    progress?.Report(new AudioExportProgress(
                        writtenSamples / (double)totalSamples));
                }
            }

            File.Move(tempPath, fullOutput, overwrite: true);
            long fileSize = new FileInfo(fullOutput).Length;
            return new AudioExportResult(
                fullOutput,
                writtenSamples / (double)AudioSampleRate,
                AudioSampleRate,
                fileSize);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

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
