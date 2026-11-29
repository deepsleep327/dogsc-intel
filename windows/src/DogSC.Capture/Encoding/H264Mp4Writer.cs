using System.Runtime.InteropServices;
using DogSC.Core.Project;
using Vortice.MediaFoundation;

namespace DogSC.Capture.Encoding;

/// <summary>Media Foundation 的进程级引用计数生命周期。</summary>
internal static class MediaFoundationRuntime
{
    private static readonly object Gate = new();
    private static int _referenceCount;

    public static void Acquire()
    {
        lock (Gate)
        {
            if (_referenceCount++ == 0)
            {
                try
                {
                    MediaFactory.MFStartup(false).CheckError();
                }
                catch
                {
                    // 初始化失败必须回滚计数，否则后续 Acquire 永远跳过初始化，
                    // 整个进程的录制/导出都不可恢复地失败。
                    _referenceCount--;
                    throw;
                }
            }
        }
    }

    public static void Release()
    {
        lock (Gate)
        {
            if (_referenceCount > 0 && --_referenceCount == 0)
            {
                MediaFactory.MFShutdown();
            }
        }
    }
}

/// <summary>
/// 用 Media Foundation Sink Writer 把 RGB32 帧压成 H.264/H.265 MP4
/// （HEVC 需要系统带硬件编码器；不可用时构造会抛错，由调用方回退）。
/// 时间戳沿用采集帧的真实 PTS，导出阶段再做恒定帧率处理。
/// </summary>
public sealed class H264Mp4Writer : IDisposable
{
    private readonly IMFSinkWriter _writer;
    private readonly int _streamIndex;
    private readonly int _fps;
    private readonly long _fallbackDuration;
    private long _lastTimestamp = -1;
    private bool _disposed;

    public H264Mp4Writer(
        string outputPath,
        int width,
        int height,
        int fps,
        CaptureCodec codec = CaptureCodec.H264)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "编码宽高必须为正数。");
        }

        Width = width % 2 == 0 ? width : width - 1;
        Height = height % 2 == 0 ? height : height - 1;
        _fps = Math.Clamp(fps, 1, 120);
        _fallbackDuration = Math.Max(10_000_000L / _fps, 1);

        MediaFoundationRuntime.Acquire();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

            using IMFMediaType outputType = MediaFactory.MFCreateMediaType();
            outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
            outputType.Set(
                MediaTypeAttributeKeys.Subtype,
                codec == CaptureCodec.Hevc ? VideoFormatGuids.Hevc : VideoFormatGuids.H264).CheckError();
            outputType.Set(MediaTypeAttributeKeys.AvgBitrate, EstimateBitrate(Width, Height, _fps)).CheckError();
            outputType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u).CheckError();
            outputType.Set(MediaTypeAttributeKeys.FrameSize, Pack(Width, Height)).CheckError();
            outputType.Set(MediaTypeAttributeKeys.FrameRate, Pack(_fps, 1)).CheckError();
            outputType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1)).CheckError();

            _writer = MediaFactory.MFCreateSinkWriterFromURL(outputPath, null!, null!);
            try
            {
                _streamIndex = _writer.AddStream(outputType);

                using IMFMediaType inputType = MediaFactory.MFCreateMediaType();
                inputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
                inputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32).CheckError();
                inputType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u).CheckError();
                inputType.Set(MediaTypeAttributeKeys.FrameSize, Pack(Width, Height)).CheckError();
                inputType.Set(MediaTypeAttributeKeys.FrameRate, Pack(_fps, 1)).CheckError();
                inputType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1)).CheckError();
                // 正步长表示自上而下的图像，与采集纹理的排列一致。
                inputType.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(Width * 4)).CheckError();

                _writer.SetInputMediaType(_streamIndex, inputType, null!);
                _writer.BeginWriting();
            }
            catch
            {
                _writer.Dispose();
                throw;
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

    public long FrameCount { get; private set; }

    public TimeSpan Elapsed => TimeSpan.FromTicks(Math.Max(_lastTimestamp, 0));

    public void WriteFrame(byte[] bgra, int width, int height, long timestamp100ns)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (width != Width || height != Height)
        {
            throw new ArgumentException($"帧尺寸 {width}×{height} 与编码器 {Width}×{Height} 不一致。");
        }

        int length = Width * Height * 4;
        if (bgra.Length < length)
        {
            throw new ArgumentException("帧缓冲区小于编码所需大小。", nameof(bgra));
        }

        if (timestamp100ns <= _lastTimestamp)
        {
            timestamp100ns = _lastTimestamp + 1;
        }

        long duration = _lastTimestamp < 0 ? _fallbackDuration : timestamp100ns - _lastTimestamp;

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
        sample.SampleTime = timestamp100ns;
        sample.SampleDuration = duration;

        _writer.WriteSample(_streamIndex, sample);
        _lastTimestamp = timestamp100ns;
        FrameCount++;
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
