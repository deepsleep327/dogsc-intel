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
    public byte[] Compose(
        byte[] content,
        int contentWidth,
        int contentHeight,
        CanvasMockupKind mockup = CanvasMockupKind.None)
    {
        var canvas = new byte[_backdrop.Length];
        ComposeInto(content, contentWidth, contentHeight, canvas, mockup);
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
        byte[] canvas,
        CanvasMockupKind mockup = CanvasMockupKind.None)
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
        double mockupLeft = rectLeft;
        double mockupTop = rectTop;
        double mockupWidth = rectWidth;
        double mockupHeight = rectHeight;
        double mockupRadius = radius;
        double mockupCoverage = 1;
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

        if (mockup == CanvasMockupKind.Window)
        {
            DrawWindowMockup(
                canvas,
                mockupLeft,
                mockupTop,
                mockupWidth,
                mockupHeight,
                mockupRadius);
        }
    }

    /// <summary>
    /// 窗口拟物外框：内容顶部画一条浅色标题带 + 左上三色圆点（红黄绿）。
    /// 在内容合成之后叠加；标题带不透明度随行渐变，避免盖死内容上缘。
    /// </summary>
    private void DrawWindowMockup(
        byte[] canvas,
        double left,
        double top,
        double width,
        double height,
        double radius)
    {
        int bandHeight = Math.Max((int)Math.Round(height * 0.055), 18);
        int top_ = Math.Max((int)Math.Floor(top), 0);
        int bottom = Math.Min(
            (int)Math.Ceiling(top + bandHeight),
            CanvasHeight);
        int left_ = Math.Max((int)Math.Floor(left), 0);
        int right = Math.Min(
            (int)Math.Ceiling(left + width),
            CanvasWidth);

        for (int y = top_; y < bottom; y++)
        {
            double inner = Math.Clamp((y + 0.5 - top) / bandHeight, 0, 1);
            double bandAlpha = 0.92 * Math.Clamp(2.2 - inner * 2.2, 0, 1);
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
                double coverage = Math.Clamp(0.5 - distance, 0, 1);
                if (coverage <= 0)
                {
                    continue;
                }

                int offset = (y * CanvasWidth + x) * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    canvas[offset + channel] = (byte)Math.Round(
                        246 * bandAlpha + canvas[offset + channel] * (1 - bandAlpha));
                }
            }
        }

        double dotRadius = Math.Max(bandHeight * 0.19, 4);
        double dotCenterY = top + bandHeight / 2.0;
        double dotCenterX = left + bandHeight * 0.95;
        var dots = new byte[]
        {
            0xFF, 0x5F, 0x57,
            0xFE, 0xBC, 0x2E,
            0x28, 0xC8, 0x40,
        };
        for (int dot = 0; dot < 3; dot++)
        {
            double centerX = dotCenterX + dot * (dotRadius * 3.1);
            byte b = dots[dot * 3];
            byte g = dots[dot * 3 + 1];
            byte r = dots[dot * 3 + 2];
            int dotTop = Math.Max((int)Math.Floor(dotCenterY - dotRadius - 1), 0);
            int dotBottom = Math.Min(
                (int)Math.Ceiling(dotCenterY + dotRadius + 1),
                CanvasHeight);
            int dotLeft = Math.Max((int)Math.Floor(centerX - dotRadius - 1), 0);
            int dotRight = Math.Min(
                (int)Math.Ceiling(centerX + dotRadius + 1),
                CanvasWidth);
            for (int y = dotTop; y < dotBottom; y++)
            {
                for (int x = dotLeft; x < dotRight; x++)
                {
                    double dx = x + 0.5 - centerX;
                    double dy = y + 0.5 - dotCenterY;
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    double coverage = Math.Clamp(dotRadius - distance, 0, 1);
                    if (coverage <= 0)
                    {
                        continue;
                    }

                    int offset = (y * CanvasWidth + x) * 4;
                    double sourceB = b;
                    double sourceG = g;
                    double sourceR = r;
                    canvas[offset] = (byte)Math.Round(
                        sourceB * coverage + canvas[offset] * (1 - coverage));
                    canvas[offset + 1] = (byte)Math.Round(
                        sourceG * coverage + canvas[offset + 1] * (1 - coverage));
                    canvas[offset + 2] = (byte)Math.Round(
                        sourceR * coverage + canvas[offset + 2] * (1 - coverage));
                }
            }
        }
    }

    private void BuildBackdrop(CanvasAppearance appearance)
    {
        if (!TryBuildWallpaperBackdrop(appearance))
        {
            BuildSolidBackdrop(appearance.Background);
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

    /// <summary>纯色底（默认路径，与无壁纸版本逐像素一致）。</summary>
    private void BuildSolidBackdrop(HexColor background)
    {
        var components = background.Components;
        byte backgroundB = ToByte(components.Blue);
        byte backgroundG = ToByte(components.Green);
        byte backgroundR = ToByte(components.Red);
        for (int offset = 0; offset < _backdrop.Length; offset += 4)
        {
            _backdrop[offset] = backgroundB;
            _backdrop[offset + 1] = backgroundG;
            _backdrop[offset + 2] = backgroundR;
            _backdrop[offset + 3] = 255;
        }
    }

    /// <summary>
    /// 壁纸背景：cover 裁切铺满画布 + 可选模糊；文件缺失/解码失败时
    /// 回退纯色并返回 false。
    /// </summary>
    private bool TryBuildWallpaperBackdrop(CanvasAppearance appearance)
    {
        if (appearance.BackgroundKind != CanvasBackgroundKind.Image
            || string.IsNullOrWhiteSpace(appearance.BackgroundImagePath)
            || !File.Exists(appearance.BackgroundImagePath))
        {
            return false;
        }

        try
        {
            byte[] wallpaper = ImageFrameReader.DecodeToBgra(
                appearance.BackgroundImagePath,
                out int wallpaperWidth,
                out int wallpaperHeight);
            byte[] cover = CoverCrop(
                wallpaper,
                wallpaperWidth,
                wallpaperHeight,
                CanvasWidth,
                CanvasHeight);
            double blur = Math.Clamp(appearance.BackgroundBlur, 0, 1);
            if (blur > 0)
            {
                cover = BlurApproximation(cover, CanvasWidth, CanvasHeight, blur);
            }

            Array.Copy(cover, _backdrop, _backdrop.Length);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>居中 cover 裁切：短边铺满、长边居中裁掉，双线性重采样。</summary>
    public static byte[] CoverCrop(
        byte[] source,
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || targetWidth <= 0 || targetHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), "裁切尺寸必须为正数。");
        }

        double scale = Math.Max(
            targetWidth / (double)sourceWidth,
            targetHeight / (double)sourceHeight);
        double scaledWidth = sourceWidth * scale;
        double scaledHeight = sourceHeight * scale;
        // cover 的居中偏移（scaled 空间），换算回源像素空间。
        double sourceOffsetX = (scaledWidth - targetWidth) / 2 / scale;
        double sourceOffsetY = (scaledHeight - targetHeight) / 2 / scale;
        double ratioX = sourceWidth / scaledWidth;
        double ratioY = sourceHeight / scaledHeight;

        var result = new byte[targetWidth * targetHeight * 4];
        for (int y = 0; y < targetHeight; y++)
        {
            double sourceY = (y + 0.5) * ratioY + sourceOffsetY - 0.5;
            sourceY = Math.Clamp(sourceY, 0, sourceHeight - 1);
            int sy0 = (int)Math.Floor(sourceY);
            int sy1 = Math.Min(sy0 + 1, sourceHeight - 1);
            double fy = sourceY - sy0;
            int rowOffset = y * targetWidth * 4;
            for (int x = 0; x < targetWidth; x++)
            {
                double sourceX = (x + 0.5) * ratioX + sourceOffsetX - 0.5;
                sourceX = Math.Clamp(sourceX, 0, sourceWidth - 1);
                int sx0 = (int)Math.Floor(sourceX);
                int sx1 = Math.Min(sx0 + 1, sourceWidth - 1);
                double fx = sourceX - sx0;

                int topLeft = (sy0 * sourceWidth + sx0) * 4;
                int topRight = (sy0 * sourceWidth + sx1) * 4;
                int bottomLeft = (sy1 * sourceWidth + sx0) * 4;
                int bottomRight = (sy1 * sourceWidth + sx1) * 4;
                int destination = rowOffset + x * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    result[destination + channel] = (byte)Math.Round(
                        source[topLeft + channel] * (1 - fx) * (1 - fy)
                        + source[topRight + channel] * fx * (1 - fy)
                        + source[bottomLeft + channel] * (1 - fx) * fy
                        + source[bottomRight + channel] * fx * fy);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 模糊近似：两次「降采样→双线性放大」，开销 O(像素) 且不依赖
    /// 滤波核；模糊强度决定最小采样尺寸（0.15-0.5）。
    /// </summary>
    internal static byte[] BlurApproximation(
        byte[] source,
        int width,
        int height,
        double strength)
    {
        double fraction = 0.5 - Math.Clamp(strength, 0, 1) * 0.35;
        int targetWidth = Math.Max((int)Math.Round(width * fraction), 2);
        int targetHeight = Math.Max((int)Math.Round(height * fraction), 2);
        // 多步渐进降采样：单步大跨度采样会有行对齐伪影（横向条纹），
        // 每步最多缩半的 box 平均叠加起来近似高斯模糊。
        byte[] current = source;
        int currentWidth = width;
        int currentHeight = height;
        while (currentWidth > targetWidth * 2 && currentHeight > targetHeight * 2)
        {
            int nextWidth = Math.Max(currentWidth / 2, targetWidth);
            int nextHeight = Math.Max(currentHeight / 2, targetHeight);
            current = Downsample(current, currentWidth, currentHeight, nextWidth, nextHeight);
            currentWidth = nextWidth;
            currentHeight = nextHeight;
        }

        current = Downsample(current, currentWidth, currentHeight, targetWidth, targetHeight);
        return CoverCrop(current, targetWidth, targetHeight, width, height);
    }

    public static byte[] DownsampleForDiag(byte[] s, int sw, int sh, int tw, int th) => Downsample(s, sw, sh, tw, th);

    private static byte[] Downsample(
        byte[] source,
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight)
    {
        if (targetWidth >= sourceWidth || targetHeight >= sourceHeight)
        {
            return CoverCrop(source, sourceWidth, sourceHeight, targetWidth, targetHeight);
        }

        // 2x2 均值盒滤波降采样（步长对齐，边缘夹取）。
        double scaleX = sourceWidth / (double)targetWidth;
        double scaleY = sourceHeight / (double)targetHeight;
        var result = new byte[targetWidth * targetHeight * 4];
        for (int y = 0; y < targetHeight; y++)
        {
            int top = Math.Clamp((int)(y * scaleY), 0, sourceHeight - 1);
            int bottom = Math.Clamp((int)((y + 1) * scaleY), top + 1, sourceHeight);
            for (int x = 0; x < targetWidth; x++)
            {
                int left = Math.Clamp((int)(x * scaleX), 0, sourceWidth - 1);
                int right = Math.Clamp((int)((x + 1) * scaleX), left + 1, sourceWidth);
                long sumB = 0, sumG = 0, sumR = 0;
                int count = 0;
                for (int sy = top; sy < bottom; sy++)
                {
                    int row = sy * sourceWidth * 4;
                    for (int sx = left; sx < right; sx++)
                    {
                        int offset = row + sx * 4;
                        sumB += source[offset];
                        sumG += source[offset + 1];
                        sumR += source[offset + 2];
                        count++;
                    }
                }

                int destination = (y * targetWidth + x) * 4;
                result[destination] = (byte)(sumB / count);
                result[destination + 1] = (byte)(sumG / count);
                result[destination + 2] = (byte)(sumR / count);
                result[destination + 3] = 255;
            }
        }

        return result;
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
