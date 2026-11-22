using System.Runtime.InteropServices;
using DogSC.Capture.Encoding;
using Vortice.MediaFoundation;

namespace DogSC.Capture.Export;

/// <summary>
/// 导出用的 MP4 写入器：H.264 视频 + AAC 立体声。
/// 与录制写入器分开，避免实时采集路径被迫持有音频流的额外状态。
/// </summary>
public sealed class ExportMp4Writer : IDisposable
{
    public const int AudioSampleRate = 48_000;

    public const int AudioChannels = 2;

    private static readonly Guid RateControlModeKey =
        new("1c0608e9-370c-4710-8a58-cb6181c42423");

    private static readonly Guid QualityKey =
        new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391");

    private const uint QualityRateControlMode = 3;

    private readonly IMFSinkWriter _writer;
    private readonly int _videoStream;
    private readonly int? _audioStream;
    private readonly long _defaultVideoDuration;
    private long _lastVideoTimestamp = -1;
    private bool _disposed;

    public ExportMp4Writer(
        string outputPath,
        int width,
        int height,
        int fps,
        bool includeAudio,
        int videoBitrate = 0,
        int encoderQuality = -1)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "导出宽高必须为正数。");
        }

        Width = width % 2 == 0 ? width : width - 1;
        Height = height % 2 == 0 ? height : height - 1;
        FrameRate = Math.Clamp(fps, 1, 120);
        _defaultVideoDuration = Math.Max(10_000_000L / FrameRate, 1);

        MediaFoundationRuntime.Acquire();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

            using IMFAttributes sinkAttributes = MediaFactory.MFCreateAttributes(2);
            sinkAttributes.Set(
                SinkWriterAttributeKeys.DisableThrottling,
                true).CheckError();

            IMFAttributes? encoderConfig = null;
            if (encoderQuality >= 0)
            {
                encoderConfig = MediaFactory.MFCreateAttributes(2);
                encoderConfig.Set(
                    RateControlModeKey,
                    QualityRateControlMode).CheckError();
                encoderConfig.Set(
                    QualityKey,
                    (uint)Math.Clamp(encoderQuality, 0, 100)).CheckError();
                sinkAttributes.Set(
                    SinkWriterAttributeKeys.EncoderConfig,
                    encoderConfig).CheckError();
            }

            try
            {
                try
                {
                    _writer = MediaFactory.MFCreateSinkWriterFromURL(
                        outputPath,
                        null!,
                        sinkAttributes);
                    UsesQualityVbr = encoderConfig is not null;
                }
                catch when (encoderConfig is not null)
                {
                    // 质量优先模式并非所有编码器都支持，失败时退回平均码率。
                    sinkAttributes.DeleteItem(
                        SinkWriterAttributeKeys.EncoderConfig);
                    _writer = MediaFactory.MFCreateSinkWriterFromURL(
                        outputPath,
                        null!,
                        sinkAttributes);
                    UsesQualityVbr = false;
                }

                try
                {
                    _videoStream = AddVideoStream(
                        videoBitrate > 0
                            ? videoBitrate
                            : (int)EstimateBitrate(Width, Height, FrameRate));
                    if (includeAudio)
                    {
                        _audioStream = AddAudioStream();
                    }

                    _writer.BeginWriting();
                }
                catch
                {
                    _writer.Dispose();
                    throw;
                }
            }
            finally
            {
                encoderConfig?.Dispose();
            }
        }
        catch
        {
            MediaFoundationRuntime.Release();
            throw;
        }
    }

    public int Width { get; }

    public int Height { get; }

    public int FrameRate { get; }

    public int FrameCount { get; private set; }

    public int AudioSampleFrames { get; private set; }

    /// <summary>编码器是否接受了质量优先 VBR 配置；false 表示已回退到平均码率。</summary>
    public bool UsesQualityVbr { get; private set; }

    private int AddVideoStream(int videoBitrate)
    {
        using IMFMediaType outputType = MediaFactory.MFCreateMediaType();
        outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
        outputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264).CheckError();
        outputType.Set(
            MediaTypeAttributeKeys.AvgBitrate,
            (uint)Math.Clamp(videoBitrate, 1_000_000, 200_000_000)).CheckError();
        outputType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u).CheckError();
        outputType.Set(
            MediaTypeAttributeKeys.FrameSize,
            Pack(Width, Height)).CheckError();
        outputType.Set(
            MediaTypeAttributeKeys.FrameRate,
            Pack(FrameRate, 1)).CheckError();
        outputType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1)).CheckError();

        int stream = _writer.AddStream(outputType);

        using IMFMediaType inputType = MediaFactory.MFCreateMediaType();
        inputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
        inputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32).CheckError();
        inputType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u).CheckError();
        inputType.Set(
            MediaTypeAttributeKeys.FrameSize,
            Pack(Width, Height)).CheckError();
        inputType.Set(
            MediaTypeAttributeKeys.FrameRate,
            Pack(FrameRate, 1)).CheckError();
        inputType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1)).CheckError();
        inputType.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(Width * 4)).CheckError();

        _writer.SetInputMediaType(stream, inputType, null!);
        return stream;
    }

    private int AddAudioStream() => AddAudioStreamTo(_writer);

    /// <summary>
    /// 给任意 Sink Writer 添加 AAC 输出 + PCM 输入的音频流，
    /// 导出 MP4 与仅音频导出共用同一套参数。
    /// </summary>
    internal static int AddAudioStreamTo(IMFSinkWriter writer)
    {
        using IMFMediaType outputType = MediaFactory.MFCreateMediaType();
        outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio).CheckError();
        outputType.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac).CheckError();
        outputType.Set(MediaTypeAttributeKeys.AvgBitrate, 192_000u).CheckError();
        outputType.Set(
            MediaTypeAttributeKeys.AudioSamplesPerSecond,
            (uint)AudioSampleRate).CheckError();
        outputType.Set(
            MediaTypeAttributeKeys.AudioNumChannels,
            (uint)AudioChannels).CheckError();

        int stream = writer.AddStream(outputType);

        using IMFMediaType inputType = MediaFactory.MFCreateMediaType();
        inputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio).CheckError();
        inputType.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm).CheckError();
        inputType.Set(
            MediaTypeAttributeKeys.AudioSamplesPerSecond,
            (uint)AudioSampleRate).CheckError();
        inputType.Set(
            MediaTypeAttributeKeys.AudioNumChannels,
            (uint)AudioChannels).CheckError();
        inputType.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u).CheckError();
        inputType.Set(
            MediaTypeAttributeKeys.AudioBlockAlignment,
            (uint)(AudioChannels * 2)).CheckError();
        inputType.Set(
            MediaTypeAttributeKeys.AudioAvgBytesPerSecond,
            (uint)(AudioSampleRate * AudioChannels * 2)).CheckError();

        writer.SetInputMediaType(stream, inputType, null!);
        return stream;
    }

    public void WriteVideoFrame(byte[] bgra, long timestamp, long duration)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int length = Width * Height * 4;
        if (bgra.Length < length)
        {
            throw new ArgumentException("视频帧缓冲区小于导出所需大小。", nameof(bgra));
        }

        if (timestamp <= _lastVideoTimestamp)
        {
            timestamp = _lastVideoTimestamp + 1;
        }

        if (duration <= 0)
        {
            duration = _defaultVideoDuration;
        }

        using IMFSample sample = MediaFactory.MFCreateSample();
        using IMFMediaBuffer buffer = MediaFactory.MFCreateMemoryBuffer(length);
        buffer.Lock(out IntPtr destination, out _, out _);
        try
        {
            Marshal.Copy(bgra, 0, destination, length);
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.CurrentLength = length;
        sample.AddBuffer(buffer);
        sample.SampleTime = timestamp;
        sample.SampleDuration = duration;

        _writer.WriteSample(_videoStream, sample);
        _lastVideoTimestamp = timestamp;
        FrameCount++;
    }

    /// <summary>写入一段 16 位交错 PCM；sampleCount 为左右声道合计的 short 数量。</summary>
    public void WriteAudio(
        short[] samples,
        int sampleCount,
        long timestamp,
        long duration)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_audioStream is not { } stream)
        {
            return;
        }

        if (sampleCount <= 0 || sampleCount > samples.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleCount));
        }

        int bytes = sampleCount * sizeof(short);
        using IMFSample sample = MediaFactory.MFCreateSample();
        using IMFMediaBuffer buffer = MediaFactory.MFCreateMemoryBuffer(bytes);
        buffer.Lock(out IntPtr destination, out _, out _);
        try
        {
            Marshal.Copy(samples, 0, destination, sampleCount);
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.CurrentLength = bytes;
        sample.AddBuffer(buffer);
        sample.SampleTime = timestamp;
        sample.SampleDuration = duration;

        _writer.WriteSample(stream, sample);
        AudioSampleFrames += sampleCount / AudioChannels;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _writer.Finalize();
        }
        finally
        {
            _writer.Dispose();
            MediaFoundationRuntime.Release();
        }
    }

    private static uint EstimateBitrate(int width, int height, int fps)
    {
        double bitsPerSecond = width * (double)height * fps * 0.12;
        return (uint)Math.Clamp(bitsPerSecond, 4_000_000, 80_000_000);
    }

    private static ulong Pack(int high, int low)
    {
        return ((ulong)(uint)high << 32) | (uint)low;
    }
}
