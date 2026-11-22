using System.Text.Json;
using DogSC.Core.Editor;
using Xunit;

namespace DogSC.Core.Tests;

public class ZoomEasingTests
{
    [Theory]
    [InlineData(ZoomEasing.Smooth)]
    [InlineData(ZoomEasing.Linear)]
    [InlineData(ZoomEasing.EaseIn)]
    [InlineData(ZoomEasing.EaseOut)]
    [InlineData(ZoomEasing.Quadratic)]
    [InlineData(ZoomEasing.Cubic)]
    [InlineData(ZoomEasing.Quintic)]
    [InlineData(ZoomEasing.Spring)]
    public void 所有曲线在端点处收敛(ZoomEasing easing)
    {
        Assert.Equal(0, ZoomTrack.ApplyEasing(0, easing), precision: 9);
        Assert.Equal(1, ZoomTrack.ApplyEasing(1, easing), precision: 9);
    }

    [Fact]
    public void 控制柄越陡起步越慢()
    {
        double linear = ZoomTrack.ApplyEasing(0.25, ZoomEasing.Linear);
        double cubic = ZoomTrack.ApplyEasing(0.25, ZoomEasing.Cubic);
        double quintic = ZoomTrack.ApplyEasing(0.25, ZoomEasing.Quintic);

        Assert.Equal(0.25, linear, precision: 9);
        Assert.True(cubic < linear);
        Assert.True(quintic < cubic);
    }

    [Fact]
    public void 对称缓动在中点到达一半进度()
    {
        Assert.Equal(0.5, ZoomTrack.ApplyEasing(0.5, ZoomEasing.Quadratic), precision: 6);
        Assert.Equal(0.5, ZoomTrack.ApplyEasing(0.5, ZoomEasing.Cubic), precision: 6);
        Assert.Equal(0.5, ZoomTrack.ApplyEasing(0.5, ZoomEasing.Quintic), precision: 6);
    }

    [Fact]
    public void 弹簧起步快且窗口末端精确收敛()
    {
        Assert.True(ZoomEasingCurves.Spring(0.5) > 0.75);
        Assert.True(ZoomEasingCurves.Spring(0.9) > 0.95);
        // ζ≈0.935 与 macOS 默认弹簧一致：窗口内不越出目标。
        Assert.True(ZoomEasingCurves.Spring(0.9) < 1);
        Assert.Equal(1, ZoomEasingCurves.Spring(1), precision: 9);
    }

    [Fact]
    public void 贝塞尔控制柄被钳制在零到一()
    {
        var curve = new ZoomBezierCurve(-0.5, 2, 1.5, -1);

        Assert.Equal(0, curve.X1);
        Assert.Equal(1, curve.Y1);
        Assert.Equal(1, curve.X2);
        Assert.Equal(0, curve.Y2);
    }

    [Fact]
    public void 超平控制柄下二分仍然收敛()
    {
        // 控制柄几乎水平时牛顿迭代可能失效，二分必须兜底。
        var flat = new ZoomBezierCurve(0.5, 0, 0.5, 1);
        double value = flat.Value(0.5);

        Assert.True(value is > 0.4 and < 0.6);
    }

    [Fact]
    public void 缩放片段缓动JSON往返()
    {
        foreach (ZoomEasing easing in Enum.GetValues<ZoomEasing>())
        {
            var clip = new ZoomClip(Guid.NewGuid(), 1, 2, 2, 0.5, 0.5, easing);
            string json = JsonSerializer.Serialize(clip, ProjectJsonOptions());

            var decoded = JsonSerializer.Deserialize<ZoomClip>(json, ProjectJsonOptions());

            Assert.NotNull(decoded);
            Assert.Equal(easing, decoded!.Easing);
        }
    }

    [Fact]
    public void 未知缓动字面量回落到平滑()
    {
        const string json = """{"id":"00000000-0000-4000-8000-000000000002","startTime":0,"duration":2,"scale":2,"easing":"mystic"}""";

        var decoded = JsonSerializer.Deserialize<ZoomClip>(json, ProjectJsonOptions());

        Assert.NotNull(decoded);
        Assert.Equal(ZoomEasing.Smooth, decoded!.Easing);
    }

    [Fact]
    public void 旧版缓动字面量继续可读()
    {
        foreach ((string literal, ZoomEasing expected) in new[]
        {
            ("smooth", ZoomEasing.Smooth),
            ("linear", ZoomEasing.Linear),
            ("easeIn", ZoomEasing.EaseIn),
            ("easeOut", ZoomEasing.EaseOut),
        })
        {
            string json = $$"""{"id":"00000000-0000-4000-8000-000000000003","startTime":0,"duration":2,"scale":2,"easing":"{{literal}}"}""";

            var decoded = JsonSerializer.Deserialize<ZoomClip>(json, ProjectJsonOptions());

            Assert.NotNull(decoded);
            Assert.Equal(expected, decoded!.Easing);
        }
    }

    private static JsonSerializerOptions ProjectJsonOptions() =>
        DogSC.Core.Serialization.ProjectJson.Options;
}
