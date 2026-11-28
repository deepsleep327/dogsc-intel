using DogSC.Capture.Recording;
using DogSC.Core.Project;

namespace DogSC.App;

/// <summary>录制会话的应用层持有者，负责把阻塞的启动/收尾移出 UI 线程。</summary>
public sealed class RecorderController
{
    private readonly object _gate = new();
    private RecordingSession? _session;
    private Task<RecordingSession>? _startTask;
    private Task<RecordingResult?>? _stopTask;
    private bool _stopRequested;

    public event Action<RecordingMarker>? MarkerAdded;

    public bool IsRecording
    {
        get
        {
            lock (_gate)
            {
                return _session is not null;
            }
        }
    }

    /// <summary>启动仍在进行（含启动完成但尚未登记会话的瞬间）。</summary>
    public bool IsStarting
    {
        get
        {
            lock (_gate)
            {
                return _startTask is not null;
            }
        }
    }

    public bool IsBusy => IsRecording || IsStarting;

    public double ElapsedSeconds
    {
        get
        {
            lock (_gate)
            {
                return _session?.ElapsedSeconds ?? 0;
            }
        }
    }

    public async Task StartAsync(RecordingOptions options)
    {
        Task<RecordingSession> startTask = Task.Run(() => RecordingSession.Start(options));
        lock (_gate)
        {
            _startTask = startTask;
            _stopRequested = false;
        }

        RecordingSession session;
        try
        {
            session = await startTask.ConfigureAwait(false);
        }
        catch
        {
            ClearStartTask(startTask);
            throw;
        }

        session.MarkerAdded += marker => MarkerAdded?.Invoke(marker);

        bool stopImmediately;
        Task<RecordingResult?>? pendingStop = null;
        lock (_gate)
        {
            ClearStartTaskLocked(startTask);
            stopImmediately = _stopRequested;
            if (stopImmediately)
            {
                // 关闭流程已经请求停止：由启动方接手收尾，避免会话无人释放。
                if (_stopTask is null || _stopTask.IsCompleted)
                {
                    _stopTask = Task.Run(() => (RecordingResult?)session.Stop());
                }

                pendingStop = _stopTask;
            }
            else
            {
                _session = session;
            }
        }

        if (stopImmediately)
        {
            try
            {
                await pendingStop!.ConfigureAwait(false);
            }
            catch
            {
                // 收尾失败由关闭流程统一忽略，不再向已关闭的窗口抛错。
            }

            throw new OperationCanceledException("录制启动期间已请求停止。");
        }
    }

    public async Task<RecordingResult?> StopAsync()
    {
        Task<RecordingSession>? startTask;
        Task<RecordingResult?>? pending;
        lock (_gate)
        {
            _stopRequested = true;
            startTask = _startTask;
            pending = _stopTask;
        }

        if (startTask is not null)
        {
            RecordingSession started;
            try
            {
                started = await startTask.ConfigureAwait(false);
            }
            catch
            {
                // 启动失败时没有可收尾的会话。
                return null;
            }

            lock (_gate)
            {
                _session = null;
                if (_stopTask is null || _stopTask.IsCompleted)
                {
                    _stopTask = Task.Run(() => (RecordingResult?)started.Stop());
                }

                pending = _stopTask;
            }
        }
        else
        {
            lock (_gate)
            {
                if (_session is { } session)
                {
                    _session = null;
                    if (_stopTask is null || _stopTask.IsCompleted)
                    {
                        _stopTask = Task.Run(() => (RecordingResult?)session.Stop());
                    }
                }

                pending = _stopTask;
            }
        }

        if (pending is null)
        {
            return null;
        }

        try
        {
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_stopTask, pending))
                {
                    _stopTask = null;
                }
            }
        }
    }

    public RecordingMarker? AddMarker()
    {
        lock (_gate)
        {
            return _session?.AddMarker();
        }
    }

    private void ClearStartTask(Task<RecordingSession> startTask)
    {
        lock (_gate)
        {
            ClearStartTaskLocked(startTask);
        }
    }

    private void ClearStartTaskLocked(Task<RecordingSession> startTask)
    {
        if (ReferenceEquals(_startTask, startTask))
        {
            _startTask = null;
        }
    }
}
