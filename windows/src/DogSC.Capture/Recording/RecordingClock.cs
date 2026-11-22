using System.Diagnostics;

namespace DogSC.Capture.Recording;

/// <summary>录制主时钟，所有轨道时间戳都以它的秒数为准。</summary>
public sealed class RecordingClock
{
    private readonly Stopwatch _stopwatch = new();

    public void Start() => _stopwatch.Start();

    public void Stop() => _stopwatch.Stop();

    public double ElapsedSeconds => _stopwatch.Elapsed.TotalSeconds;

    public TimeSpan Elapsed => _stopwatch.Elapsed;
}
