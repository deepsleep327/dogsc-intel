namespace DogSC.Core.Project;

/// <summary>
/// 一帧导出画面的画布布局：画布尺寸、内容矩形与外观几何量。
/// 预览与导出共用同一份求解结果，保证所见即所得。
/// </summary>
public readonly record struct CanvasLayout(
    int CanvasWidth,
    int CanvasHeight,
    double ContentX,
    double ContentY,
    double ContentWidth,
    double ContentHeight,
    double CornerRadius,
    double BorderWidth,
    double ShadowStrength)
{
    /// <summary>内容铺满画布且无圆角、描边、阴影：可走无合成的原速通道。</summary>
    public bool IsIdentity =>
        ContentX <= 0
        && ContentY <= 0
        && ContentWidth >= CanvasWidth
        && ContentHeight >= CanvasHeight
        && CornerRadius <= 0
        && BorderWidth <= 0
        && ShadowStrength <= 0;
}

/// <summary>
/// 把画布外观与目标分辨率解析成具体布局。
/// 画布短边沿用导出分辨率预设的短边：
/// 固定比例按比例换算另一边，内容在「画布减去留白」的区域内等比适配并居中，
/// 空隙由背景填充；自适应比例保持内容与源画面完全同比例（画布随留白扩展）。
/// </summary>
public static class CanvasLayoutSolver
{
    public static CanvasLayout Solve(
        CanvasAppearance appearance,
        int sourceWidth,
        int sourceHeight,
        int baseWidth,
        int baseHeight)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        int baseW = Math.Max(Even(baseWidth), 2);
        int baseH = Math.Max(Even(baseHeight), 2);
        double sourceRatio = Math.Max(sourceWidth, 1) / (double)Math.Max(sourceHeight, 1);
        int presetShortEdge = Math.Min(baseW, baseH);
        double padding = Math.Clamp(appearance.PaddingFraction, 0, 1) * presetShortEdge;

        int canvasWidth;
        int canvasHeight;
        if (appearance.Ratio == CanvasAspectRatio.Adaptive && padding <= 0)
        {
            // 无留白的自适应：与未引入外观时逐像素一致。
            canvasWidth = baseW;
            canvasHeight = baseH;
        }
        else if (appearance.Ratio == CanvasAspectRatio.Adaptive)
        {
            // 自适应 + 留白：内容保持源比例，画布由内容与四周留白共同决定。
            if (sourceRatio >= 1)
            {
                canvasHeight = baseH;
                double adaptiveContentHeight = canvasHeight - padding * 2;
                double adaptiveContentWidth = adaptiveContentHeight * sourceRatio;
                canvasWidth = Math.Max(Even(adaptiveContentWidth + padding * 2), 2);
            }
            else
            {
                canvasWidth = baseW;
                double adaptiveContentWidth = canvasWidth - padding * 2;
                double adaptiveContentHeight = adaptiveContentWidth / sourceRatio;
                canvasHeight = Math.Max(Even(adaptiveContentHeight + padding * 2), 2);
            }
        }
        else
        {
            double ratio = appearance.ResolveRatio(sourceWidth, sourceHeight);
            if (ratio >= 1)
            {
                canvasHeight = Math.Max(Even(presetShortEdge), 2);
                canvasWidth = Math.Max(Even(presetShortEdge * ratio), 2);
            }
            else
            {
                canvasWidth = Math.Max(Even(presetShortEdge), 2);
                canvasHeight = Math.Max(Even(presetShortEdge / ratio), 2);
            }
        }

        double contentAreaWidth = Math.Max(canvasWidth - padding * 2, 2);
        double contentAreaHeight = Math.Max(canvasHeight - padding * 2, 2);

        double contentWidth = contentAreaWidth;
        double contentHeight = contentAreaWidth / sourceRatio;
        if (contentHeight > contentAreaHeight)
        {
            contentHeight = contentAreaHeight;
            contentWidth = contentAreaHeight * sourceRatio;
        }

        double contentX = padding + (contentAreaWidth - contentWidth) / 2;
        double contentY = padding + (contentAreaHeight - contentHeight) / 2;

        int shortSide = Math.Min(canvasWidth, canvasHeight);
        double cornerRadius = Math.Min(
            appearance.CornerRadiusFraction * shortSide,
            Math.Min(contentWidth, contentHeight) / 2);
        double borderWidth = appearance.BorderWidthFraction * shortSide;
        return new CanvasLayout(
            canvasWidth,
            canvasHeight,
            contentX,
            contentY,
            contentWidth,
            contentHeight,
            cornerRadius,
            borderWidth,
            appearance.ShadowStrength);
    }

    private static int Even(double value)
    {
        int rounded = (int)Math.Round(value);
        return Math.Max(rounded / 2 * 2, 2);
    }

    private static int Even(int value) => Math.Max(value / 2 * 2, 2);
}
