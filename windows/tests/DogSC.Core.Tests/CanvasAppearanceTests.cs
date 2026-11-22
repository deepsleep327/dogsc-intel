using System.Text.Json;
using DogSC.Core.Editor;
using DogSC.Core.Project;
using DogSC.Core.Styling;
using Xunit;

namespace DogSC.Core.Tests;

public class CanvasAppearanceTests
{
    [Fact]
    public void 默认外观为恒等()
    {
        CanvasAppearance appearance = new();

        Assert.True(appearance.IsIdentity);
        Assert.Equal(HexColor.DefaultBackground, appearance.Background);
        Assert.Equal(HexColor.White, appearance.BorderColor);
    }

    [Fact]
    public void 默认布局内容铺满画布()
    {
        CanvasLayout layout = CanvasLayoutSolver.Solve(new CanvasAppearance(), 1920, 1080, 1920, 1080);

        Assert.True(layout.IsIdentity);
        Assert.Equal(1920, layout.CanvasWidth);
        Assert.Equal(1080, layout.CanvasHeight);
        Assert.Equal(0, layout.ContentX);
        Assert.Equal(0, layout.ContentY);
        Assert.Equal(1920, layout.ContentWidth);
        Assert.Equal(1080, layout.ContentHeight);
    }

    [Fact]
    public void 固定比例画布沿用预设短边()
    {
        var appearance = new CanvasAppearance(ratio: CanvasAspectRatio.Square);

        CanvasLayout layout = CanvasLayoutSolver.Solve(appearance, 1920, 1080, 1920, 1080);

        Assert.Equal(1080, layout.CanvasWidth);
        Assert.Equal(1080, layout.CanvasHeight);
        // 16:9 内容在正方形画布中上下留白居中。
        Assert.Equal(1080, layout.ContentWidth, precision: 2);
        Assert.Equal(1080 / (16.0 / 9), layout.ContentHeight, precision: 2);
        Assert.Equal(0, layout.ContentX, precision: 2);
        Assert.Equal((1080 - layout.ContentHeight) / 2, layout.ContentY, precision: 2);
    }

    [Fact]
    public void 竖屏比例产生纵向画布()
    {
        var appearance = new CanvasAppearance(ratio: CanvasAspectRatio.Portrait);

        CanvasLayout layout = CanvasLayoutSolver.Solve(appearance, 1920, 1080, 1920, 1080);

        Assert.Equal(1080, layout.CanvasWidth);
        Assert.Equal(1920, layout.CanvasHeight);
    }

    [Fact]
    public void 留白扩展画布并保持内容尺寸()
    {
        var appearance = new CanvasAppearance(padding: 0.05);

        CanvasLayout layout = CanvasLayoutSolver.Solve(appearance, 1920, 1080, 1920, 1080);

        // 自适应比例：内容保持 1920×1080，画布向四周扩展 54px 留白。
        Assert.Equal(1920 + 108, layout.CanvasWidth);
        Assert.Equal(1080 + 108, layout.CanvasHeight);
        Assert.Equal(54, layout.ContentX, precision: 2);
        Assert.Equal(54, layout.ContentY, precision: 2);
        Assert.Equal(1920, layout.ContentWidth, precision: 2);
        Assert.Equal(1080, layout.ContentHeight, precision: 2);
    }

    [Fact]
    public void 固定比例下留白产生背景条()
    {
        var appearance = new CanvasAppearance(
            ratio: CanvasAspectRatio.Square,
            padding: 0.05);

        CanvasLayout layout = CanvasLayoutSolver.Solve(appearance, 1920, 1080, 1920, 1080);

        // 正方形画布 1080×1080，内容缩进 54px 留白区域并信箱化，空隙为背景。
        Assert.Equal(1080, layout.CanvasWidth);
        Assert.Equal(1080, layout.CanvasHeight);
        Assert.Equal(972, layout.ContentWidth, precision: 2);
        Assert.Equal(972 / (16.0 / 9), layout.ContentHeight, precision: 2);
        Assert.Equal(54, layout.ContentX, precision: 2);
        Assert.Equal(54 + (972 - layout.ContentHeight) / 2, layout.ContentY, precision: 2);
    }

    [Fact]
    public void 圆角不会超过内容短边的一半()
    {
        var appearance = new CanvasAppearance(cornerRadius: 0.12);

        CanvasLayout layout = CanvasLayoutSolver.Solve(appearance, 1920, 1080, 1920, 1080);

        Assert.Equal(1080 * 0.12, layout.CornerRadius, precision: 2);
        Assert.True(layout.CornerRadius <= layout.ContentHeight / 2);
    }

    [Fact]
    public void 自定义比例被钳制到合法区间()
    {
        var tooLarge = new CanvasAppearance(ratio: CanvasAspectRatio.Custom, customRatio: 50);
        var tooSmall = new CanvasAppearance(ratio: CanvasAspectRatio.Custom, customRatio: 0.01);

        Assert.Equal(CanvasAppearance.MaximumCustomRatio, tooLarge.CustomRatio);
        Assert.Equal(CanvasAppearance.MinimumCustomRatio, tooSmall.CustomRatio);
    }

    [Fact]
    public void 自定义比例未提供时回落到源比例()
    {
        var appearance = new CanvasAppearance(ratio: CanvasAspectRatio.Custom);

        Assert.Equal(16.0 / 9, appearance.ResolveRatio(1920, 1080), precision: 6);
    }

    [Fact]
    public void 外观参数被钳制到上限()
    {
        var appearance = new CanvasAppearance(
            padding: 5,
            cornerRadius: 1,
            borderWidth: 0.5,
            shadowStrength: 3);

        Assert.Equal(CanvasAppearance.MaximumPaddingFraction, appearance.PaddingFraction);
        Assert.Equal(CanvasAppearance.MaximumCornerRadiusFraction, appearance.CornerRadiusFraction);
        Assert.Equal(CanvasAppearance.MaximumBorderWidthFraction, appearance.BorderWidthFraction);
        Assert.Equal(CanvasAppearance.MaximumShadowStrength, appearance.ShadowStrength);
    }
}

public class CursorAppearanceTests
{
    [Fact]
    public void 默认光标选项与历史渲染一致()
    {
        CursorAppearance cursor = new();

        Assert.Equal(1, cursor.SizeScale);
        Assert.False(cursor.HideWhenIdle);
        Assert.Equal(CursorAppearance.LegacyClickColor, cursor.ClickColor);
        Assert.Equal(0.8, cursor.ClickOpacity);
        Assert.Equal(1, cursor.ClickSizeScale);
        Assert.Equal(0, cursor.TimeOffsetSeconds);
    }

    [Fact]
    public void 光标参数被钳制到合法区间()
    {
        var cursor = new CursorAppearance(
            sizeScale: 100,
            idleDelay: 0,
            timeOffset: 5,
            clickOpacity: 0,
            clickSizeScale: 10);

        Assert.Equal(CursorAppearance.MaximumSizeScale, cursor.SizeScale);
        Assert.Equal(CursorAppearance.MinimumIdleDelay, cursor.IdleDelay);
        Assert.Equal(CursorAppearance.MaximumTimeOffset, cursor.TimeOffsetSeconds);
        Assert.Equal(CursorAppearance.MinimumClickOpacity, cursor.ClickOpacity);
        Assert.Equal(CursorAppearance.MaximumClickSizeScale, cursor.ClickSizeScale);
    }

    [Fact]
    public void 时间偏移允许正负一秒()
    {
        var ahead = new CursorAppearance(timeOffset: 1);
        var behind = new CursorAppearance(timeOffset: -1);

        Assert.Equal(1, ahead.TimeOffsetSeconds);
        Assert.Equal(-1, behind.TimeOffsetSeconds);
    }
}

public class ProjectAppearanceJsonTests
{
    [Fact]
    public void 旧版工程缺少画布与光标节时按默认加载()
    {
        const string json = """
        {
          "version": 1,
          "title": "旧工程",
          "createdAt": "2026-11-20T10:00:00+08:00",
          "capture": { "source": "整块屏幕" },
          "media": {
            "screen": { "relativePath": "media/screen-0001.mp4", "duration": 10 }
          },
          "timeline": { "sourceSequence": { "kind": "fullRecording" } },
          "recordingMarkers": []
        }
        """;

        EditorProject project = EditorProjectJson.Deserialize(json);

        Assert.True(project.Canvas.IsIdentity);
        Assert.Equal(1, project.Cursor.SizeScale);
    }

    [Fact]
    public void 画布与光标外观往返保持()
    {
        SourceSequence edited = SourceSequence.CreateEdited(
        [
            new RecordingSegment(Guid.NewGuid(), 0, 10, 1),
        ]);
        EditorProject project = CreateProject().WithSourceSequence(edited)
            .WithCanvas(new CanvasAppearance(
                ratio: CanvasAspectRatio.Square,
                padding: 0.04,
                background: new HexColor(0x11_22_33),
                cornerRadius: 0.03,
                borderWidth: 0.01,
                borderColor: new HexColor(0xAA_BB_CC),
                shadowStrength: 0.5))
            .WithCursor(new CursorAppearance(
                sizeScale: 1.5,
                hideWhenIdle: true,
                idleDelay: 2,
                timeOffset: -0.4,
                clickColor: new HexColor(0x66_CC_FF),
                clickOpacity: 0.6,
                clickSizeScale: 1.4));

        EditorProject decoded = EditorProjectJson.Deserialize(EditorProjectJson.Serialize(project));

        Assert.Equal(CanvasAspectRatio.Square, decoded.Canvas.Ratio);
        Assert.Equal(0.04, decoded.Canvas.PaddingFraction);
        Assert.Equal(new HexColor(0x11_22_33), decoded.Canvas.Background);
        Assert.Equal(0.03, decoded.Canvas.CornerRadiusFraction);
        Assert.Equal(0.01, decoded.Canvas.BorderWidthFraction);
        Assert.Equal(new HexColor(0xAA_BB_CC), decoded.Canvas.BorderColor);
        Assert.Equal(0.5, decoded.Canvas.ShadowStrength);
        Assert.Equal(1.5, decoded.Cursor.SizeScale);
        Assert.True(decoded.Cursor.HideWhenIdle);
        Assert.Equal(2, decoded.Cursor.IdleDelay);
        Assert.Equal(-0.4, decoded.Cursor.TimeOffsetSeconds);
        Assert.Equal(new HexColor(0x66_CC_FF), decoded.Cursor.ClickColor);
        Assert.Equal(0.6, decoded.Cursor.ClickOpacity);
        Assert.Equal(1.4, decoded.Cursor.ClickSizeScale);
    }

    private static EditorProject CreateProject()
    {
        return EditorProject.Create(
            "外观工程",
            new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.FromHours(8)),
            new CaptureConfiguration(),
            new EditorMediaManifest(
                new EditorMediaReference("media/screen-0001.mp4", duration: 10)));
    }
}
