using DogSC.Core.Editor;
using DogSC.Core.Media;
using Xunit;

namespace DogSC.Core.Tests;

public class ZoomCropTests
{
    [Fact]
    public void 原始倍率时裁切覆盖整幅画面()
    {
        ZoomCrop crop = ZoomCrop.For(1, new NormalizedPoint(0.2, 0.8));

        Assert.Equal(0, crop.Left);
        Assert.Equal(0, crop.Top);
        Assert.Equal(1, crop.Width);
        Assert.Equal(1, crop.Height);
        NormalizedPoint mapped = crop.MapPoint(new NormalizedPoint(0.2, 0.8));
        Assert.Equal(0.2, mapped.X, precision: 5);
        Assert.Equal(0.8, mapped.Y, precision: 5);
    }

    [Fact]
    public void 中心焦点在放大后落到裁切中心()
    {
        ZoomCrop crop = ZoomCrop.For(2, new NormalizedPoint(0.5, 0.5));

        Assert.Equal(0.25, crop.Left, precision: 5);
        Assert.Equal(0.25, crop.Top, precision: 5);
        Assert.Equal(0.5, crop.Width, precision: 5);
        NormalizedPoint mapped = crop.MapPoint(new NormalizedPoint(0.5, 0.5));
        Assert.Equal(0.5, mapped.X, precision: 5);
        Assert.Equal(0.5, mapped.Y, precision: 5);
    }

    [Fact]
    public void 左边缘焦点不会被强行居中()
    {
        ZoomCrop crop = ZoomCrop.For(2, new NormalizedPoint(0.05, 0.5));

        Assert.Equal(0, crop.Left);
        Assert.Equal(0.25, crop.Top, precision: 5);
        NormalizedPoint mapped = crop.MapPoint(new NormalizedPoint(0.05, 0.5));
        Assert.Equal(0.1, mapped.X, precision: 5);
        Assert.Equal(0.5, mapped.Y, precision: 5);
        Assert.Equal(0.25, crop.EffectiveFocus.X, precision: 5);
    }

    [Fact]
    public void 右下边缘焦点按夹边裁切映射()
    {
        ZoomCrop crop = ZoomCrop.For(2, new NormalizedPoint(0.95, 0.95));

        Assert.Equal(0.5, crop.Left, precision: 5);
        Assert.Equal(0.5, crop.Top, precision: 5);
        NormalizedPoint mapped = crop.MapPoint(new NormalizedPoint(0.95, 0.95));
        Assert.Equal(0.9, mapped.X, precision: 5);
        Assert.Equal(0.9, mapped.Y, precision: 5);
    }

    [Fact]
    public void 裁切包含判断排除画面外指针()
    {
        ZoomCrop crop = ZoomCrop.For(2, new NormalizedPoint(0.05, 0.05));

        Assert.True(crop.Contains(new NormalizedPoint(0.2, 0.2)));
        Assert.False(crop.Contains(new NormalizedPoint(0.8, 0.8)));
    }
}
