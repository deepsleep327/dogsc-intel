using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC.Core.Project;

/// <summary>录制来源。持久化字面量与 macOS 版一致。</summary>
[JsonConverter(typeof(CaptureSourceJsonConverter))]
public enum CaptureSource
{
    Display,
    Window,
    Area,
    Device,
}

public static class CaptureSourceValues
{
    public static string ToRawValue(this CaptureSource source) => source switch
    {
        CaptureSource.Display => "整块屏幕",
        CaptureSource.Window => "单个窗口",
        CaptureSource.Area => "自选区域",
        CaptureSource.Device => "iOS 设备",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "未知的录制来源。"),
    };

    public static bool TryParse(string? rawValue, out CaptureSource source)
    {
        foreach (CaptureSource candidate in Enum.GetValues<CaptureSource>())
        {
            if (candidate.ToRawValue() == rawValue)
            {
                source = candidate;
                return true;
            }
        }

        source = default;
        return false;
    }
}

public sealed class CaptureSourceJsonConverter : JsonConverter<CaptureSource>
{
    public override CaptureSource Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? rawValue = reader.GetString();
        if (!CaptureSourceValues.TryParse(rawValue, out CaptureSource source))
        {
            throw new JsonException($"未知的录制来源：{rawValue}。");
        }

        return source;
    }

    public override void Write(Utf8JsonWriter writer, CaptureSource value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToRawValue());
    }
}

/// <summary>系统声音范围。</summary>
[JsonConverter(typeof(SystemAudioScopeJsonConverter))]
public enum SystemAudioScope
{
    All,
    SelectedApplication,
}

public static class SystemAudioScopeValues
{
    public static string ToRawValue(this SystemAudioScope scope) => scope switch
    {
        SystemAudioScope.All => "全部系统声音",
        SystemAudioScope.SelectedApplication => "所选窗口 App",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "未知的系统声音范围。"),
    };

    public static bool TryParse(string? rawValue, out SystemAudioScope scope)
    {
        foreach (SystemAudioScope candidate in Enum.GetValues<SystemAudioScope>())
        {
            if (candidate.ToRawValue() == rawValue)
            {
                scope = candidate;
                return true;
            }
        }

        scope = default;
        return false;
    }
}

public sealed class SystemAudioScopeJsonConverter : JsonConverter<SystemAudioScope>
{
    public override SystemAudioScope Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? rawValue = reader.GetString();
        if (!SystemAudioScopeValues.TryParse(rawValue, out SystemAudioScope scope))
        {
            throw new JsonException($"未知的系统声音范围：{rawValue}。");
        }

        return scope;
    }

    public override void Write(Utf8JsonWriter writer, SystemAudioScope value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToRawValue());
    }
}

/// <summary>录制主编码。</summary>
[JsonConverter(typeof(CaptureCodecJsonConverter))]
public enum CaptureCodec
{
    Hevc,
    H264,
    ProRes422,
}

public static class CaptureCodecValues
{
    public static string ToRawValue(this CaptureCodec codec) => codec switch
    {
        CaptureCodec.Hevc => "HEVC",
        CaptureCodec.H264 => "H.264",
        CaptureCodec.ProRes422 => "ProRes 422",
        _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, "未知的录制编码。"),
    };

    public static bool TryParse(string? rawValue, out CaptureCodec codec)
    {
        foreach (CaptureCodec candidate in Enum.GetValues<CaptureCodec>())
        {
            if (candidate.ToRawValue() == rawValue)
            {
                codec = candidate;
                return true;
            }
        }

        codec = default;
        return false;
    }
}

public sealed class CaptureCodecJsonConverter : JsonConverter<CaptureCodec>
{
    public override CaptureCodec Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? rawValue = reader.GetString();
        if (!CaptureCodecValues.TryParse(rawValue, out CaptureCodec codec))
        {
            throw new JsonException($"未知的录制编码：{rawValue}。");
        }

        return codec;
    }

    public override void Write(Utf8JsonWriter writer, CaptureCodec value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToRawValue());
    }
}

/// <summary>录制分辨率上限。</summary>
[JsonConverter(typeof(CaptureResolutionLimitJsonConverter))]
public enum CaptureResolutionLimit
{
    Native,
    Uhd,
    FullHD,
}

public static class CaptureResolutionLimitValues
{
    public static string ToRawValue(this CaptureResolutionLimit limit) => limit switch
    {
        CaptureResolutionLimit.Native => "原始分辨率",
        CaptureResolutionLimit.Uhd => "最高 4K",
        CaptureResolutionLimit.FullHD => "最高 1080p",
        _ => throw new ArgumentOutOfRangeException(nameof(limit), limit, "未知的分辨率上限。"),
    };

    public static bool TryParse(string? rawValue, out CaptureResolutionLimit limit)
    {
        foreach (CaptureResolutionLimit candidate in Enum.GetValues<CaptureResolutionLimit>())
        {
            if (candidate.ToRawValue() == rawValue)
            {
                limit = candidate;
                return true;
            }
        }

        limit = default;
        return false;
    }
}

public sealed class CaptureResolutionLimitJsonConverter : JsonConverter<CaptureResolutionLimit>
{
    public override CaptureResolutionLimit Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? rawValue = reader.GetString();
        if (!CaptureResolutionLimitValues.TryParse(rawValue, out CaptureResolutionLimit limit))
        {
            throw new JsonException($"未知的分辨率上限：{rawValue}。");
        }

        return limit;
    }

    public override void Write(Utf8JsonWriter writer, CaptureResolutionLimit value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToRawValue());
    }
}
