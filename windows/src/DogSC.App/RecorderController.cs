using DogSC.Capture.Recording;
using DogSC.Core.Project;

namespace DogSC.App;

/// <summary>录制会话的应用层持有者，负责把阻塞的启动/收尾移出 UI 线程。</summary>
public sealed class RecorderController
{
    private RecordingSession? _session;
    private Task<RecordingResult?>? _stopTask;

    public event Action<RecordingMarker>? MarkerAdded;

    public bool IsRecording => _session is not null;

    public double ElapsedSeconds => _session?.ElapsedSeconds ?? 0;

    public async Task StartAsync(RecordingOptions options)
    {
        RecordingSession session = await Task.Run(() => RecordingSession.Start(options)).ConfigureAwait(false);
        session.MarkerAdded += marker => MarkerAdded?.Invoke(marker);
        _session = session;
        _stopTask = null;
    }

    public async Task<RecordingResult?> StopAsync()
    {
        // 已有收尾在跑（例如刚点过“结束”又点“退出”）时等待同一次收尾，
        // 避免进程提前退出截断录制文件。
        if (_stopTask is { IsCompleted: false } pending)
        {
            return await pending.ConfigureAwait(false);
        }

        RecordingSession? session = _session;
        _session = null;
        if (session is null)
        {
            return null;
        }

        _stopTask = Task.Run(() => (RecordingResult?)session.Stop);
        try
        {
            return await _stopTask.ConfigureAwait(false);
        }
        finally
        {
            _stopTask = null;
        }
    }

    public RecordingMarker? AddMarker() => _session?.AddMarker();
}
