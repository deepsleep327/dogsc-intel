using DogSC.Core.Project;
using DogSC.Core.Styling;

namespace DogSC.Capture.Export;

/// <summary>
/// 画布合成器：背景、阴影与描边只依赖几何，启动时预计算成 backdrop；
/// 逐帧仅做「内容按圆角覆盖合成到画布」的单一通道。
/// 内容帧按源比例解码，坐标是画布像素；合成结果供 H.264 写入器直接编码。
/// </summary>
public sealed class CanvasComposer
{
    private readonly CanvasLayout _layout;
    private readonly byte[] _backdrop;
    private readonly double _shadowRadius;

    public CanvasComposer(CanvasLayout layout, CanvasAppearance appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        if (layout.CanvasWidth <= 0 || layout.CanvasHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(layout), "画布尺寸必须为正数。");
        }

        _layout = layout;
        _shadowRadius = Math.Max(
            Math.Min(layout.CanvasWidth, layout.CanvasHeight) * 0.02,
            2);
        _backdrop = new byte[layout.CanvasWidth * layout.CanvasHeight * 4];
        BuildBackdrop(appearance);
    }

    public int CanvasWidth => _layout.CanvasWidth;

    public int CanvasHeight => _layout.CanvasHeight;

    /// <summary>预计算的背景 + 阴影 + 描边画布，可直接复制复用。</summary>
    public byte[] Backdrop => _backdrop;

    /// <summary>合成一帧新画布（测试用便捷入口）。</summary>
    public byte[] Compose(byte[] content, int contentWidth, int contentHeight)
    {
        var canvas = new byte[_backdrop.Length];
        ComposeInto(content, contentWidth, contentHeight, canvas);
        return canvas;
    }

    /// <summary>
    /// 把内容帧合成到画布缓冲：先复制 backdrop，再按圆角覆盖度绘制内容。
    /// <paramref name="canvas"/> 可跨帧复用，长度必须等于画布字节数。
    /// </summary>
    public void ComposeInto(
        byte[] content,
        int contentWidth,
        int contentHeight,
        byte[] canvas)
    {
        if (contentWidth <= 0 || contentHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(contentWidth), "内容尺寸必须为正数。");
        }

        int required = CanvasWidth * CanvasHeight * 4;
        if (canvas.Length < required)
        {
            throw new ArgumentException("画布缓冲区尺寸不足。", nameof(canvas));
        }

        if (content.Length < contentWidth * contentHeight * 4)
        {
            throw new ArgumentException("内容缓冲区尺寸不足。", nameof(content));
        }

        Array.Copy(_backdrop, canvas, _backdrop.Length);

        double rectLeft = _layout.ContentX;
        double rectTop = _layout.ContentY;
        double rectWidth = _layout.ContentWidth;
        double rectHeight = _layout.ContentHeight;
        double radius = _layout.CornerRadius;
        int left = Math.Max((int)Math.Floor(rectLeft), 0);
        int top = Math.Max((int)Math.Floor(rectTop), 0);
        int right = Math.Min(
            (int)Math.Ceiling(rectLeft + rectWidth),
            CanvasWidth);
        int bottom = Math.Min(
            (int)Math.Ceiling(rectTop + rectHeight),
            CanvasHeight);

        for (int y = top; y < bottom; y++)
        {
            // 行内逐像素逆映射：画布像素 → 内容归一化 → 源像素（双线性）。
            double sourceY = (y + 0.5 - rectTop) / rectHeight * contentHeight - 0.5;
            sourceY = Math.Clamp(sourceY, 0, contentHeight - 1);
            int sy0 = (int)Math.Floor(sourceY);
            int sy1 = Math.Min(sy0 + 1, contentHeight - 1);
            double fy = sourceY - sy0;

            int rowOffset = y * CanvasWidth * 4;
            for (int x = left; x < right; x++)
            {
                double signedDistance = RoundedRectSignedDistance(
                    x + 0.5,
                    y + 0.5,
                    rectLeft,
                    rectTop,
                    rectWidth,
                    rectHeight,
                    radius);
                double coverage = Math.Clamp(0.5 - signedDistance, 0, 1);
                if (coverage <= 0)
                {
                    continue;
                }

                double sourceX = (x + 0.5 - rectLeft) / rectWidth * contentWidth - 0.5;
                sourceX = Math.Clamp(sourceX, 0, contentWidth - 1);
                int sx0 = (int)Math.Floor(sourceX);
                int sx1 = Math.Min(sx0 + 1, contentWidth - 1);
                double fx = sourceX - sx0;

                int topLeft = (sy0 * contentWidth + sx0) * 4;
                int topRight = (sy0 * contentWidth + sx1) * 4;
                int bottomLeft = (sy1 * contentWidth + sx0) * 4;
                int bottomRight = (sy1 * contentWidth + sx1) * 4;
                int destination = rowOffset + x * 4;

                for (int channel = 0; channel < 3; channel++)
                {
                    double sampled =
                        content[topLeft + channel] * (1 - fx) * (1 - fy)
                        + content[topRight + channel] * fx * (1 - fy)
                        + content[bottomLeft + channel] * (1 - fx) * fy
                        + content[bottomRight + channel] * fx * fy;
                    canvas[destination + channel] = (byte)Math.Round(
                        sampled * coverage
                        + canvas[destination + channel] * (1 - coverage));
                }

                canvas[destination + 3] = 255;
            }
        }
    }

    private void BuildBackdrop(CanvasAppearance appearance)
    {
        var background = appearance.Background.Components;
        byte backgroundB = ToByte(background.Blue);
        byte backgroundG = ToByte(background.Green);
        byte backgroundR = ToByte(background.Red);
        for (int offset = 0; offset < _backdrop.Length; offset += 4)
        {
            _backdrop[offset] = backgroundB;
            _backdrop[offset + 1] = backgroundG;
            _backdrop[offset + 2] = backgroundR;
            _backdrop[offset + 3] = 255;
        }

        if (appearance.ShadowStrength > 0)
        {
            DrawShadow(appearance.ShadowStrength);
        }

        if (appearance.BorderWidthFraction > 0)
        {
            DrawBorder(appearance);
        }
    }

    /// <summary>
    /// 内容矩形外圈的柔和投影：用圆角矩形的有向距离场直接估算衰减，
    /// 避免逐帧模糊；内容稍后会把投影中心区域盖住。
    /// </summary>
    private void DrawShadow(double strength)
    {
        double left = _layout.ContentX;
        double top = _layout.ContentY;
        double width = _layout.ContentWidth;
        double height = _layout.ContentHeight;
        double radius = _layout.CornerRadius;
        double strengthAlpha = Math.Clamp(strength, 0, 1) * 0.5;
        int top_ = Math.Max((int)Math.Floor(top - _shadowRadius), 0);
        int bottom = Math.Min(
            (int)Math.Ceiling(top + height + _shadowRadius),
            CanvasHeight);
        int left_ = Math.Max((int)Math.Floor(left - _shadowRadius), 0);
        int right = Math.Min(
            (int)Math.Ceiling(left + width + _shadowRadius),
            CanvasWidth);

        for (int y = top_; y < bottom; y++)
        {
            for (int x = left_; x < right; x++)
            {
                double distance = RoundedRectSignedDistance(
                    x + 0.5,
                    y + 0.5,
                    left,
                    top,
                    width,
                    height,
                    radius);
                if (distance >= _shadowRadius)
                {
                    continue;
                }

                double falloff = Math.Clamp(1 - distance / _shadowRadius, 0, 1);
                double alpha = strengthAlpha * falloff * falloff;
                if (alpha <= 0)
                {
                    continue;
                }

                int offset = (y * CanvasWidth + x) * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    _backdrop[offset + channel] = (byte)Math.Round(
                        _backdrop[offset + channel] * (1 - alpha));
                }
            }
        }
    }

    /// <summary>沿内容圆角矩形外缘画一圈描边（只画在内容之外，不受内容覆盖）。</summary>
    private void DrawBorder(CanvasAppearance appearance)
    {
        var color = appearance.BorderColor.Components;
        byte borderB = ToByte(color.Blue);
        byte borderG = ToByte(color.Green);
        byte borderR = ToByte(color.Red);
        double left = _layout.ContentX;
        double top = _layout.ContentY;
        double width = _layout.ContentWidth;
        double height = _layout.ContentHeight;
        double radius = _layout.CornerRadius;
        double thickness = Math.Max(_layout.BorderWidth, 1);
        int top_ = Math.Max((int)Math.Floor(top - thickness), 0);
        int bottom = Math.Min(
            (int)Math.Ceiling(top + height + thickness),
            CanvasHeight);
        int left_ = Math.Max((int)Math.Floor(left - thickness), 0);
        int right = Math.Min(
            (int)Math.Ceiling(left + width + thickness),
            CanvasWidth);

        for (int y = top_; y < bottom; y++)
        {
            for (int x = left_; x < right; x++)
            {
                double distance = RoundedRectSignedDistance(
                    x + 0.5,
                    y + 0.5,
                    left,
                    top,
                    width,
                    height,
                    radius);
                if (distance < 0 || distance > thickness)
                {
                    continue;
                }

                // 衰减带覆盖整个 [0, thickness]：带宽随描边宽度伸缩，
                // 而不是固定 1px 细线悬浮在内容外。
                double half = Math.Max(thickness / 2, 0.5);
                double coverage = Math.Clamp(1 - Math.Abs(distance - half) / half, 0, 1);
                if (coverage <= 0)
                {
                    continue;
                }

                int offset = (y * CanvasWidth + x) * 4;
                _backdrop[offset] = (byte)Math.Round(
                    borderB * coverage + _backdrop[offset] * (1 - coverage));
                _backdrop[offset + 1] = (byte)Math.Round(
                    borderG * coverage + _backdrop[offset + 1] * (1 - coverage));
                _backdrop[offset + 2] = (byte)Math.Round(
                    borderR * coverage + _backdrop[offset + 2] * (1 - coverage));
            }
        }
    }

    /// <summary>圆角矩形有向距离场：负值在矩形内部，单位为像素。</summary>
    internal static double RoundedRectSignedDistance(
        double x,
        double y,
        double left,
        double top,
        double width,
        double height,
        double radius)
    {
        double centerX = left + width / 2;
        double centerY = top + height / 2;
        double halfWidth = width / 2;
        double halfHeight = height / 2;
        double clampedRadius = Math.Max(
            Math.Min(radius, Math.Min(halfWidth, halfHeight)),
            0);
        double qx = Math.Abs(x - centerX) - halfWidth + clampedRadius;
        double qy = Math.Abs(y - centerY) - halfHeight + clampedRadius;
        double outsideX = Math.Max(qx, 0);
        double outsideY = Math.Max(qy, 0);
        double outside = Math.Sqrt(outsideX * outsideX + outsideY * outsideY);
        double inside = Math.Min(Math.Max(qx, qy), 0);
        return outside + inside - clampedRadius;
    }

    private static byte ToByte(double value) =>
        (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);
}
