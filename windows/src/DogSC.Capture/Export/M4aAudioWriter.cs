using System.Runtime.InteropServices;
using DogSC.Capture.Encoding;
using Vortice.MediaFoundation;

namespace DogSC.Capture.Export;

/// <summary>
/// 仅音频导出写入器：AAC 192kbps 写入 .m4a 容器。
/// 参数与导出 MP4 的音频流完全一致，预览与导出听感一致。
/// </summary>
public sealed class M4aAudioWriter : IDisposable
{
    public const int AudioSampleRate = ExportMp4Writer.AudioSampleRate;

    public const int AudioChannels = ExportMp4Writer.AudioChannels;

    private readonly IMFSinkWriter _writer;
    private readonly int _stream;
    private long _writtenFrames;
    private bool _disposed;

    public M4aAudioWriter(string outputPath)
    {
        MediaFoundationRuntime.Acquire();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
            using IMFAttributes sinkAttributes = MediaFactory.MFCreateAttributes(1);
            sinkAttributes.Set(SinkWriterAttributeKeys.DisableThrottling, true).CheckError();
            _writer = MediaFactory.MFCreateSinkWriterFromURL(
                outputPath,
                null!,
                sinkAttributes);
            try
            {
                _stream = ExportMp4Writer.AddAudioStreamTo(_writer);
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

    public long WrittenFrames => _writtenFrames;

    /// <summary>写入一段 16 位交错 PCM；sampleCount 为左右声道合计的 short 数量。</summary>
    public void WritePcm(short[] samples, int sampleCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (sampleCount <= 0 || sampleCount > samples.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleCount));
        }

        long timestamp = TimestampAtSample(_writtenFrames);
        long duration = TimestampAtSample(_writtenFrames + sampleCount / AudioChannels)
            - timestamp;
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
        sample.SampleDuration = duration > 0 ? duration : 1;

        _writer.WriteSample(_stream, sample);
        _writtenFrames += sampleCount / AudioChannels;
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

    private static long TimestampAtSample(long sampleIndex) =>
        (long)Math.Round(sampleIndex * 10_000_000.0 / AudioSampleRate);
}
