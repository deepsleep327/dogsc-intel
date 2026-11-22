using DogSC.Core.Editor;
using DogSC.Core.Export;
using DogSC.Core.Project;
using Xunit;

namespace DogSC.Core.Tests;

public class ExportSettingsTests
{
    [Fact]
    public void 原始素材直接返回源尺寸并取偶数()
    {
        var settings = new ExportSettings(
            OutputFrameRate.Fps60,
            CanvasResolution.Source);

        Assert.Equal((1920, 1080), settings.ResolveSize(1921, 1081));
        Assert.Equal((1920, 1080), settings.ResolveSize(1920, 1080));
    }

    [Fact]
    public void 横屏预设按短边缩放并保持比例()
    {
        var settings = new ExportSettings(
            OutputFrameRate.Fps60,
            CanvasResolution.FullHD);

        Assert.Equal((1920, 1080), settings.ResolveSize(1920, 1080));
        Assert.Equal((1920, 1080), settings.ResolveSize(2560, 1440));
        Assert.Equal((1728, 1080), settings.ResolveSize(1920, 1200));
    }

    [Fact]
    public void 竖屏预设保持竖向尺寸()
    {
        var settings = new ExportSettings(
            OutputFrameRate.Fps30,
            CanvasResolution.FullHD);

        Assert.Equal((1080, 1920), settings.ResolveSize(1080, 1920));
        Assert.Equal((1080, 1440), settings.ResolveSize(1080, 1440));
    }

    [Fact]
    public void 四K与一四四零预设使用对应短边()
    {
        Assert.Equal(
            (3840, 2160),
            new ExportSettings(resolution: CanvasResolution.UltraHD)
                .ResolveSize(1920, 1080));
        Assert.Equal(
            (2560, 1440),
            new ExportSettings(resolution: CanvasResolution.QuadHD)
                .ResolveSize(1920, 1080));
    }

    [Fact]
    public void 工程JSON往返保存导出预设()
    {
        EditorProject project = EditorProject.Create(
            "预设测试",
            DateTimeOffset.Now,
            new CaptureConfiguration(),
            new EditorMediaManifest(
                new EditorMediaReference("media/screen-0001.mp4", duration: 4)))
            .WithExportSettings(new ExportSettings(
                OutputFrameRate.Fps30,
                CanvasResolution.FullHD,
                ExportQuality.High));

        EditorProject decoded = EditorProjectJson.Deserialize(
            EditorProjectJson.Serialize(project));

        Assert.Equal(OutputFrameRate.Fps30, decoded.ExportSettings.FrameRate);
        Assert.Equal(CanvasResolution.FullHD, decoded.ExportSettings.Resolution);
        Assert.Equal(ExportQuality.High, decoded.ExportSettings.Quality);
    }

    [Fact]
    public void 质量预设码率递增()
    {
        var compact = new ExportSettings(quality: ExportQuality.Compact);
        var standard = new ExportSettings(quality: ExportQuality.Standard);
        var high = new ExportSettings(quality: ExportQuality.High);

        int compactRate = compact.ResolveVideoBitrate(1920, 1080, 30);
        int standardRate = standard.ResolveVideoBitrate(1920, 1080, 30);
        int highRate = high.ResolveVideoBitrate(1920, 1080, 30);

        Assert.True(compactRate < standardRate, $"省空间 {compactRate} 应低于标准 {standardRate}。");
        Assert.True(standardRate < highRate, $"标准 {standardRate} 应低于高质量 {highRate}。");
        Assert.InRange(compactRate, 3_000_000, 120_000_000);
        Assert.InRange(highRate, 3_000_000, 120_000_000);
    }

    [Fact]
    public void 质量档位映射编码器质量等级()
    {
        Assert.Equal(
            10,
            new ExportSettings(quality: ExportQuality.Compact).ResolveEncoderQuality());
        Assert.Equal(
            60,
            new ExportSettings(quality: ExportQuality.Standard).ResolveEncoderQuality());
        Assert.Equal(
            100,
            new ExportSettings(quality: ExportQuality.High).ResolveEncoderQuality());
    }

    [Fact]
    public void 旧导出设置缺少质量时使用标准()
    {
        const string json = """
        {
          "version": 1,
          "title": "旧导出设置",
          "createdAt": "2026-11-16T10:00:00+08:00",
          "capture": { "source": "整块屏幕" },
          "media": {
            "screen": {
              "relativePath": "media/screen-0001.mp4",
              "duration": 4
            }
          },
          "timeline": { "sourceSequence": { "kind": "fullRecording" } },
          "recordingMarkers": [],
          "exportSettings": {
            "frameRate": 30,
            "resolution": "1080p"
          }
        }
        """;

        EditorProject project = EditorProjectJson.Deserialize(json);

        Assert.Equal(ExportQuality.Standard, project.ExportSettings.Quality);
    }

    [Fact]
    public void 旧工程缺少导出预设时沿用录制帧率()
    {
        const string json = """
        {
          "version": 1,
          "title": "旧工程",
          "createdAt": "2026-11-16T10:00:00+08:00",
          "capture": { "source": "整块屏幕", "captureFrameRate": 30 },
          "media": {
            "screen": {
              "relativePath": "media/screen-0001.mp4",
              "duration": 4
            }
          },
          "timeline": { "sourceSequence": { "kind": "fullRecording" } },
          "recordingMarkers": []
        }
        """;

        EditorProject project = EditorProjectJson.Deserialize(json);

        Assert.Equal(OutputFrameRate.Fps30, project.ExportSettings.FrameRate);
        Assert.Equal(CanvasResolution.Source, project.ExportSettings.Resolution);
        Assert.Equal(ExportQuality.Standard, project.ExportSettings.Quality);
    }
}
