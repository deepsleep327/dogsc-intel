using System.Runtime.InteropServices;
using DogSC.Capture.Encoding;
using Vortice.MediaFoundation;

namespace DogSC.Capture.Export;

/// <summary>
/// 用 Media Foundation Source Reader 解码主录屏，并把帧转换成自上而下的 BGRA。
/// 每个剪切段只定位一次，随后顺序读取；倍速产生的跳帧在读取循环里丢弃。
/// </summary>
public sealed class Mp4VideoFrameReader : IDisposable
{
    private readonly IMFSourceReader _reader;
    private readonly int _frameBytes;
    private readonly byte[] _blackFrame;

    private Guid _segmentId = Guid.Empty;
    private byte[]? _current;
    private byte[]? _next;
    private byte[]? _scratch;
    private long _nextTimestamp;
    private bool _endOfStream;
    private bool _disposed;

    public Mp4VideoFrameReader(
        string path,
        int targetWidth = 0,
        int targetHeight = 0)
    {
        MediaFoundationRuntime.Acquire();
        IMFSourceReader? reader = null;
        try
        {
            using IMFAttributes attributes = MediaFactory.MFCreateAttributes(1);
            bool wantsScale = targetWidth > 0 && targetHeight > 0;
            attributes.Set(
                wantsScale
                    ? SourceReaderAttributeKeys.EnableAdvancedVideoProcessing
                    : SourceReaderAttributeKeys.EnableVideoProcessing,
                true).CheckError();

            reader = MediaFactory.MFCreateSourceReaderFromURL(path, attributes);
            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

            using IMFMediaType requested = MediaFactory.MFCreateMediaType();
            requested.Set(
                MediaTypeAttributeKeys.MajorType,
                MediaTypeGuids.Video).CheckError();
            requested.Set(
                MediaTypeAttributeKeys.Subtype,
                VideoFormatGuids.Rgb32).CheckError();
            if (wantsScale)
            {
                requested.Set(
                    MediaTypeAttributeKeys.FrameSize,
                    Pack(targetWidth, targetHeight)).CheckError();
            }

            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, requested);

            using IMFMediaType actual = reader.GetCurrentMediaType(
                SourceReaderIndex.FirstVideoStream);
            ulong frameSize = actual.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            Width = (int)(frameSize >> 32);
            Height = (int)(frameSize & 0xFFFF_FFFF);
            if (Width <= 0 || Height <= 0)
            {
                throw new InvalidOperationException("无法读取视频帧尺寸。");
            }

            int stride = Width * 4;
            try
            {
                int reported = unchecked(
                    (int)actual.GetUInt32(MediaTypeAttributeKeys.DefaultStride));
                if (reported != 0 && Math.Abs(reported) >= Width * 4)
                {
                    stride = reported;
                }
            }
            catch
            {
                // 没有步长属性时按紧凑排列处理。
            }

            BottomUp = stride < 0;
            Stride = Math.Abs(stride);
            _frameBytes = Width * Height * 4;
            _blackFrame = new byte[_frameBytes];
            for (int index = 0; index < _blackFrame.Length; index += 4)
            {
                _blackFrame[index + 3] = 0xFF;
            }

            _reader = reader;
        }
        catch
        {
            reader?.Dispose();
            MediaFoundationRuntime.Release();
            throw;
        }
    }

    public int Width { get; }

    public int Height { get; }

    private int Stride { get; }

    private bool BottomUp { get; }

    /// <summary>只探测源画面尺寸；用于按预设计算目标尺寸。</summary>
    public static (int Width, int Height) ProbeDimensions(string path)
    {
        using var reader = new Mp4VideoFrameReader(path);
        return (reader.Width, reader.Height);
    }

    private static ulong Pack(int high, int low) =>
        ((ulong)(uint)high << 32) | (uint)low;

    /// <summary>进入一个保留片段：只在片段切换时真正定位。</summary>
    public void BeginSegment(Guid segmentId, double sourceStartSeconds)
    {
        if (_segmentId == segmentId)
        {
            return;
        }

        _segmentId = segmentId;
        _current = null;
        _next = null;
        _endOfStream = false;

        long timestamp = Math.Max(
            0,
            (long)Math.Round(sourceStartSeconds * 10_000_000));
        _reader.SetCurrentPosition(timestamp);
    }

    /// <summary>
    /// 取源时间对应的画面：优先使用不晚于目标的最近一帧；
    /// 片段起点之前没有可用帧时使用第一帧。
    /// </summary>
    public byte[] FrameAt(double sourceSeconds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long target = Math.Max(
            0,
            (long)Math.Round(sourceSeconds * 10_000_000));

        while (_next is null && !_endOfStream)
        {
            ReadNext();
        }

        while (_next is not null && _nextTimestamp <= target)
        {
            _scratch = _current;
            _current = _next;
            _next = null;
            if (!_endOfStream)
            {
                ReadNext();
            }
        }

        return _current ?? _next ?? _blackFrame;
    }

    private void ReadNext()
    {
        if (_endOfStream)
        {
            return;
        }

        int attempts = 0;
        while (true)
        {
            if (++attempts > 1000)
            {
                _endOfStream = true;
                return;
            }

            IMFSample? sample = _reader.ReadSample(
                SourceReaderIndex.FirstVideoStream,
                SourceReaderControlFlag.None,
                out _,
                out SourceReaderFlag flags,
                out long timestamp);

            if ((flags & SourceReaderFlag.EndOfStream) != 0)
            {
                sample?.Dispose();
                _endOfStream = true;
                return;
            }

            if (sample is null)
            {
                // 流间隙或待处理事件；继续等待下一帧。
                if ((flags & SourceReaderFlag.Error) != 0)
                {
                    _endOfStream = true;
                    return;
                }

                continue;
            }

            try
            {
                byte[] frame = _scratch ?? new byte[_frameBytes];
                _scratch = null;
                CopySampleInto(sample, frame);
                _next = frame;
                _nextTimestamp = timestamp;
            }
            finally
            {
                sample.Dispose();
            }

            return;
        }
    }

    private void CopySampleInto(IMFSample sample, byte[] frame)
    {
        using IMFMediaBuffer buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out IntPtr source, out _, out int currentLength);
        try
        {
            for (int row = 0; row < Height; row++)
            {
                int sourceRow = BottomUp ? Height - 1 - row : row;
                long offset = (long)sourceRow * Stride;
                if (offset + Width * 4 > currentLength)
                {
                    break;
                }

                Marshal.Copy(
                    source + (int)offset,
                    frame,
                    row * Width * 4,
                    Width * 4);
            }
        }
        finally
        {
            buffer.Unlock();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _reader.Dispose();
        MediaFoundationRuntime.Release();
    }
}
