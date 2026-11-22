using System.Diagnostics;
using System.Text;
using DogSC.Capture.Interop;

namespace DogSC.Capture.Graphics;

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;
}

public sealed record DisplayTarget(
    uint Id,
    IntPtr Handle,
    string DeviceName,
    string DisplayName,
    PixelRect Bounds,
    bool IsPrimary);

public sealed record WindowTarget(
    uint Id,
    IntPtr Handle,
    string Title,
    string ProcessName,
    PixelRect Bounds);

/// <summary>显示器与可录制窗口的静态快照。</summary>
public static class CaptureTargetCatalog
{
    private static readonly HashSet<string> SkipClasses =
    [
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
    ];

    public static IReadOnlyList<DisplayTarget> GetDisplays()
    {
        var displays = new List<DisplayTarget>();
        int index = 0;

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new NativeMethods.MonitorInfoEx
            {
                Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfoEx>(),
            };
            if (!NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                return true;
            }

            index++;
            NativeMethods.Rect bounds = info.Monitor;
            bool primary = (info.Flags & 1) != 0;
            displays.Add(new DisplayTarget(
                Id: (uint)index,
                Handle: monitor,
                DeviceName: info.DeviceName,
                DisplayName: $"显示器 {index} · {bounds.Width}×{bounds.Height}{(primary ? " · 主显示器" : string.Empty)}",
                Bounds: new PixelRect(bounds.Left, bounds.Top, bounds.Width, bounds.Height),
                IsPrimary: primary));
            return true;
        }, IntPtr.Zero);

        return displays;
    }

    public static IReadOnlyList<WindowTarget> GetWindows()
    {
        var windows = new List<WindowTarget>();
        uint ownProcess = (uint)Environment.ProcessId;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd))
            {
                return true;
            }

            int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
            {
                return true;
            }

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
            if (processId == ownProcess || processId == 0)
            {
                return true;
            }

            int titleLength = NativeMethods.GetWindowTextLength(hwnd);
            if (titleLength <= 0)
            {
                return true;
            }

            var title = new StringBuilder(titleLength + 1);
            NativeMethods.GetWindowText(hwnd, title, title.Capacity);
            string windowTitle = title.ToString().Trim();
            if (windowTitle.Length == 0)
            {
                return true;
            }

            var className = new StringBuilder(256);
            NativeMethods.GetClassName(hwnd, className, className.Capacity);
            if (SkipClasses.Contains(className.ToString()))
            {
                return true;
            }

            if (IsCloaked(hwnd))
            {
                return true;
            }

            PixelRect bounds = GetWindowBounds(hwnd);
            if (bounds.Width < 64 || bounds.Height < 64)
            {
                return true;
            }

            string processName;
            try
            {
                using System.Diagnostics.Process process =
                    System.Diagnostics.Process.GetProcessById((int)processId);
                processName = process.ProcessName;
            }
            catch { processName = string.Empty; }

            windows.Add(new WindowTarget(
                Id: unchecked((uint)hwnd.ToInt64()),
                Handle: hwnd,
                Title: windowTitle,
                ProcessName: processName,
                Bounds: bounds));
            return true;
        }, IntPtr.Zero);

        return windows
            .OrderBy(w => w.ProcessName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static PixelRect GetWindowBounds(IntPtr hwnd)
    {
        if (NativeMethods.DwmGetWindowAttribute(
                hwnd,
                NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out NativeMethods.Rect frame,
                System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.Rect>()) == 0
            && frame.Width > 0
            && frame.Height > 0)
        {
            return new PixelRect(frame.Left, frame.Top, frame.Width, frame.Height);
        }

        NativeMethods.GetWindowRect(hwnd, out NativeMethods.Rect rect);
        return new PixelRect(rect.Left, rect.Top, Math.Max(rect.Width, 0), Math.Max(rect.Height, 0));
    }

    private static bool IsCloaked(IntPtr hwnd)
    {
        return NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
            && cloaked != 0;
    }
}
