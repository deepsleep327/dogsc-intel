using System.Text.Json;
using DogSC.Core.Export;
using DogSC.Core.Media;
using DogSC.Core.Project;
using DogSC.Core.Serialization;
using Xunit;

namespace DogSC.Core.Tests;

public class CaptureConfigurationTests
{
    [Fact]
    public void 新建配置默认值与macOS版一致()
    {
        CaptureConfiguration capture = new();
        Assert.Equal(CaptureSource.Display, capture.Source);
        Assert.Equal(OutputFrameRate.Fps60, capture.CaptureFrameRate);
        Assert.Equal(CaptureCodec.Hevc, capture.CaptureCodec);
        Assert.Equal(CaptureResolutionLimit.Native, capture.CaptureResolutionLimit);
        Assert.True(capture.RecordsSystemAudio);
        Assert.Equal(SystemAudioScope.All, capture.SystemAudioScope);
        Assert.False(capture.RecordsMicrophone);
        Assert.False(capture.RecordsCamera);
    }

    [Fact]
    public void Json使用中文字面量且可往返()
    {
        CaptureConfiguration original = new(
            source: CaptureSource.Window,
            windowID: 42,
            windowName: "编辑器",
            captureFrameRate: OutputFrameRate.Fps30,
            captureCodec: CaptureCodec.H264,
            captureResolutionLimit: CaptureResolutionLimit.FullHD,
            recordsSystemAudio: false,
            recordsMicrophone: true,
            microphoneDeviceID: "mic-1",
            microphoneDeviceName: "内置麦克风");

        string json = JsonSerializer.Serialize(original, ProjectJson.Options);
        Assert.Contains("\"source\":\"单个窗口\"", json);
        Assert.Contains("\"captureCodec\":\"H.264\"", json);
        Assert.Contains("\"captureResolutionLimit\":\"最高 1080p\"", json);
        Assert.Contains("\"windowID\":42", json);
        Assert.DoesNotContain("displayID", json);

        CaptureConfiguration decoded = JsonSerializer.Deserialize<CaptureConfiguration>(json, ProjectJson.Options)!;
        Assert.Equal(original, decoded);
    }

    [Fact]
    public void 区域归一化会夹到有效范围()
    {
        NormalizedRect rect = new NormalizedRect(-0.2, 0.8, 0.5, 0.9).Constrained();
        Assert.Equal(0, rect.X);
        Assert.Equal(0.8, rect.Y);
        Assert.Equal(0.5, rect.Width);
        Assert.Equal(0.2, rect.Height, 12);
    }

    [Fact]
    public void H264尺寸保持偶数且不放大()
    {
        Assert.Equal(new CaptureDimensions(1920, 1080), CaptureDimensions.H264Compatible(1920, 1080));
        Assert.Equal(new CaptureDimensions(4096, 2304), CaptureDimensions.H264Compatible(5120, 2880));
        Assert.Equal(new CaptureDimensions(1920, 802), new CaptureDimensions(3440, 1440).Applying(CaptureResolutionLimit.FullHD));
        Assert.Equal(0, CaptureDimensions.H264Compatible(601, 401).Width % 2);
    }
}

public class PointerEventRecordTests
{
    [Fact]
    public void Json字段与macOS版一致()
    {
        PointerEventRecord record = new(
            1.25,
            new NormalizedPoint(0.25, 0.75),
            PointerEventKind.LeftClick,
            [PointerModifier.Control, PointerModifier.Shift]);

        string json = JsonSerializer.Serialize(record, ProjectJson.Options);
        Assert.Equal(
            "{\"time\":1.25,\"location\":{\"x\":0.25,\"y\":0.75},\"kind\":\"leftClick\",\"modifiers\":[\"control\",\"shift\"]}",
            json);

        PointerEventRecord decoded = JsonSerializer.Deserialize<PointerEventRecord>(json, ProjectJson.Options)!;
        Assert.Equal(PointerEventKind.LeftClick, decoded.Kind);
        Assert.Equal(0.25, decoded.Location.X);
        Assert.Equal([PointerModifier.Control, PointerModifier.Shift], decoded.Modifiers);
    }

    [Fact]
    public void 标记会修正非法输入()
    {
        RecordingMarker marker = new(Guid.Empty, -3, 0);
        Assert.Equal(0, marker.SourceTime);
        Assert.Equal(1, marker.Number);
    }
}
