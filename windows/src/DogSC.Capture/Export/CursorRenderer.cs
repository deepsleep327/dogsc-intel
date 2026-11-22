using DogSC.Core.Editor;
using DogSC.Core.Project;
using DogSC.Core.Styling;

namespace DogSC.Capture.Export;

/// <summary>
/// 把指针箭头与点击波纹直接画进 BGRA 帧。
/// 坐标是录制画面的归一化位置，因此缩放后的导出尺寸仍然对齐。
/// </summary>
public static class CursorRenderer
{
    private static readonly (double X, double Y)[] Arrow =
    [
        (0, 0),
        (0, 18),
        (4.2, 14),
        (7.2, 20),
        (10.5, 19),
        (7.5, 13),
        (11.5, 13),
    ];

    public static void Draw(
        byte[] bgra,
        int width,
        int height,
        PointerSample sample,
        double zoomScale = 1,
        CursorAppearance? cursor = null)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
        {
            return;
        }

        // 静止隐藏：Visible=false 时不绘制箭头与点击反馈。
        if (!sample.Visible)
        {
            return;
        }

        CursorAppearance options = cursor ?? new CursorAppearance();
        double size = Math.Clamp(
            Math.Min(width, height) / 1080.0 * 22.0
                * Math.Clamp(zoomScale, 1, ZoomClip.MaximumScale)
                * options.SizeScale,
            12,
            128);
        double scale = size / 20.0;
        double tipX = sample.Location.X * width;
        double tipY = sample.Location.Y * height;

        var points = new (double X, double Y)[Arrow.Length];
        for (int index = 0; index < Arrow.Length; index++)
        {
            points[index] = (
                tipX + Arrow[index].X * scale,
                tipY + Arrow[index].Y * scale);
        }

        if (sample.ClickLocation is { } click
            && sample.ClickProgress is >= 0 and < 1)
        {
            double progress = Math.Clamp(sample.ClickProgress, 0, 1);
            ColorComponents clickColor = options.ClickColor.Components;
            byte alpha = (byte)Math.Clamp(
                (int)Math.Round(210 * (1 - progress) * options.ClickOpacity),
                0,
                255);
            double radius = (7 + 26 * progress) * scale * options.ClickSizeScale;
            if (alpha > 0 && radius > 0)
            {
                DrawRing(
                    bgra,
                    width,
                    height,
                    click.X * width,
                    click.Y * height,
                    radius,
                    Math.Max(1.2, 2.2 * scale),
                    (
                        ToByte(clickColor.Red),
                        ToByte(clickColor.Green),
                        ToByte(clickColor.Blue)),
                    alpha);
            }
        }

        FillPolygon(bgra, width, height, points, (255, 255, 255), 255);
        double outline = Math.Max(1.1, 1.5 * scale);
        for (int index = 0; index < points.Length; index++)
        {
            DrawSegment(
                bgra,
                width,
                height,
                points[index],
                points[(index + 1) % points.Length],
                outline,
                (10, 10, 12),
                255);
        }
    }

    private static byte ToByte(double value) =>
        (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);

    private static void FillPolygon(
        byte[] bgra,
        int width,
        int height,
        (double X, double Y)[] points,
        (byte R, byte G, byte B) color,
        byte alpha)
    {
        double minX = points.Min(point => point.X);
        double maxX = points.Max(point => point.X);
        double minY = points.Min(point => point.Y);
        double maxY = points.Max(point => point.Y);
        int left = Math.Max((int)Math.Floor(minX), 0);
        int right = Math.Min((int)Math.Ceiling(maxX), width - 1);
        int top = Math.Max((int)Math.Floor(minY), 0);
        int bottom = Math.Min((int)Math.Ceiling(maxY), height - 1);

        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                if (Contains(points, x + 0.5, y + 0.5))
                {
                    BlendPixel(bgra, width, height, x, y, color, alpha);
                }
            }
        }
    }

    private static bool Contains(
        (double X, double Y)[] points,
        double x,
        double y)
    {
        bool inside = false;
        for (int index = 0, previous = points.Length - 1;
             index < points.Length;
             previous = index++)
        {
            (double X, double Y) current = points[index];
            (double X, double Y) before = points[previous];
            bool crosses = (current.Y > y) != (before.Y > y)
                && x < (before.X - current.X) * (y - current.Y)
                    / (before.Y - current.Y) + current.X;
            if (crosses)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static void DrawSegment(
        byte[] bgra,
        int width,
        int height,
        (double X, double Y) start,
        (double X, double Y) end,
        double thickness,
        (byte R, byte G, byte B) color,
        byte alpha)
    {
        double half = Math.Max(thickness / 2, 0.5);
        int left = Math.Max((int)Math.Floor(Math.Min(start.X, end.X) - half), 0);
        int right = Math.Min((int)Math.Ceiling(Math.Max(start.X, end.X) + half), width - 1);
        int top = Math.Max((int)Math.Floor(Math.Min(start.Y, end.Y) - half), 0);
        int bottom = Math.Min((int)Math.Ceiling(Math.Max(start.Y, end.Y) + half), height - 1);

        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double lengthSquared = dx * dx + dy * dy;
        if (lengthSquared <= 1e-9)
        {
            return;
        }

        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                double px = x + 0.5 - start.X;
                double py = y + 0.5 - start.Y;
                double t = Math.Clamp((px * dx + py * dy) / lengthSquared, 0, 1);
                double nearestX = start.X + dx * t;
                double nearestY = start.Y + dy * t;
                double distanceX = x + 0.5 - nearestX;
                double distanceY = y + 0.5 - nearestY;
                if (distanceX * distanceX + distanceY * distanceY
                    <= half * half)
                {
                    BlendPixel(bgra, width, height, x, y, color, alpha);
                }
            }
        }
    }

    private static void DrawRing(
        byte[] bgra,
        int width,
        int height,
        double centerX,
        double centerY,
        double radius,
        double thickness,
        (byte R, byte G, byte B) color,
        byte alpha)
    {
        double half = Math.Max(thickness / 2, 0.5);
        int left = Math.Max((int)Math.Floor(centerX - radius - half), 0);
        int right = Math.Min((int)Math.Ceiling(centerX + radius + half), width - 1);
        int top = Math.Max((int)Math.Floor(centerY - radius - half), 0);
        int bottom = Math.Min((int)Math.Ceiling(centerY + radius + half), height - 1);

        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                double dx = x + 0.5 - centerX;
                double dy = y + 0.5 - centerY;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (Math.Abs(distance - radius) <= half)
                {
                    BlendPixel(bgra, width, height, x, y, color, alpha);
                }
            }
        }
    }

    private static void BlendPixel(
        byte[] bgra,
        int width,
        int height,
        int x,
        int y,
        (byte R, byte G, byte B) color,
        byte alpha)
    {
        if (x < 0 || y < 0 || x >= width || y >= height || alpha == 0)
        {
            return;
        }

        int offset = (y * width + x) * 4;
        if (alpha == 255)
        {
            bgra[offset] = color.B;
            bgra[offset + 1] = color.G;
            bgra[offset + 2] = color.R;
            bgra[offset + 3] = 255;
            return;
        }

        int inverse = 255 - alpha;
        bgra[offset] = (byte)((color.B * alpha + bgra[offset] * inverse) / 255);
        bgra[offset + 1] =
            (byte)((color.G * alpha + bgra[offset + 1] * inverse) / 255);
        bgra[offset + 2] =
            (byte)((color.R * alpha + bgra[offset + 2] * inverse) / 255);
        bgra[offset + 3] = 255;
    }
}
