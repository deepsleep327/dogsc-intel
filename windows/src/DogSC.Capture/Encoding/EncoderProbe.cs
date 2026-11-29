using Vortice.MediaFoundation;

namespace DogSC.Capture.Encoding;

/// <summary>
/// 枚举系统注册的视频编码器 MFT，用于在设置界面呈现当前设备
/// 的硬件编码能力。NVIDIA NVENC 不注册 Media Foundation（私有 API），
/// 纯 NVIDIA 机器会得到空列表（录制走软件编码）。
/// </summary>
public static class EncoderProbe
{
    private static readonly Guid VideoEncoderCategory = new("F79EAC7D-E545-4387-BDEE-D64743FD03C1");
    private static readonly Guid FriendlyNameAttribute = new("314FFBAE-5B2C-4BF6-9BAF-DFD45C79BF26");

    private const uint HardwareOnly = 0x44u; // MFT_ENUM_FLAG_HARDWARE | SORTANDFILTER
    private const uint AllSorted = 0x7Fu;    // MFT_ENUM_FLAG_ALL | SORTANDFILTER

    private static IReadOnlyList<string>? _hardwareNamesCache;
    private static IReadOnlyList<string>? _allNamesCache;

    /// <summary>硬件视频编码器友好名（每个进程只探测一次）。</summary>
    public static IReadOnlyList<string> HardwareEncoderNames()
    {
        _hardwareNamesCache ??= EnumerateNames(HardwareOnly);
        return _hardwareNamesCache;
    }

    /// <summary>全部视频编码器友好名（含软件编码器）。</summary>
    public static IReadOnlyList<string> AllEncoderNames()
    {
        _allNamesCache ??= EnumerateNames(AllSorted);
        return _allNamesCache;
    }

    private static IReadOnlyList<string> EnumerateNames(uint flags)
    {
        var names = new List<string>();
        MediaFoundationRuntime.Acquire();
        try
        {
            using var collection = MediaFactory.MFTEnumEx(
                VideoEncoderCategory,
                flags,
                (RegisterTypeInfo?)null,
                (RegisterTypeInfo?)null);
            foreach (var entry in (System.Collections.IEnumerable)collection)
            {
                using var activate = (IMFActivate)entry;
                try
                {
                    names.Add(activate.GetString(FriendlyNameAttribute));
                }
                catch
                {
                    // 没有友好名属性的激活对象跳过。
                }
            }
        }
        catch
        {
            // MF 初始化失败：返回空列表，界面按「未检测到」呈现。
        }
        finally
        {
            MediaFoundationRuntime.Release();
        }

        return names;
    }
}
