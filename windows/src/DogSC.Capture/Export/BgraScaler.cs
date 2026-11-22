namespace DogSC.Capture.Export;

/// <summary>
/// 把解码帧从源尺寸双线性缩放到导出尺寸。
/// Source Reader 能直接输出目标尺寸时不会走到这里。
/// </summary>
public static class BgraScaler
{
    public static byte[] Scale(
        byte[] source,
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight)
    {
        var target = new byte[targetWidth * targetHeight * 4];
        ScaleInto(
            source,
            sourceWidth,
            sourceHeight,
            target,
            targetWidth,
            targetHeight);
        return target;
    }

    public static void ScaleInto(
        byte[] source,
        int sourceWidth,
        int sourceHeight,
        byte[] target,
        int targetWidth,
        int targetHeight)
    {
        CropAndScale(
            source,
            sourceWidth,
            sourceHeight,
            0,
            0,
            sourceWidth,
            sourceHeight,
            target,
            targetWidth,
            targetHeight);
    }

    /// <summary>从源画面裁出一块区域并缩放到目标尺寸。</summary>
    public static void CropAndScale(
        byte[] source,
        int sourceWidth,
        int sourceHeight,
        double cropLeft,
        double cropTop,
        double cropWidth,
        double cropHeight,
        byte[] target,
        int targetWidth,
        int targetHeight)
    {
        if (sourceWidth <= 0
            || sourceHeight <= 0
            || targetWidth <= 0
            || targetHeight <= 0
            || cropWidth <= 0
            || cropHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        }

        int requiredSource = sourceWidth * sourceHeight * 4;
        int requiredTarget = targetWidth * targetHeight * 4;
        if (source.Length < requiredSource || target.Length < requiredTarget)
        {
            throw new ArgumentException("缩放缓冲区尺寸不足。");
        }

        for (int y = 0; y < targetHeight; y++)
        {
            double sourceY = cropTop
                + (y + 0.5) * cropHeight / targetHeight - 0.5;
            sourceY = Math.Clamp(sourceY, 0, sourceHeight - 1);
            int y0 = (int)Math.Floor(sourceY);
            int y1 = Math.Min(y0 + 1, sourceHeight - 1);
            double fy = sourceY - y0;

            for (int x = 0; x < targetWidth; x++)
            {
                double sourceX = cropLeft
                    + (x + 0.5) * cropWidth / targetWidth - 0.5;
                sourceX = Math.Clamp(sourceX, 0, sourceWidth - 1);
                int x0 = (int)Math.Floor(sourceX);
                int x1 = Math.Min(x0 + 1, sourceWidth - 1);
                double fx = sourceX - x0;

                int topLeft = (y0 * sourceWidth + x0) * 4;
                int topRight = (y0 * sourceWidth + x1) * 4;
                int bottomLeft = (y1 * sourceWidth + x0) * 4;
                int bottomRight = (y1 * sourceWidth + x1) * 4;
                int destination = (y * targetWidth + x) * 4;

                double wTopLeft = (1 - fx) * (1 - fy);
                double wTopRight = fx * (1 - fy);
                double wBottomLeft = (1 - fx) * fy;
                double wBottomRight = fx * fy;

                for (int channel = 0; channel < 4; channel++)
                {
                    double value = source[topLeft + channel] * wTopLeft
                        + source[topRight + channel] * wTopRight
                        + source[bottomLeft + channel] * wBottomLeft
                        + source[bottomRight + channel] * wBottomRight;
                    target[destination + channel] = (byte)Math.Clamp(
                        Math.Round(value),
                        0,
                        255);
                }
            }
        }
    }
}
