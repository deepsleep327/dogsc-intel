using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC.Core.Styling;

/// <summary>
/// 项目持久化、预览场景求值与导出渲染共用的 24 位 sRGB 颜色。
/// JSON 中始终表示为 <c>#RRGGBB</c> 字符串。
/// </summary>
[JsonConverter(typeof(HexColorJsonConverter))]
public readonly struct HexColor : IEquatable<HexColor>
{
    public HexColor(uint rgb24)
    {
        if (rgb24 > 0xFF_FF_FF)
        {
            throw new ArgumentOutOfRangeException(nameof(rgb24), "HexColor 只接受 24 位 RGB 值。");
        }

        Rgb24 = rgb24;
    }

    public uint Rgb24 { get; }

    public ColorComponents Components => new(
        Red: ((Rgb24 >> 16) & 0xFF) / 255.0,
        Green: ((Rgb24 >> 8) & 0xFF) / 255.0,
        Blue: (Rgb24 & 0xFF) / 255.0);

    /// <summary>唯一持久化与展示形式。</summary>
    public string HexString => $"#{Rgb24:X6}";

    public static HexColor White { get; } = new(0xFF_FF_FF);

    public static HexColor Black { get; } = new(0x00_00_00);

    public static HexColor DefaultBackground { get; } = new(0x2D_33_42);

    /// <summary>只接受 <c>RRGGBB</c> 或 <c>#RRGGBB</c>，允许首尾空白。</summary>
    public static bool TryParse(string? source, out HexColor color)
    {
        color = default;
        if (source is null)
        {
            return false;
        }

        string trimmed = source.Trim();
        string digits = trimmed.StartsWith('#') ? trimmed[1..] : trimmed;
        if (digits.Length != 6 || !digits.All(IsAsciiHexDigit))
        {
            return false;
        }

        if (!uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
        {
            return false;
        }

        color = new HexColor(value);
        return true;
    }

    public bool Equals(HexColor other) => Rgb24 == other.Rgb24;

    public override bool Equals(object? obj) => obj is HexColor other && Equals(other);

    public override int GetHashCode() => Rgb24.GetHashCode();

    public override string ToString() => HexString;

    public static bool operator ==(HexColor left, HexColor right) => left.Equals(right);

    public static bool operator !=(HexColor left, HexColor right) => !left.Equals(right);

    private static bool IsAsciiHexDigit(char character) =>
        character is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f';
}

public readonly record struct ColorComponents(double Red, double Green, double Blue);

public sealed class HexColorJsonConverter : JsonConverter<HexColor>
{
    public override HexColor Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("颜色需要 #RRGGBB 字符串形式。");
        }

        string? text = reader.GetString();
        if (!HexColor.TryParse(text, out HexColor color))
        {
            throw new JsonException("需要 #RRGGBB 或 RRGGBB 形式的 sRGB 颜色。");
        }

        return color;
    }

    public override void Write(Utf8JsonWriter writer, HexColor value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.HexString);
    }
}
