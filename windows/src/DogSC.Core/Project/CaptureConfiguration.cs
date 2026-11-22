using System.Text.Json.Serialization;
using DogSC.Core.Export;

namespace DogSC.Core.Project;

/// <summary>
/// 一次录制的采集配置。字段名、默认值与持久化字面量对齐 macOS 版，
/// 便于后续工程文件互通。
/// </summary>
public sealed record CaptureConfiguration
{
    [JsonConstructor]
    public CaptureConfiguration(
        CaptureSource source = CaptureSource.Display,
        uint? displayID = null,
        string? displayName = null,
        uint? windowID = null,
        string? windowName = null,
        string? selectedApplicationBundleIdentifier = null,
        string? selectedApplicationName = null,
        NormalizedRect? area = null,
        string? deviceID = null,
        string? deviceName = null,
        OutputFrameRate captureFrameRate = OutputFrameRate.Fps60,
        CaptureCodec captureCodec = CaptureCodec.Hevc,
        CaptureResolutionLimit captureResolutionLimit = CaptureResolutionLimit.Native,
        bool hidesDesktopFiles = false,
        bool hidesDock = false,
        bool recordsSystemAudio = true,
        SystemAudioScope systemAudioScope = SystemAudioScope.All,
        bool recordsMicrophone = false,
        string? microphoneDeviceID = null,
        string? microphoneDeviceName = null,
        bool recordsCamera = false,
        string? cameraDeviceID = null,
        string? cameraDeviceName = null,
        CameraCaptureResolution? cameraCaptureResolution = null)
    {
        Source = source;
        DisplayID = displayID;
        DisplayName = displayName;
        WindowID = windowID;
        WindowName = windowName;
        SelectedApplicationBundleIdentifier = selectedApplicationBundleIdentifier;
        SelectedApplicationName = selectedApplicationName;
        Area = area;
        DeviceID = deviceID;
        DeviceName = deviceName;
        CaptureFrameRate = captureFrameRate;
        CaptureCodec = captureCodec;
        CaptureResolutionLimit = captureResolutionLimit;
        HidesDesktopFiles = hidesDesktopFiles;
        HidesDock = hidesDock;
        RecordsSystemAudio = recordsSystemAudio;
        SystemAudioScope = systemAudioScope;
        RecordsMicrophone = recordsMicrophone;
        MicrophoneDeviceID = microphoneDeviceID;
        MicrophoneDeviceName = microphoneDeviceName;
        RecordsCamera = recordsCamera;
        CameraDeviceID = cameraDeviceID;
        CameraDeviceName = cameraDeviceName;
        CameraCaptureResolution = cameraCaptureResolution;
    }

    /// <summary>
    /// 工程解码入口。缺省参数保持与 macOS 版一致的回落值。
    /// </summary>

    [JsonPropertyName("source")]
    public CaptureSource Source { get; init; }

    [JsonPropertyName("displayID")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? DisplayID { get; init; }

    [JsonPropertyName("displayName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; init; }

    [JsonPropertyName("windowID")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? WindowID { get; init; }

    [JsonPropertyName("windowName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WindowName { get; init; }

    [JsonPropertyName("selectedApplicationBundleIdentifier")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SelectedApplicationBundleIdentifier { get; init; }

    [JsonPropertyName("selectedApplicationName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SelectedApplicationName { get; init; }

    [JsonPropertyName("area")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NormalizedRect? Area { get; init; }

    [JsonPropertyName("deviceID")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeviceID { get; init; }

    [JsonPropertyName("deviceName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeviceName { get; init; }

    [JsonPropertyName("captureFrameRate")]
    public OutputFrameRate CaptureFrameRate { get; init; }

    [JsonPropertyName("captureCodec")]
    public CaptureCodec CaptureCodec { get; init; }

    [JsonPropertyName("captureResolutionLimit")]
    public CaptureResolutionLimit CaptureResolutionLimit { get; init; }

    [JsonPropertyName("hidesDesktopFiles")]
    public bool HidesDesktopFiles { get; init; }

    [JsonPropertyName("hidesDock")]
    public bool HidesDock { get; init; }

    [JsonPropertyName("recordsSystemAudio")]
    public bool RecordsSystemAudio { get; init; }

    [JsonPropertyName("systemAudioScope")]
    public SystemAudioScope SystemAudioScope { get; init; }

    [JsonPropertyName("recordsMicrophone")]
    public bool RecordsMicrophone { get; init; }

    [JsonPropertyName("microphoneDeviceID")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MicrophoneDeviceID { get; init; }

    [JsonPropertyName("microphoneDeviceName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MicrophoneDeviceName { get; init; }

    [JsonPropertyName("recordsCamera")]
    public bool RecordsCamera { get; init; }

    [JsonPropertyName("cameraDeviceID")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CameraDeviceID { get; init; }

    [JsonPropertyName("cameraDeviceName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CameraDeviceName { get; init; }

    [JsonPropertyName("cameraCaptureResolution")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraCaptureResolution? CameraCaptureResolution { get; init; }
}
