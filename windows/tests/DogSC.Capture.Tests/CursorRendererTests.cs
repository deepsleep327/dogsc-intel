using DogSC.Capture.Export;
using DogSC.Core.Editor;
using DogSC.Core.Media;
using Xunit;

namespace DogSC.Capture.Tests;

public class CursorRendererTests
{
    [Fact]
    public void 绘制白色指针并保留背景()
    {
        const int width = 120;
        const int height = 120;
        byte[] frame = new byte[width * height * 4];

        CursorRenderer.Draw(
            frame,
            width,
            height,
            new PointerSample(
                new NormalizedPoint(0.5, 0.5),
                ClickLocation: null,
                ClickProgress: 0));

        Assert.Equal(0, frame[0]);
        Assert.Equal(0, frame[1]);
        Assert.Equal(0, frame[2]);
        Assert.True(CountWhite(frame) > 10, "指针箭头应产生白色像素。");
    }

    [Fact]
    public void 点击波纹增加绘制像素()
    {
        const int width = 160;
        const int height = 160;
        byte[] arrowOnly = new byte[width * height * 4];
        byte[] clicked = new byte[width * height * 4];

        CursorRenderer.Draw(
            arrowOnly,
            width,
            height,
            new PointerSample(
                new NormalizedPoint(0.5, 0.5),
                ClickLocation: null,
                ClickProgress: 0));
        CursorRenderer.Draw(
            clicked,
            width,
            height,
            new PointerSample(
                new NormalizedPoint(0.5, 0.5),
                new NormalizedPoint(0.3, 0.3),
                ClickProgress: 0.4));

        Assert.True(
            CountNonBlack(clicked) > CountNonBlack(arrowOnly),
            "点击波纹应增加绘制的像素。");
    }

    private static int CountWhite(byte[] frame)
    {
        int count = 0;
        for (int index = 0; index + 3 < frame.Length; index += 4)
        {
            if (frame[index] > 200 && frame[index + 1] > 200 && frame[index + 2] > 200)
            {
                count++;
            }
        }

        return count;
    }

    private static int CountNonBlack(byte[] frame)
    {
        int count = 0;
        for (int index = 0; index + 3 < frame.Length; index += 4)
        {
            if (frame[index] != 0 || frame[index + 1] != 0 || frame[index + 2] != 0)
            {
                count++;
            }
        }

        return count;
    }
}

public class BgraScalerTests
{
    [Fact]
    public void 双线性缩放保持四角颜色()
    {
        byte[] source =
        [
            0, 0, 0, 255,
            0, 0, 200, 255,
            0, 200, 0, 255,
            200, 0, 0, 255,
        ];

        byte[] target = BgraScaler.Scale(source, 2, 2, 4, 4);

        Assert.Equal(4 * 4 * 4, target.Length);
        Assert.Equal(0, target[2]);
        int bottomRight = (3 * 4 + 3) * 4;
        Assert.True(target[bottomRight] > 150, "右下角应接近源图右下角颜色。");
    }

    [Fact]
    public void 缩放渲染放大指定焦点区域()
    {
        const int width = 4;
        const int height = 4;
        byte[] source = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width + x) * 4;
                if (x < 2)
                {
                    // 左半红色
                    source[offset + 2] = 255;
                }
                else
                {
                    // 右半绿色
                    source[offset + 1] = 255;
                }
            }
        }

        byte[] target = BgraZoomRenderer.Apply(
            source,
            width,
            height,
            scale: 2,
            focus: new NormalizedPoint(0.75, 0.5));

        int center = ((height / 2) * width + width / 2) * 4;
        Assert.True(target[center + 1] > 200, "中心应采到右半绿色区域。");
        Assert.True(target[center + 2] < 50, "中心不应保留红色。");
    }
}
