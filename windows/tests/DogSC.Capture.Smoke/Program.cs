using DogSC.Capture.Graphics;
using DogSC.Capture.Recording;
using DogSC.Core.Export;
using DogSC.Core.Project;

int seconds = args.Length > 0 && int.TryParse(args[0], out int parsedSeconds) ? parsedSeconds : 3;
bool withAudio = args.Contains("--audio");
bool withMicrophone = args.Contains("--mic");
bool windowMode = args.Contains("--window");
bool areaMode = args.Contains("--area");
string? windowFilter = windowMode
    ? args.SkipWhile(value => value != "--window").Skip(1).FirstOrDefault(value => !value.StartsWith("--"))
    : null;
string? explicitOutput = args.Skip(1).FirstOrDefault(value => !value.StartsWith("--") && value != windowFilter);
string suffix = windowMode ? "-window" : areaMode ? "-area" : string.Empty;
string output = explicitOutput
    ?? Path.Combine(Path.GetTempPath(), $"dogsc-smoke-{DateTime.Now:yyyyMMdd-HHmmss}{suffix}");

IReadOnlyList<DisplayTarget> displays = CaptureTargetCatalog.GetDisplays();
if (displays.Count == 0)
{
    Console.Error.WriteLine("没有找到显示器。");
    return 1;
}

DisplayTarget display = displays.FirstOrDefault(candidate => candidate.IsPrimary) ?? displays[0];
RecordingTarget target;
CaptureConfiguration capture;

if (windowMode)
{
    IReadOnlyList<WindowTarget> windows = CaptureTargetCatalog.GetWindows();
    WindowTarget? window = windows.FirstOrDefault(candidate =>
        (windowFilter is null
            || candidate.Title.Contains(windowFilter, StringComparison.CurrentCultureIgnoreCase)
            || candidate.ProcessName.Contains(windowFilter, StringComparison.CurrentCultureIgnoreCase)));
    if (window is null)
    {
        Console.Error.WriteLine($"没有找到匹配“{windowFilter}”的窗口。可选窗口：");
        foreach (WindowTarget candidate in windows.Take(20))
        {
            Console.Error.WriteLine($"  {candidate.ProcessName} · {candidate.Title} ({candidate.Bounds.Width}×{candidate.Bounds.Height})");
        }

        return 2;
    }

    Console.WriteLine($"窗口目标: {window.ProcessName} · {window.Title} {window.Bounds.Width}×{window.Bounds.Height}");
    target = new RecordingTarget(
        RecordingTargetKind.Window,
        window.Id,
        window.Title,
        window.Handle,
        window.Bounds);
    capture = new CaptureConfiguration(
        source: CaptureSource.Window,
        windowID: window.Id,
        windowName: window.Title,
        selectedApplicationName: window.ProcessName,
        captureFrameRate: OutputFrameRate.Fps60,
        captureCodec: CaptureCodec.H264,
        recordsSystemAudio: withAudio);
}
else if (areaMode)
{
    var area = new NormalizedRect(0.25, 0.25, 0.5, 0.5);
    Console.WriteLine($"区域目标: {display.DisplayName} 中央 50%");
    target = new RecordingTarget(
        RecordingTargetKind.Area,
        display.Id,
        display.DisplayName,
        display.Handle,
        display.Bounds,
        area);
    capture = new CaptureConfiguration(
        source: CaptureSource.Area,
        displayID: display.Id,
        displayName: display.DisplayName,
        area: area,
        captureFrameRate: OutputFrameRate.Fps60,
        captureCodec: CaptureCodec.H264,
        recordsSystemAudio: withAudio);
}
else
{
    Console.WriteLine($"目标: {display.DisplayName} {display.Bounds.Width}×{display.Bounds.Height}");
    target = new RecordingTarget(
        RecordingTargetKind.Display,
        display.Id,
        display.DisplayName,
        display.Handle,
        display.Bounds);
    capture = new CaptureConfiguration(
        source: CaptureSource.Display,
        displayID: display.Id,
        displayName: display.DisplayName,
        captureFrameRate: OutputFrameRate.Fps60,
        captureCodec: CaptureCodec.H264,
        recordsSystemAudio: withAudio);
}

capture = capture with
{
    RecordsMicrophone = withMicrophone,
    MicrophoneDeviceID = withMicrophone ? "default" : null,
    MicrophoneDeviceName = withMicrophone ? "默认麦克风" : null,
};

var options = new RecordingOptions(
    target,
    output,
    capture,
    RecordSystemAudio: withAudio,
    RecordMicrophone: withMicrophone,
    FrameRate: 60);

Console.WriteLine($"输出: {output}");
var session = RecordingSession.Start(options);
Console.WriteLine("录制中…");
int ticks = Math.Max(seconds * 2, 1);
for (int index = 0; index < ticks; index++)
{
    Thread.Sleep(500);
    Console.Write(".");
    if (index == 1)
    {
        session.AddMarker();
    }
}

RecordingResult result = session.Stop();

Console.WriteLine();
Console.WriteLine($"完成，视频 {new FileInfo(result.VideoPath).Length / 1024.0 / 1024.0:F1} MB，{result.VideoFrameCount} 帧");
Console.WriteLine($"清单 {result.Manifest.Duration:F2}s，标记 {result.Manifest.RecordingMarkers.Count} 个");
if (result.SystemAudioPath is not null)
{
    Console.WriteLine($"系统声音 {new FileInfo(result.SystemAudioPath).Length / 1024.0:F1} KB");
}

if (result.MicrophonePath is not null)
{
    Console.WriteLine($"麦克风 {new FileInfo(result.MicrophonePath).Length / 1024.0:F1} KB");
}

Console.WriteLine($"指针事件 {new FileInfo(result.PointerEventsPath).Length / 1024.0:F1} KB");
return 0;
