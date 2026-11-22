using System.Text.Json.Serialization;
using DogSC.Core.Styling;

namespace DogSC.Core.Project;

/// <summary>
/// 光标渲染选项：大小、静止隐藏、时间校准与点击反馈样式。
/// 默认值与历史渲染行为一致（黄色 #FFCC55 波纹、不透明度 0.8），
/// 旧工程缺少本节时渲染结果不变。
/// </summary>
public sealed record CursorAppearance
{
    public const double MinimumSizeScale = 0.25;

    public const double MaximumSizeScale = 6;

    public const double MinimumIdleDelay = 0.2;

    public const double MaximumIdleDelay = 8;

    public const double MaximumTimeOffset = 1;

    public const double MinimumClickOpacity = 0.05;

    public const double MinimumClickSizeScale = 0.4;

    public const double MaximumClickSizeScale = 3;

    /// <summary>历史版本写死的波纹颜色，作为点击颜色的默认值。</summary>
    public static readonly HexColor LegacyClickColor = new(0xFF_CC_55);

    public CursorAppearance()
    {
    }

    /// <summary>
    /// 代码侧构造入口（带全套钳制）。JSON 反序列化走无参构造与属性绑定，
    /// 工程加载后经 <see cref="Normalized"/> 统一重夹。
    /// </summary>
    public CursorAppearance(
        double sizeScale = 1,
        bool hideWhenIdle = false,
        double idleDelay = 1.2,
        double timeOffset = 0,
        HexColor? clickColor = null,
        double clickOpacity = 0.8,
        double clickSizeScale = 1)
    {
        SizeScale = Math.Clamp(
            double.IsFinite(sizeScale) ? sizeScale : 1,
            MinimumSizeScale,
            MaximumSizeScale);
        HideWhenIdle = hideWhenIdle;
        IdleDelay = Math.Clamp(
            double.IsFinite(idleDelay) ? idleDelay : 1.2,
            MinimumIdleDelay,
            MaximumIdleDelay);
        TimeOffsetSeconds = Math.Clamp(
            double.IsFinite(timeOffset) ? timeOffset : 0,
            -MaximumTimeOffset,
            MaximumTimeOffset);
        ClickColor = clickColor ?? LegacyClickColor;
        ClickOpacity = Math.Clamp(
            double.IsFinite(clickOpacity) ? clickOpacity : 0.8,
            MinimumClickOpacity,
            1);
        ClickSizeScale = Math.Clamp(
            double.IsFinite(clickSizeScale) ? clickSizeScale : 1,
            MinimumClickSizeScale,
            MaximumClickSizeScale);
    }

    /// <summary>光标整体大小倍率。</summary>
    [JsonPropertyName("sizeScale")]
    public double SizeScale { get; init; } = 1;

    /// <summary>光标静止一段时间后隐藏。</summary>
    [JsonPropertyName("hideWhenIdle")]
    public bool HideWhenIdle { get; init; }

    /// <summary>判定「静止」的时长（秒）。</summary>
    [JsonPropertyName("idleDelay")]
    public double IdleDelay { get; init; } = 1.2;

    /// <summary>
    /// 光标时间校准（秒）：正值表示光标相对画面提前出现，负值延后。
    /// </summary>
    [JsonPropertyName("timeOffset")]
    public double TimeOffsetSeconds { get; init; }

    [JsonPropertyName("clickColor")]
    public HexColor ClickColor { get; init; } = LegacyClickColor;

    /// <summary>点击反馈的不透明度。</summary>
    [JsonPropertyName("clickOpacity")]
    public double ClickOpacity { get; init; } = 0.8;

    /// <summary>点击反馈的大小倍率。</summary>
    [JsonPropertyName("clickSizeScale")]
    public double ClickSizeScale { get; init; } = 1;

    /// <summary>返回经过全套钳制的副本；工程加载入口用它拦截手改的越界值。</summary>
    public CursorAppearance Normalized() => new(
        SizeScale,
        HideWhenIdle,
        IdleDelay,
        TimeOffsetSeconds,
        ClickColor,
        ClickOpacity,
        ClickSizeScale);
}
