using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC.Core.Media;

/// <summary>屏幕归一化坐标点，原点在左上。</summary>
public readonly record struct NormalizedPoint
{
    [JsonConstructor]
    public NormalizedPoint(double x, double y)
    {
        X = x;
        Y = y;
    }

    [JsonPropertyName("x")]
    public double X { get; }

    [JsonPropertyName("y")]
    public double Y { get; }

    public NormalizedPoint Constrained(double safeInset)
    {
        double inset = Math.Min(Math.Max(safeInset, 0), 0.5);
        return new NormalizedPoint(
            Math.Min(Math.Max(X, inset), 1 - inset),
            Math.Min(Math.Max(Y, inset), 1 - inset));
    }
}

[JsonConverter(typeof(PointerEventKindJsonConverter))]
public enum PointerEventKind
{
    Move,
    LeftClick,
    RightClick,
}

public static class PointerEventKindValues
{
    public static string ToRawValue(this PointerEventKind kind) => kind switch
    {
        PointerEventKind.Move => "move",
        PointerEventKind.LeftClick => "leftClick",
        PointerEventKind.RightClick => "rightClick",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的指针事件。"),
    };

    public static bool TryParse(string? rawValue, out PointerEventKind kind)
    {
        foreach (PointerEventKind candidate in Enum.GetValues<PointerEventKind>())
        {
            if (candidate.ToRawValue() == rawValue)
            {
                kind = candidate;
                return true;
            }
        }

        kind = default;
        return false;
    }
}

public sealed class PointerEventKindJsonConverter : JsonConverter<PointerEventKind>
{
    public override PointerEventKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("指针事件类型需要字符串形式。");
        }

        string? rawValue = reader.GetString();
        if (!PointerEventKindValues.TryParse(rawValue, out PointerEventKind kind))
        {
            throw new JsonException($"未知的指针事件：{rawValue}。");
        }

        return kind;
    }

    public override void Write(Utf8JsonWriter writer, PointerEventKind value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToRawValue());
    }
}

[JsonConverter(typeof(PointerModifierJsonConverter))]
public enum PointerModifier
{
    Command,
    Option,
    Control,
    Shift,
    CapsLock,
    Function,
}

public static class PointerModifierValues
{
    public static string ToRawValue(this PointerModifier modifier) => modifier switch
    {
        PointerModifier.Command => "command",
        PointerModifier.Option => "option",
        PointerModifier.Control => "control",
        PointerModifier.Shift => "shift",
        PointerModifier.CapsLock => "capsLock",
        PointerModifier.Function => "function",
        _ => throw new ArgumentOutOfRangeException(nameof(modifier), modifier, "未知的修饰键。"),
    };

    public static bool TryParse(string? rawValue, out PointerModifier modifier)
    {
        foreach (PointerModifier candidate in Enum.GetValues<PointerModifier>())
        {
            if (candidate.ToRawValue() == rawValue)
            {
                modifier = candidate;
                return true;
            }
        }

        modifier = default;
        return false;
    }
}

public sealed class PointerModifierJsonConverter : JsonConverter<PointerModifier>
{
    public override PointerModifier Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("修饰键需要字符串形式。");
        }

        string? rawValue = reader.GetString();
        if (!PointerModifierValues.TryParse(rawValue, out PointerModifier modifier))
        {
            throw new JsonException($"未知的修饰键：{rawValue}。");
        }

        return modifier;
    }

    public override void Write(Utf8JsonWriter writer, PointerModifier value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToRawValue());
    }
}

/// <summary>一条指针事件，时间以录制主时钟秒为单位。</summary>
public sealed record PointerEventRecord
{
    [JsonConstructor]
    public PointerEventRecord(
        double time,
        NormalizedPoint location,
        PointerEventKind kind,
        IReadOnlyList<PointerModifier>? modifiers = null)
    {
        Time = time;
        Location = location;
        Kind = kind;
        Modifiers = modifiers ?? [];
    }

    [JsonPropertyName("time")]
    public double Time { get; }

    [JsonPropertyName("location")]
    public NormalizedPoint Location { get; }

    [JsonPropertyName("kind")]
    public PointerEventKind Kind { get; }

    [JsonPropertyName("modifiers")]
    public IReadOnlyList<PointerModifier> Modifiers { get; }
}
