using System.Text.Encodings.Web;
using System.Text.Json;

namespace DogSC.Core.Serialization;

/// <summary>
/// 工程与录制清单共用的 JSON 选项。保留中文原文而不是转义为 \uXXXX，
/// 与 macOS 版写出的工程文件保持一致。
/// </summary>
public static class ProjectJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static JsonSerializerOptions IndentedOptions { get; } = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };
}
