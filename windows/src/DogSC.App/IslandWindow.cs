using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace DogSC.App;

/// <summary>浮岛窗口策略：无边框、置顶、圆角裁剪、从录制画面中排除。</summary>
internal static class IslandWindow
{
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const uint WdaNone = 0;

    /// <summary>上一次设置的防捕获状态，避免轮询时重复调用。</summary>
    private static bool _captureExcluded;

    internal sealed record SavedPosition(int X, int Y);

    private static string StateDirectory
    {
        get
        {
            string? overrideDirectory = Environment.GetEnvironmentVariable("DOGSC_STATE_DIR");
            return !string.IsNullOrWhiteSpace(overrideDirectory)
                ? overrideDirectory
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DogSC");
        }
    }

    private static string PositionFile => Path.Combine(StateDirectory, "island-position.json");

    private static string SettingsFile => Path.Combine(StateDirectory, "island-settings.json");

    /// <summary>备忘录内容存档。</summary>
    public static string NotesFile => Path.Combine(StateDirectory, "notes.txt");

    /// <summary>提词器字号偏好（load-modify-save 模式）。</summary>
    public static double LoadNotesFontSize()
    {
        try
        {
            if (!File.Exists(SettingsFile))
            {
                return 13;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            return document.RootElement.TryGetProperty("notesFontSize", out JsonElement value)
                && value.TryGetDouble(out double size)
                    ? Math.Clamp(size, 11, 26)
                    : 13;
        }
        catch
        {
            return 13;
        }
    }

    public static void SaveNotesFontSize(double size)
    {
        try
        {
            IslandSettings settings = LoadSettings();
            Directory.CreateDirectory(StateDirectory);
            File.WriteAllText(
                SettingsFile,
                JsonSerializer.Serialize(new
                {
                    hideFromCapture = settings.HideFromCapture,
                    codec = settings.Codec,
                    notesFontSize = Math.Clamp(size, 11, 26),
                }));
        }
        catch
        {
            // 偏好写盘失败不影响当前会话。
        }
    }

    /// <summary>浮岛持久化设置：防捕获偏好 + 录制编码。</summary>
    internal sealed record IslandSettings(bool HideFromCapture, string Codec)
    {
        public static IslandSettings Default => new(true, "h264");
    }

    /// <summary>读取浮岛设置；文件缺失/损坏时用默认值。</summary>
    public static IslandSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFile))
            {
                return IslandSettings.Default;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            bool hide = !document.RootElement.TryGetProperty("hideFromCapture", out JsonElement hideValue)
                || hideValue.ValueKind != JsonValueKind.False;
            string codec = "h264";
            if (document.RootElement.TryGetProperty("codec", out JsonElement codecValue)
                && codecValue.ValueKind == JsonValueKind.String)
            {
                string raw = codecValue.GetString() ?? "h264";
                codec = raw.Equals("hevc", StringComparison.OrdinalIgnoreCase) ? "hevc" : "h264";
            }

            return new IslandSettings(hide, codec);
        }
        catch
        {
            return IslandSettings.Default;
        }
    }

    public static void SaveSettings(IslandSettings settings)
    {
        try
        {
            Directory.CreateDirectory(StateDirectory);
            File.WriteAllText(
                SettingsFile,
                JsonSerializer.Serialize(new
                {
                    hideFromCapture = settings.HideFromCapture,
                    codec = settings.Codec,
                }));
        }
        catch
        {
            // 设置写盘失败不影响当前会话。
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(
        int left,
        int top,
        int right,
        int bottom,
        int widthEllipse,
        int heightEllipse);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(IntPtr hwnd, in Rect32 rect, bool erase);

    private const int SmRemoteSession = 0x1000;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>DWMWA_NCRENDERING_POLICY；禁用后 DWM 不再画 1px 窗口框线。</summary>
    private const int DwmwaNcRenderingPolicy = 2;
    private const int DwmNcRenderingPolicyDisabled = 1;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out CursorPoint point);

    public static void Configure(Window window)
    {
        IntPtr hwnd = WindowNative.GetWindowHandle(window);
        try { window.AppWindow.IsShownInSwitchers = false; } catch { }

        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        // 圆角区域只裁剪应用内容；DWM 仍沿窗口矩形画 1px 框线，
        // 在浅色桌面上表现为浮岛上下两条灰线与右侧贴边短黑线——禁用之。
        int ncPolicy = DwmNcRenderingPolicyDisabled;
        _ = DwmSetWindowAttribute(
            hwnd,
            DwmwaNcRenderingPolicy,
            ref ncPolicy,
            sizeof(int));

        UpdateCaptureExclusion(window, LoadSettings().HideFromCapture);
    }

    /// <summary>
    /// 防捕获按三层条件决定：用户偏好「录制时隐藏浮岛」为总开关（设置面板可关）；
    /// RDP 远程会话强制显示——RDP 本身就是屏幕捕获，继续排除会让远程用户
    /// 看不到自己的浮岛（看起来像应用打不开）；第三方串流工具（ToDesk/
    /// Sunshine 等）会话名仍是 Console，检测不到，只能靠偏好开关。
    /// DOGSC_ISLAND_CAPTURABLE=1 可无条件强制显示。
    /// </summary>
    public static void UpdateCaptureExclusion(Window window, bool hidePreference)
    {
        IntPtr hwnd = WindowNative.GetWindowHandle(window);
        bool escapeHatch =
            Environment.GetEnvironmentVariable("DOGSC_ISLAND_CAPTURABLE") == "1";
        bool remoteSession =
            GetSystemMetrics(SmRemoteSession) != 0;
        bool exclude = hidePreference && !remoteSession && !escapeHatch;
        if (exclude == _captureExcluded)
        {
            return;
        }

        try
        {
            _ = SetWindowDisplayAffinity(
                hwnd,
                exclude ? WdaExcludeFromCapture : WdaNone);
            _captureExcluded = exclude;
        }
        catch
        {
            // 设置失败时保持默认（系统默认不排除）。
        }
    }

    public static uint GetDpi(Window window) =>
        GetDpiForWindow(WindowNative.GetWindowHandle(window));

    public static void SetIslandSize(
        Window window,
        int widthDip,
        int heightDip,
        double cornerRadiusDip,
        bool centerOnWorkArea = false,
        PointInt32? savedCenter = null)
    {
        IntPtr hwnd = WindowNative.GetWindowHandle(window);
        double scale = Math.Max(GetDpiForWindow(hwnd) / 96.0, 1.0);
        int width = Math.Max((int)Math.Round(widthDip * scale), 1);
        int height = Math.Max((int)Math.Round(heightDip * scale), 1);

        DisplayArea area = savedCenter is { } centerPoint
            ? DisplayArea.GetFromPoint(centerPoint, DisplayAreaFallback.Primary)
            : DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary);
        RectInt32 work = area.WorkArea;
        PointInt32 position = window.AppWindow.Position;
        SizeInt32 size = window.AppWindow.Size;

        int centerX = savedCenter?.X
            ?? (centerOnWorkArea ? work.X + work.Width / 2 : position.X + size.Width / 2);
        int centerY = savedCenter?.Y
            ?? (centerOnWorkArea ? work.Y + work.Height / 2 : position.Y + size.Height / 2);
        int x = Math.Clamp(centerX - width / 2, work.X, Math.Max(work.X + work.Width - width, work.X));
        int y = Math.Clamp(centerY - height / 2, work.Y, Math.Max(work.Y + work.Height - height, work.Y));

        window.AppWindow.MoveAndResize(new RectInt32(x, y, width, height));

        int radius = Math.Max((int)Math.Round(cornerRadiusDip * scale), 1);
        // 区域必须与窗口像素边界精确一致：多留 1px 会让圆角曲线按更大的
        // 矩形计算，角部与内容边缘错位，出现一圈细缝和阶梯。
        IntPtr region = CreateRoundRectRgn(0, 0, width, height, radius * 2, radius * 2);
        if (region != IntPtr.Zero)
        {
            // 只有设置成功后区域才由系统接管；失败路径必须手动释放 GDI 对象。
            if (SetWindowRgn(hwnd, region, true) == 0)
            {
                DeleteObject(region);
            }
        }

        // 收缩窗口后暴露出来的屏幕区域，Win10 的 DWM 不一定重算，
        // 会残留上一形态的旧帧像素（屏上出现多余的深色小方块）。
        // 把新旧窗口范围的并集标记失效，强制桌面重新合成一遍。
        if (x != position.X || y != position.Y || width != size.Width || height != size.Height)
        {
            _ = InvalidateRect(IntPtr.Zero, new Rect32
            {
                Left = Math.Min(position.X, x),
                Top = Math.Min(position.Y, y),
                Right = Math.Max(position.X + size.Width, x + width),
                Bottom = Math.Max(position.Y + size.Height, y + height),
            }, false);
        }
    }

    public static PointInt32? LoadSavedCenter()
    {
        try
        {
            if (!File.Exists(PositionFile))
            {
                return null;
            }

            SavedPosition? saved = JsonSerializer.Deserialize<SavedPosition>(File.ReadAllText(PositionFile));
            return saved is null ? null : new PointInt32(saved.X, saved.Y);
        }
        catch
        {
            return null;
        }
    }

    public static void SaveCenter(Window window)
    {
        try
        {
            PointInt32 position = window.AppWindow.Position;
            SizeInt32 size = window.AppWindow.Size;
            string directory = Path.GetDirectoryName(PositionFile)!;
            Directory.CreateDirectory(directory);
            File.WriteAllText(
                PositionFile,
                JsonSerializer.Serialize(new SavedPosition(
                    position.X + size.Width / 2,
                    position.Y + size.Height / 2)));
        }
        catch
        {
            // 位置记忆失败不影响录制。
        }
    }

    public static PointInt32 GetCursorPosition()
    {
        return GetCursorPos(out CursorPoint point)
            ? new PointInt32(point.X, point.Y)
            : new PointInt32(0, 0);
    }

    public static void MoveTo(Window window, int x, int y)
    {
        window.AppWindow.Move(new PointInt32(x, y));
    }

    public static void ClampToWorkArea(Window window)
    {
        DisplayArea area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary);
        RectInt32 work = area.WorkArea;
        PointInt32 position = window.AppWindow.Position;
        SizeInt32 size = window.AppWindow.Size;
        int x = Math.Clamp(position.X, work.X, Math.Max(work.X + work.Width - size.Width, work.X));
        int y = Math.Clamp(position.Y, work.Y, Math.Max(work.Y + work.Height - size.Height, work.Y));
        if (x != position.X || y != position.Y)
        {
            window.AppWindow.Move(new PointInt32(x, y));
        }
    }
}
