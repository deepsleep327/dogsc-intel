using DogSC.Core.Styling;
using Xunit;

namespace DogSC.Core.Tests;

public class HexColorTests
{
    [Theory]
    [InlineData("#2D3342", 0x2D3342u)]
    [InlineData("2d3342", 0x2D3342u)]
    [InlineData("  #FFFFFF\n", 0xFFFFFFu)]
    [InlineData("000000", 0u)]
    public void TryParse_接受合法值(string source, uint expected)
    {
        Assert.True(HexColor.TryParse(source, out HexColor color));
        Assert.Equal(expected, color.Rgb24);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#GGGGGG")]
    [InlineData("##123456")]
    public void TryParse_拒绝非法值(string? source)
    {
        Assert.False(HexColor.TryParse(source, out _));
    }

    [Fact]
    public void HexString_始终大写且带井号()
    {
        Assert.Equal("#2D3342", new HexColor(0x2D3342).HexString);
        Assert.Equal("#00000A", new HexColor(0x0A).HexString);
    }

    [Fact]
    public void Components_按24位拆分为0到1()
    {
        ColorComponents components = HexColor.White.Components;
        Assert.Equal(1.0, components.Red);
        Assert.Equal(1.0, components.Green);
        Assert.Equal(1.0, components.Blue);
    }

    [Fact]
    public void Json_以字符串往返()
    {
        HexColor original = new(0x2D3342);
        string json = System.Text.Json.JsonSerializer.Serialize(original);
        Assert.Equal("\"#2D3342\"", json);

        HexColor decoded = System.Text.Json.JsonSerializer.Deserialize<HexColor>(json);
        Assert.Equal(original, decoded);
    }

    [Fact]
    public void Json_拒绝非法字符串()
    {
        Assert.Throws<System.Text.Json.JsonException>(
            () => System.Text.Json.JsonSerializer.Deserialize<HexColor>("\"#12345\""));
    }
}
