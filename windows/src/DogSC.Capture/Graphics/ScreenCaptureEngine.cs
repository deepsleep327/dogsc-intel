using System.Runtime.InteropServices;
using DogSC.Capture.Encoding;
using DogSC.Capture.Interop;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using WinRT;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace DogSC.Capture.Graphics;

/// <summary>
/// Windows.Graphics.Capture 抓帧，D3D11 拷贝到 CPU，再交给 H.264 编码器。
/// 显示器、窗口与区域都复用同一条管线；区域通过源纹理裁剪实现。
/// </summary>
public sealed class ScreenCaptureEngine : IDisposable
{
    private readonly H264Mp4Writer _writer;
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDirect3DDevice _rtDevice;
    private readonly GraphicsCaptureItem _item;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly PixelRect? _crop;
    private readonly object _frameGate = new();
    private readonly Thread _captureThread;

    private ID3D11Texture2D? _staging;
    private int _stagingWidth;
    private int _stagingHeight;
    private byte[] _frameBuffer;
    private bool _hasFirstFrameTime;
    private TimeSpan _firstFrameTime;
    private volatile bool _disposed;
    private long _receivedFrames;

    public ScreenCaptureEngine(
        H264Mp4Writer writer,
        PixelRect? crop,
        IntPtr monitor,
        IntPtr window)
    {
        _writer = writer;
        _crop = crop;
        _frameBuffer = new byte[writer.Width * writer.Height * 4];

        try
        {
            _device = CreateDevice();
            _context = _device.ImmediateContext;
            _rtDevice = CreateWinRtDevice(_device);
            _item = CreateItem(monitor, window, window != IntPtr.Zero);

            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _rtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                3,
                _item.Size);
            _session = _pool.CreateCaptureSession(_item);

            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                try { _session.IsCursorCaptureEnabled = false; } catch { /* 部分系统不支持时忽略。 */ }
            }

            _session.StartCapture();
            System.Diagnostics.Debug.WriteLine(
                $"[capture] 目标尺寸 {_item.Size.Width}×{_item.Size.Height}");

            _captureThread = new Thread(CaptureLoop)
            {
                IsBackground = true,
                Name = "DogSC.Capture",
            };
            _captureThread.Start();
        }
        catch
        {
            // 构造中途失败时释放已创建的 D3D/WinRT 对象，不留 GC 兜底的引用。
            try { _session?.Dispose(); } catch { }
            _session = null!;
            try { _pool?.Dispose(); } catch { }
            _pool = null!;
            try { _rtDevice?.Dispose(); } catch { }
            try { _context?.Dispose(); } catch { }
            try { _device?.Dispose(); } catch { }
            throw;
        }
    }

    public long ReceivedFrames => Interlocked.Read(ref _receivedFrames);

    public string? LastFrameError { get; private set; }

    public void Stop()
    {
        lock (_frameGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        // 无限期等待采集线程退出：线程可能正阻塞在编码器写入，
        // 提前 Dispose 会与在途 COM 调用并发（RecordingSession 随后释放 writer）。
        // 编码器卡顿导致的慢帧由循环自身的异常处理兜底，不会永久挂起。
        _captureThread.Join();
        try { _session.Dispose(); } catch { }
        try { _pool.Dispose(); } catch { }
    }

    public void Dispose()
    {
        Stop();
        _staging?.Dispose();
        _staging = null;
        _rtDevice.Dispose();
        _context.Dispose();
        _device.Dispose();
    }

    private void CaptureLoop()
    {
        while (!_disposed)
        {
            Direct3D11CaptureFrame? frame = null;
            try
            {
                frame = _pool.TryGetNextFrame();
            }
            catch (Exception exception)
            {
                if (!_disposed)
                {
                    LastFrameError = exception.ToString();
                    Console.Error.WriteLine($"[capture] 取帧失败：{exception.Message}");
                }

                return;
            }

            if (frame is null)
            {
                Thread.Sleep(4);
                continue;
            }

            ProcessFrame(frame);
        }
    }

    private void ProcessFrame(Direct3D11CaptureFrame frame)
    {
        lock (_frameGate)
        {
            if (_disposed)
            {
                frame.Dispose();
                return;
            }

            try
            {
                using ID3D11Texture2D texture = GetTexture(frame.Surface);
                Texture2DDescription description = texture.Description;
                EnsureStaging((int)description.Width, (int)description.Height);
                _context.CopyResource(_staging!, texture);
                CopyFrameToBuffer((int)description.Width, (int)description.Height);

                long timestamp = ResolveTimestamp(frame.SystemRelativeTime);
                _writer.WriteFrame(_frameBuffer, _writer.Width, _writer.Height, timestamp);
                Interlocked.Increment(ref _receivedFrames);
            }
            catch (Exception exception)
            {
                LastFrameError = exception.ToString();
                Console.Error.WriteLine($"[capture] 帧处理失败：{exception}");
            }
            finally
            {
                frame.Dispose();
            }
        }
    }

    private void CopyFrameToBuffer(int sourceWidth, int sourceHeight)
    {
        _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out MappedSubresource mapped).CheckError();
        try
        {
            int cropX = 0;
            int cropY = 0;
            int cropWidth = _writer.Width;
            int cropHeight = _writer.Height;

            if (_crop is { } crop)
            {
                cropX = Math.Clamp(crop.X, 0, Math.Max(sourceWidth - 2, 0));
                cropY = Math.Clamp(crop.Y, 0, Math.Max(sourceHeight - 2, 0));
            }

            cropWidth = Math.Min(cropWidth, Math.Max(sourceWidth - cropX, 2));
            cropHeight = Math.Min(cropHeight, Math.Max(sourceHeight - cropY, 2));

            int destinationStride = _writer.Width * 4;
            int sourceStride = (int)mapped.RowPitch;

            Array.Clear(_frameBuffer);

            unsafe
            {
                byte* source = (byte*)mapped.DataPointer
                    + (long)cropY * sourceStride
                    + (long)cropX * 4;
                fixed (byte* destination = _frameBuffer)
                {
                    for (int row = 0; row < cropHeight; row++)
                    {
                        Buffer.MemoryCopy(
                            source + (long)row * sourceStride,
                            destination + (long)row * destinationStride,
                            destinationStride,
                            cropWidth * 4);
                    }
                }
            }
        }
        finally
        {
            _context.Unmap(_staging!, 0);
        }
    }

    private void EnsureStaging(int width, int height)
    {
        if (_staging is not null && _stagingWidth == width && _stagingHeight == height)
        {
            return;
        }

        _staging?.Dispose();
        var description = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };
        _staging = _device.CreateTexture2D(in description);
        _stagingWidth = width;
        _stagingHeight = height;
    }

    private long ResolveTimestamp(TimeSpan systemRelativeTime)
    {
        if (!_hasFirstFrameTime)
        {
            _firstFrameTime = systemRelativeTime;
            _hasFirstFrameTime = true;
        }

        TimeSpan elapsed = systemRelativeTime - _firstFrameTime;
        return Math.Max((long)(elapsed.TotalMilliseconds * 10_000), 0);
    }

    private static ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var access = surface.As<NativeMethods.IDirect3DDxgiInterfaceAccess>();
        Guid textureIid = NativeMethods.D3D11Texture2DIid;
        access.GetInterface(ref textureIid, out IntPtr texturePointer).ThrowIfFailed("获取 D3D11 纹理");
        return new ID3D11Texture2D(texturePointer);
    }

    private static ID3D11Device CreateDevice()
    {
        try
        {
            return D3D11.D3D11CreateDevice(
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0]);
        }
        catch
        {
            return D3D11.D3D11CreateDevice(
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_0]);
        }
    }

    private static IDirect3DDevice CreateWinRtDevice(ID3D11Device device)
    {
        using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
        NativeMethods.ThrowIfFailed(
            NativeMethods.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out IntPtr inspectable),
            "创建 WinRT Direct3D 设备");
        try
        {
            return MarshalInspectable<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            Marshal.Release(inspectable);
        }
    }

    private static GraphicsCaptureItem CreateItem(IntPtr monitor, IntPtr window, bool isWindow)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        NativeMethods.ThrowIfFailed(
            NativeMethods.WindowsCreateString(className, className.Length, out IntPtr hstring),
            "创建 HSTRING");

        try
        {
            Guid interopIid = typeof(NativeMethods.IGraphicsCaptureItemInterop).GUID;
            NativeMethods.ThrowIfFailed(
                NativeMethods.RoGetActivationFactory(hstring, ref interopIid, out IntPtr factoryPointer),
                "获取 GraphicsCaptureItem 工厂");

            try
            {
                var factory = (NativeMethods.IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPointer);
                Guid itemIid = NativeMethods.GraphicsCaptureItemIid;
                int result = isWindow
                    ? factory.CreateForWindow(window, ref itemIid, out IntPtr itemPointer)
                    : factory.CreateForMonitor(monitor, ref itemIid, out itemPointer);
                NativeMethods.ThrowIfFailed(result, "创建捕获目标");

                try
                {
                    return MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPointer);
                }
                finally
                {
                    Marshal.Release(itemPointer);
                }
            }
            finally
            {
                Marshal.Release(factoryPointer);
            }
        }
        finally
        {
            NativeMethods.WindowsDeleteString(hstring);
        }
    }
}

internal static class HResultExtensions
{
    public static void ThrowIfFailed(this int hresult, string operation)
    {
        if (hresult < 0)
        {
            throw new InvalidOperationException($"{operation} 失败（HRESULT 0x{hresult:X8}）。");
        }
    }
}
