using DogSC.Core.Media;

namespace DogSC.Core.Editor;

/// <summary>
/// 缩放后的有效裁切区域（归一化坐标）。裁切框会被夹在画面内，
/// 因此靠近边缘的焦点不会被强行居中；预览、导出和光标变换共用这份结果。
/// </summary>
public readonly record struct ZoomCrop(
    double Left,
    double Top,
    double Width,
    double Height)
{
    public static ZoomCrop For(double scale, NormalizedPoint focus)
    {
        double clampedScale = double.IsFinite(scale)
            ? Math.Clamp(scale, 1, ZoomClip.MaximumScale)
            : 1;
        double size = 1 / clampedScale;
        double clampedFocusX = Math.Clamp(focus.X, 0, 1);
        double clampedFocusY = Math.Clamp(focus.Y, 0, 1);
        return new ZoomCrop(
            Math.Clamp(clampedFocusX - size / 2, 0, 1 - size),
            Math.Clamp(clampedFocusY - size / 2, 0, 1 - size),
            size,
            size);
    }

    public NormalizedPoint EffectiveFocus =>
        new(Left + Width / 2, Top + Height / 2);

    public bool Contains(NormalizedPoint point) =>
        point.X >= Left - 1e-9
        && point.X <= Left + Width + 1e-9
        && point.Y >= Top - 1e-9
        && point.Y <= Top + Height + 1e-9;

    public NormalizedPoint MapPoint(NormalizedPoint point) =>
        new((point.X - Left) / Width, (point.Y - Top) / Height);
}
