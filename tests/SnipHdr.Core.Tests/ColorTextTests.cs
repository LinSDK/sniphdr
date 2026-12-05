using SnipHdr.Core;
using Xunit;

namespace SnipHdr.Core.Tests;

public class ColorTextTests
{
    [Theory]
    [InlineData(122, 185, 225, "#7AB9E1")] // read from Snipping Tool's picker on the same pixel
    [InlineData(25, 25, 25, "#191919")]
    [InlineData(0, 0, 0, "#000000")]
    [InlineData(255, 255, 255, "#FFFFFF")]
    public void Hex_matches_snipping_tool(byte r, byte g, byte b, string expected)
        => Assert.Equal(expected, ColorText.Format(r, g, b, ColorFormat.Hex));

    [Fact]
    public void Rgb_lists_channels()
        => Assert.Equal("rgb(122, 185, 225)", ColorText.Format(122, 185, 225, ColorFormat.Rgb));

    [Theory]
    [InlineData(255, 0, 0, 0, 100, 50)]
    [InlineData(0, 255, 0, 120, 100, 50)]
    [InlineData(0, 0, 255, 240, 100, 50)]
    [InlineData(255, 255, 255, 0, 0, 100)]
    [InlineData(0, 0, 0, 0, 0, 0)]
    [InlineData(25, 25, 25, 0, 0, 10)]
    [InlineData(122, 185, 225, 203, 63, 68)]
    [InlineData(255, 0, 128, 330, 100, 50)]
    public void Hsl_matches_css_definition(byte r, byte g, byte b, int h, int s, int l)
        => Assert.Equal((h, s, l), ColorText.ToHsl(r, g, b));

    [Fact]
    public void Hsl_text_uses_percent()
        => Assert.Equal("hsl(203, 63%, 68%)", ColorText.Format(122, 185, 225, ColorFormat.Hsl));
}
