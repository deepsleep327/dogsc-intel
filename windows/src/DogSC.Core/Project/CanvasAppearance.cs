using System.Text.Json.Serialization;
using DogSC.Core.Styling;

namespace DogSC.Core.Project;

/// <summary>
/// 画布外观：比例、留白、背景色、圆角、描边与阴影。
/// 所有字段以「默认值 = 恒等」为原则：旧工程缺少本节时按默认构造，
/// 导出结果与未引入外观之前的版本逐像素一致。
/// </summary>
public sealed record CanvasAppearance
{
    public const double MaximumPaddingFraction = 0.4;

    public const double MaximumCornerRadiusFraction = 0.12;

    public const double MaximumBorderWidthFraction = 0.03;

    public const double MaximumShadowStrength = 1;

    public const double MinimumCustomRatio = 0.1;

    public const double MaximumCustomRatio = 10;

    public CanvasAppearance()
    {
    }

    /// <summary>
    /// 代码侧构造入口（带全套钳制）。JSON 反序列化走无参构造与属性绑定
    /// （可空值类型构造参数无法参与 STJ 绑定），工程加载后经
    /// <see cref="Normalized"/> 统一重夹。
    /// </summary>
    public CanvasAppearance(
        CanvasAspectRatio ratio = CanvasAspectRatio.Adaptive,
        double? customRatio = null,
        double padding = 0,
        HexColor? background = null,
        double cornerRadius = 0,
        double borderWidth = 0,
        HexColor? borderColor = null,
        double shadowStrength = 0)
    {
        Ratio = ratio;
        CustomRatio = customRatio is { } value && double.IsFinite(value)
            ? Math.Clamp(value, MinimumCustomRatio, MaximumCustomRatio)
            : null;
        PaddingFraction = Math.Clamp(
            double.IsFinite(padding) ? padding : 0,
            0,
            MaximumPaddingFraction);
        Background = background ?? HexColor.DefaultBackground;
        CornerRadiusFraction = Math.Clamp(
            double.IsFinite(cornerRadius) ? cornerRadius : 0,
            0,
            MaximumCornerRadiusFraction);
        BorderWidthFraction = Math.Clamp(
            double.IsFinite(borderWidth) ? borderWidth : 0,
            0,
            MaximumBorderWidthFraction);
        BorderColor = borderColor ?? HexColor.White;
        ShadowStrength = Math.Clamp(
            double.IsFinite(shadowStrength) ? shadowStrength : 0,
            0,
            MaximumShadowStrength);
    }

    [JsonPropertyName("ratio")]
    public CanvasAspectRatio Ratio { get; init; } = CanvasAspectRatio.Adaptive;

    [JsonPropertyName("customRatio")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CustomRatio { get; init; }

    /// <summary>留白边距，占画布短边的比例。</summary>
    [JsonPropertyName("padding")]
    public double PaddingFraction { get; init; }

    [JsonPropertyName("background")]
    public HexColor Background { get; init; } = HexColor.DefaultBackground;

    /// <summary>内容画面圆角，占画布短边的比例。</summary>
    [JsonPropertyName("cornerRadius")]
    public double CornerRadiusFraction { get; init; }

    /// <summary>内容画面描边宽度，占画布短边的比例。</summary>
    [JsonPropertyName("borderWidth")]
    public double BorderWidthFraction { get; init; }

    [JsonPropertyName("borderColor")]
    public HexColor BorderColor { get; init; } = HexColor.White;

    /// <summary>内容画面投影强度，0 表示无阴影。</summary>
    [JsonPropertyName("shadowStrength")]
    public double ShadowStrength { get; init; }

    /// <summary>是否与默认外观完全一致（导出可走无合成的原速通道）。</summary>
    [JsonIgnore]
    public bool IsIdentity =>
        Ratio == CanvasAspectRatio.Adaptive
        && PaddingFraction <= 0
        && CornerRadiusFraction <= 0
        && BorderWidthFraction <= 0
        && ShadowStrength <= 0;

    /// <summary>返回经过全套钳制的副本；工程加载入口用它拦截手改的越界值。</summary>
    public CanvasAppearance Normalized() => new(
        Ratio,
        CustomRatio,
        PaddingFraction,
        Background,
        CornerRadiusFraction,
        BorderWidthFraction,
        BorderColor,
        ShadowStrength);

    /// <summary>画布宽高比；Adaptive 时返回源画面比例。</summary>
    public double ResolveRatio(int sourceWidth, int sourceHeight)
    {
        double sourceRatio = Math.Max(sourceWidth, 1) / (double)Math.Max(sourceHeight, 1);
        return Ratio switch
        {
            CanvasAspectRatio.Landscape => 16.0 / 9,
            CanvasAspectRatio.Standard => 4.0 / 3,
            CanvasAspectRatio.Portrait => 9.0 / 16,
            CanvasAspectRatio.Square => 1,
            CanvasAspectRatio.StandardPortrait => 3.0 / 4,
            CanvasAspectRatio.Cinema => 2.39,
            CanvasAspectRatio.CinemaPortrait => 1 / 2.39,
            CanvasAspectRatio.Custom => CustomRatio ?? sourceRatio,
            _ => sourceRatio,
        };
    }
}
