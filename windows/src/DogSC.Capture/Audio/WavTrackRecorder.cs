using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DogSC.Capture.Audio;

/// <summary>
/// 一路 WAV 音频轨。系统声音走 WASAPI loopback，麦克风走默认采集设备。
/// 每路独立成文件，导出阶段再与视频混流。
/// </summary>
public sealed class WavTrackRecorder : IDisposable
{
    private readonly IWaveIn _capture;
    private readonly WaveFileWriter _writer;
    private readonly ManualResetEventSlim _stopped = new(false);
    private readonly object _gate = new();
    private bool _disposed;

    private WavTrackRecorder(IWaveIn capture, WaveFileWriter writer)
    {
        _capture = capture;
        _writer = writer;
        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
    }

    public string Path { get; private init; } = string.Empty;

    public bool IsLoopback { get; private init; }

    public long BytesWritten { get; private set; }

    public WaveFormat WaveFormat => _capture.WaveFormat;

    public static WavTrackRecorder StartSystemAudio(string outputPath)
    {
        var capture = new WasapiLoopbackCapture();
        return StartCore(capture, outputPath, isLoopback: true);
    }

    public static WavTrackRecorder StartMicrophone(string outputPath)
    {
        var capture = new WasapiCapture();
        return StartCore(capture, outputPath, isLoopback: false);
    }

    private static WavTrackRecorder StartCore(IWaveIn capture, string outputPath, bool isLoopback)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(outputPath))!);
        WaveFileWriter writer;
        try
        {
            writer = new WaveFileWriter(outputPath, capture.WaveFormat);
        }
        catch
        {
            // writer 构造失败时 capture 还没人接管，必须就地释放。
            capture.Dispose();
            throw;
        }

        var recorder = new WavTrackRecorder(capture, writer)
        {
            Path = outputPath,
            IsLoopback = isLoopback,
        };

        try
        {
            capture.StartRecording();
            return recorder;
        }
        catch
        {
            recorder.Dispose();
            throw;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs args)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _writer.Write(args.Buffer, 0, args.BytesRecorded);
            BytesWritten += args.BytesRecorded;
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args)
    {
        _stopped.Set();
    }

    public void Stop()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _capture.StopRecording();
            _stopped.Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // 设备被拔出时停止可能抛错；仍然要关闭文件。
        }

        Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _capture.DataAvailable -= OnDataAvailable;
        _capture.RecordingStopped -= OnRecordingStopped;
        try { _capture.Dispose(); } catch { }
        _writer.Dispose();
        _stopped.Dispose();
    }
}
