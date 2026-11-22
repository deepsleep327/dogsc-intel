using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DogSC.Capture.Interop;
using DogSC.Capture.Recording;
using DogSC.Core.Media;
using DogSC.Core.Serialization;

namespace DogSC.Capture.Input;

/// <summary>
/// 全局鼠标与键盘钩子，写出与 macOS 版同构的 events/pointer.jsonl。
/// 钩子回调只负责入队，磁盘写入在独立线程完成，避免低层钩子超时。
/// </summary>
public sealed class PointerEventRecorder : IDisposable
{
    private const double MoveInterval = 1.0 / 120.0;

    private readonly BlockingCollection<PointerEventRecord> _queue = new(new ConcurrentQueue<PointerEventRecord>());
    private readonly RecordingClock _clock;
    private readonly Graphics.PixelRect _frame;
    private readonly Action _markerRequested;
    private readonly StreamWriter _writer;
    private readonly Thread _hookThread;
    private readonly Thread _writerThread;
    private readonly ManualResetEventSlim _hooksReady = new(false);
    private readonly NativeMethods.HookProc _mouseProc;
    private readonly NativeMethods.HookProc _keyboardProc;

    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private uint _hookThreadId;
    private double _lastMoveTime = -1;
    private NativeMethods.Point _lastMovePoint;
    private bool _markerKeyHeld;
    private bool _hooksInstalled;
    private volatile bool _disposed;

    public PointerEventRecorder(
        string outputPath,
        Graphics.PixelRect captureFrame,
        RecordingClock clock,
        Action markerRequested)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        _writer = new StreamWriter(outputPath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
        };
        _clock = clock;
        _frame = captureFrame;
        _markerRequested = markerRequested;
        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;

        _writerThread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Name = "DogSC.PointerWriter",
        };
        _writerThread.Start();

        _hookThread = new Thread(HookLoop)
        {
            IsBackground = true,
            Name = "DogSC.PointerHook",
        };
        _hookThread.Start();

        if (!_hooksReady.Wait(TimeSpan.FromSeconds(3)) || !_hooksInstalled)
        {
            Dispose();
            throw new InvalidOperationException("无法安装全局鼠标/键盘钩子，请检查安全软件拦截。");
        }

        // 与 macOS 版一致：先写入起始指针位置，避免静止录制没有光标数据。
        if (NativeMethods.GetCursorPos(out NativeMethods.Point cursor))
        {
            Enqueue(cursor, PointerEventKind.Move, 0);
        }
    }

    private void HookLoop()
    {
        NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessPerMonitorV2);
        _hookThreadId = NativeMethods.GetCurrentThreadId();
        IntPtr module = NativeMethods.GetModuleHandle(null);

        _mouseHook = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_MOUSE_LL, _mouseProc, module, 0);
        _keyboardHook = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_KEYBOARD_LL, _keyboardProc, module, 0);

        _hooksInstalled = _mouseHook != IntPtr.Zero && _keyboardHook != IntPtr.Zero;
        _hooksReady.Set();

        if (!_hooksInstalled)
        {
            return;
        }

        while (!_disposed && NativeMethods.GetMessage(out NativeMethods.Msg message, IntPtr.Zero, 0, 0) > 0)
        {
            NativeMethods.TranslateMessage(ref message);
            NativeMethods.DispatchMessage(ref message);
        }

        if (_mouseHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        if (_keyboardHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
    }

    private IntPtr MouseHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && !_disposed)
        {
            NativeMethods.MsllHookStruct data =
                Marshal.PtrToStructure<NativeMethods.MsllHookStruct>(lParam);
            switch ((int)wParam)
            {
                case NativeMethods.WM_MOUSEMOVE:
                    RecordMove(data.Point);
                    break;
                case NativeMethods.WM_LBUTTONDOWN:
                    RecordClick(data.Point, PointerEventKind.LeftClick);
                    break;
                case NativeMethods.WM_RBUTTONDOWN:
                    RecordClick(data.Point, PointerEventKind.RightClick);
                    break;
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && !_disposed)
        {
            NativeMethods.KbdllHookStruct data =
                Marshal.PtrToStructure<NativeMethods.KbdllHookStruct>(lParam);
            bool down = (int)wParam is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
            bool up = (int)wParam is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

            if (data.VirtualKeyCode == NativeMethods.VK_M && down)
            {
                if (!_markerKeyHeld && IsDown(NativeMethods.VK_CONTROL) && IsDown(NativeMethods.VK_MENU))
                {
                    _markerKeyHeld = true;
                    try { _markerRequested(); } catch { }
                }
            }
            else if (data.VirtualKeyCode == NativeMethods.VK_M && up)
            {
                _markerKeyHeld = false;
            }
        }

        return NativeMethods.CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    private void RecordMove(NativeMethods.Point point)
    {
        double now = _clock.ElapsedSeconds;
        if (now - _lastMoveTime < MoveInterval)
        {
            return;
        }

        if (point.X == _lastMovePoint.X && point.Y == _lastMovePoint.Y)
        {
            return;
        }

        _lastMoveTime = now;
        _lastMovePoint = point;
        Enqueue(point, PointerEventKind.Move, now);
    }

    private void RecordClick(NativeMethods.Point point, PointerEventKind kind)
    {
        Enqueue(point, kind, _clock.ElapsedSeconds);
    }

    private void Enqueue(NativeMethods.Point point, PointerEventKind kind, double time)
    {
        if (_frame.Width <= 0 || _frame.Height <= 0)
        {
            return;
        }

        double x = Math.Clamp((point.X - _frame.X) / (double)_frame.Width, 0, 1);
        double y = Math.Clamp((point.Y - _frame.Y) / (double)_frame.Height, 0, 1);
        _queue.Add(new PointerEventRecord(
            Math.Max(time, 0),
            new NormalizedPoint(x, y),
            kind,
            ReadModifiers()));
    }

    private static IReadOnlyList<PointerModifier> ReadModifiers()
    {
        var modifiers = new List<PointerModifier>(5);
        if (IsDown(NativeMethods.VK_LWIN) || IsDown(NativeMethods.VK_RWIN))
        {
            modifiers.Add(PointerModifier.Command);
        }

        if (IsDown(NativeMethods.VK_MENU))
        {
            modifiers.Add(PointerModifier.Option);
        }

        if (IsDown(NativeMethods.VK_CONTROL))
        {
            modifiers.Add(PointerModifier.Control);
        }

        if (IsDown(NativeMethods.VK_SHIFT))
        {
            modifiers.Add(PointerModifier.Shift);
        }

        if (IsToggled(NativeMethods.VK_CAPITAL))
        {
            modifiers.Add(PointerModifier.CapsLock);
        }

        return modifiers;
    }

    private static bool IsDown(int virtualKey) => (NativeMethods.GetKeyState(virtualKey) & 0x8000) != 0;

    private static bool IsToggled(int virtualKey) => (NativeMethods.GetKeyState(virtualKey) & 1) != 0;

    private void WriterLoop()
    {
        foreach (PointerEventRecord record in _queue.GetConsumingEnumerable())
        {
            try
            {
                _writer.WriteLine(JsonSerializer.Serialize(record, ProjectJson.Options));
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    public void Stop()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hookThreadId != 0)
        {
            NativeMethods.PostThreadMessage(_hookThreadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }

        _hookThread.Join(TimeSpan.FromSeconds(2));
        _queue.CompleteAdding();
        _writerThread.Join(TimeSpan.FromSeconds(3));
        _writer.Dispose();
        _queue.Dispose();
        _hooksReady.Dispose();
    }

    public void Dispose()
    {
        Stop();
    }
}
