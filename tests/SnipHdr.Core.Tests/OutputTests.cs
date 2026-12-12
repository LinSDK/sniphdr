using System.Buffers.Binary;
using SnipHdr.Core;

namespace SnipHdr.Core.Tests;

public class ScreenClipRequestTests
{
    [Theory]
    [InlineData("ms-screenclip:?source=HotKey", ScreenClipRoute.Snip, "HotKey")]
    [InlineData("ms-screenclip:///?source=HotKey", ScreenClipRoute.Snip, "HotKey")]
    [InlineData("ms-screenclip:", ScreenClipRoute.Snip, "")]
    [InlineData("ms-screenclip:///?source=PrintScreen", ScreenClipRoute.Snip, "PrintScreen")] // PrtScn with "open screen capture" on
    [InlineData("ms-screenclip:?source=SnipHDR", ScreenClipRoute.Snip, "SnipHDR")]
    [InlineData("ms-screenclip://capture/video?user-agent=SnipHDR", ScreenClipRoute.Forward, "")]
    [InlineData("ms-screenclip:?source=TextExtractorHotKey", ScreenClipRoute.Forward, "TextExtractorHotKey")] // Text Extractor shortcut
    [InlineData("ms-screenclip:///?source=ScreenRecorderHotKey", ScreenClipRoute.Forward, "ScreenRecorderHotKey")] // Win+Shift+R
    [InlineData("ms-screenclip:?type=recording", ScreenClipRoute.Forward, "")]
    [InlineData("ms-screenclip://capture/image?rectangle&enabledModes=All&user-agent=App&redirect-uri=app%3A%2F%2Fback", ScreenClipRoute.Forward, "")]
    [InlineData("ms-screenclip:edit?source=App", ScreenClipRoute.Forward, "App")]
    [InlineData("ms-screenclip:?delayInSeconds=3", ScreenClipRoute.Forward, "")]
    [InlineData("ms-screenclip:?clippingMode=Bogus", ScreenClipRoute.Forward, "")]
    [InlineData("https://example.com", ScreenClipRoute.Forward, "")]
    public void Routes_links(string link, ScreenClipRoute route, string source)
    {
        ScreenClipRequest request = ScreenClipRequest.Parse(link);
        Assert.Equal(route, request.Route);
        Assert.Equal(source, request.Source);
    }

    [Theory]
    [InlineData("ms-screenclip:?clippingMode=Window", SnipMode.Window)]
    [InlineData("ms-screenclip:?clippingMode=freeform&source=App", SnipMode.Freeform)]
    [InlineData("ms-screenclip:?clippingMode=FullScreen", SnipMode.FullScreen)]
    public void Reads_the_requested_mode(string link, SnipMode mode)
    {
        ScreenClipRequest request = ScreenClipRequest.Parse(link);
        Assert.Equal(ScreenClipRoute.Snip, request.Route);
        Assert.Equal(mode, request.Mode);
    }
}

public class ScreenshotNamesTests
{
    [Fact]
    public void Snip_names_follow_Snipping_Tool()
    {
        var time = new DateTime(2026, 12, 5, 1, 35, 28);
        Assert.Equal("Screenshot 2026-12-05 013528.png", ScreenshotNames.ForSnip(time, _ => false));
        var taken = new HashSet<string> { "Screenshot 2026-12-05 013528.png", "Screenshot 2026-12-05 013528 (2).png" };
        Assert.Equal("Screenshot 2026-12-05 013528 (3).png", ScreenshotNames.ForSnip(time, taken.Contains));
    }

    [Fact]
    public void Numbered_names_continue_and_skip_taken_numbers()
    {
        Assert.Equal(("Screenshot (188).png", 189), ScreenshotNames.Numbered(188, _ => false));
        var taken = new HashSet<string> { "Screenshot (188).png", "Screenshot (189).png" };
        Assert.Equal(("Screenshot (190).png", 191), ScreenshotNames.Numbered(188, taken.Contains));
        Assert.Equal(("Screenshot (1).png", 2), ScreenshotNames.Numbered(0, _ => false));
    }
}

public class DibV5Tests
{
    [Fact]
    public void Writes_a_bottom_up_srgb_header_and_rows()
    {
        // 2x2: top row red, green; bottom row blue, half-transparent white.
        byte[] bgra = [0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255, 255, 255, 255, 128];
        byte[] dib = DibV5.FromBgra(2, 2, bgra);

        Assert.Equal(DibV5.HeaderSize + 16, dib.Length);
        Assert.Equal(124, BinaryPrimitives.ReadInt32LittleEndian(dib));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8)));
        Assert.Equal(32, BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14)));
        Assert.Equal(0x73524742u, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(56)));
        // First stored row is the image's bottom row.
        Assert.Equal(bgra[8..16], dib[DibV5.HeaderSize..(DibV5.HeaderSize + 8)]);
        Assert.Equal(bgra[0..8], dib[(DibV5.HeaderSize + 8)..]);
    }
}
