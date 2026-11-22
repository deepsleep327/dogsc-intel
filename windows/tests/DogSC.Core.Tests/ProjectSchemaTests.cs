using DogSC.Core.Project;
using Xunit;

namespace DogSC.Core.Tests;

public class ProjectSchemaTests
{
    [Theory]
    [InlineData(23)]
    [InlineData(24)]
    [InlineData(27)]
    public void 支持版本范围内可编解码(int version)
    {
        ProjectSchema.ValidateForDecoding(version);
        ProjectSchema.ValidateForEncoding(version);
    }

    [Fact]
    public void 过低版本拒绝解码()
    {
        ProjectSchemaException error = Assert.Throws<ProjectSchemaException>(
            () => ProjectSchema.ValidateForDecoding(22));
        Assert.Equal(ProjectSchemaErrorKind.UnsupportedLegacyVersion, error.Kind);
        Assert.Contains("最低支持版本 23", error.Message);
    }

    [Fact]
    public void 过高版本拒绝解码与编码()
    {
        ProjectSchemaException decodeError = Assert.Throws<ProjectSchemaException>(
            () => ProjectSchema.ValidateForDecoding(28));
        Assert.Equal(ProjectSchemaErrorKind.UnsupportedFutureVersion, decodeError.Kind);

        ProjectSchemaException encodeError = Assert.Throws<ProjectSchemaException>(
            () => ProjectSchema.ValidateForEncoding(28));
        Assert.Equal(ProjectSchemaErrorKind.RefusingToEncodeFutureVersion, encodeError.Kind);
    }
}

public class CanvasAspectRatioTests
{
    [Fact]
    public void 全部比例使用中文字面量往返()
    {
        Assert.Equal(9, CanvasAspectRatioValues.All.Count);
        foreach (CanvasAspectRatio ratio in CanvasAspectRatioValues.All)
        {
            string json = System.Text.Json.JsonSerializer.Serialize(ratio);
            CanvasAspectRatio decoded = System.Text.Json.JsonSerializer.Deserialize<CanvasAspectRatio>(json);
            Assert.Equal(ratio, decoded);
        }
    }

    [Fact]
    public void 持久化字面量与macOS版一致()
    {
        Assert.Equal("适应", CanvasAspectRatio.Adaptive.ToRawValue());
        Assert.Equal("16:9", CanvasAspectRatio.Landscape.ToRawValue());
        Assert.Equal("2.39:1", CanvasAspectRatio.Cinema.ToRawValue());
        Assert.Equal("1:2.39", CanvasAspectRatio.CinemaPortrait.ToRawValue());
        Assert.Equal("自定义", CanvasAspectRatio.Custom.ToRawValue());
    }

    [Fact]
    public void 未知比例拒绝解码()
    {
        Assert.Throws<System.Text.Json.JsonException>(
            () => System.Text.Json.JsonSerializer.Deserialize<CanvasAspectRatio>("\"21:9\""));
    }
}
