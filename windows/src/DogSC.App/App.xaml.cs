using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace DogSC.App;

public partial class App : Application
{
    private Window? _window;
    private Mutex? _singleInstanceMutex;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, args) => Log(args.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 浮岛应用没有主窗口，多开会叠出多个不可见浮岛（看起来像打不开）：
        // 第二个实例直接把已有浮岛调到前台后退出。
        _singleInstanceMutex = new Mutex(false, @"Local\DogSC.SingleInstance");
        bool acquired;
        try
        {
            acquired = _singleInstanceMutex.WaitOne(0, exitContext: false);
        }
        catch (AbandonedMutexException)
        {
            // 上个实例被强杀遗弃了互斥体：所有权可以被接管。
            acquired = true;
        }

        if (!acquired)
        {
            BringExistingIslandToFront();
            Exit();
            return;
        }

        try
        {
            _window = new MainWindow();
            _window.Activate();
            // --notes：启动即打开备忘录浮窗（提词器），便于直接验证与快捷使用。
            if (Environment.GetCommandLineArgs().Contains("--notes"))
            {
                ((MainWindow)_window).OpenNotes();
            }
        }
        catch (Exception exception)
        {
            Log(exception);
            throw;
        }
    }

    /// <summary>把已运行的浮岛调到前台；WinUI 窗口标题固定为 DogSC。</summary>
    private static void BringExistingIslandToFront()
    {
        try
        {
            IntPtr island = FindWindow(null, "DogSC");
            if (island != IntPtr.Zero)
            {
                _ = SetForegroundWindow(island);
            }
        }
        catch
        {
            // 调不到前台也无妨：浮岛本来就在桌面上。
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? title);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static void Log(Exception exception)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "dogsc-errors.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // 日志失败不能掩盖原始异常。
        }
    }
}
