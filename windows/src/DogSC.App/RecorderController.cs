using DogSC.Capture.Recording;
using DogSC.Core.Project;

namespace DogSC.App;

/// <summary>录制会话的应用层持有者，负责把阻塞的启动/收尾移出 UI 线程。</summary>
public sealed class RecorderController
{
    private RecordingSession? _session;

    public event Action<RecordingMarker>? MarkerAdded;

    public bool IsRecording => _session is not null;

    public double ElapsedSeconds => _session?.ElapsedSeconds ?? 0;

    public async Task StartAsync(RecordingOptions options)
    {
        RecordingSession session = await Task.Run(() => RecordingSession.Start(options)).ConfigureAwait(false);
        session.MarkerAdded += marker => MarkerAdded?.Invoke(marker);
        _session = session;
    }

    public async Task<RecordingResult?> StopAsync()
    {
        RecordingSession? session = _session;
        _session = null;
        if (session is null)
        {
            return null;
        }

        return await Task.Run(session.Stop).ConfigureAwait(false);
    }

    public RecordingMarker? AddMarker() => _session?.AddMarker();
}
