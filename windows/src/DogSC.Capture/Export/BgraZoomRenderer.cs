using DogSC.Core.Editor;
using DogSC.Core.Media;

namespace DogSC.Capture.Export;

/// <summary>按缩放状态从画面中心（或指定焦点）裁出区域并放大到原尺寸。</summary>
public static class BgraZoomRenderer
{
    public static byte[] Apply(
        byte[] source,
        int width,
        int height,
        double scale,
        NormalizedPoint focus)
    {
        if (scale <= 1.0001 || width <= 0 || height <= 0)
        {
            return source;
        }

        double clampedScale = Math.Clamp(scale, 1.0001, ZoomClip.MaximumScale);
        ZoomCrop crop = ZoomCrop.For(clampedScale, focus);
        double cropWidth = crop.Width * width;
        double cropHeight = crop.Height * height;

        var target = new byte[width * height * 4];
        BgraScaler.CropAndScale(
            source,
            width,
            height,
            crop.Left * width,
            crop.Top * height,
            cropWidth,
            cropHeight,
            target,
            width,
            height);
        return target;
    }
}
