using SnipHdr.Core;

namespace SnipHdr.Core.Tests;

public class Hdr10PixelsTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 0.5081)]     // published PQ reference values
    [InlineData(1000, 0.7518)]
    [InlineData(10000, 1.0)]
    public void PqMatchesTheStandard(double nits, double expected)
        => Assert.Equal(expected, Hdr10Pixels.Pq(nits), 3);

    [Fact]
    public void PqRoundTrips()
    {
        foreach (double nits in new[] { 0.01, 1, 80, 203, 280, 418, 1000, 4000 })
            Assert.Equal(nits, Hdr10Pixels.PqToNits(Hdr10Pixels.Pq(nits)), nits * 1e-6 + 1e-9);
    }

    [Fact]
    public void ConvertsGreysAndColoursAndMeasuresLightLevels()
    {
        // 2x1 frame: SDR white at 280 nits (scRGB 3.5), and pure 709 red at 1000 nits (scRGB 12.5, 0, 0).
        ushort H(double v) => BitConverter.HalfToUInt16Bits((Half)v);
        ushort[] frame = [H(3.5), H(3.5), H(3.5), H(1), H(12.5), H(0), H(0), H(1)];
        var result = Hdr10Pixels.FromScRgb(frame, 2, PixelRect.FromSize(0, 0, 2, 1));

        // Grey stays grey in BT.2020 (rows of the matrix sum to 1).
        int grey = (int)Math.Round(Hdr10Pixels.Pq(280) * 1023);
        Assert.Equal(new ushort[] { (ushort)grey, (ushort)grey, (ushort)grey }, result.Rgb[..3]);

        // 709 red is inside 2020: mostly R, a little G and B.
        Assert.Equal((int)Math.Round(Hdr10Pixels.Pq(1000 * 0.627403895934699) * 1023), result.Rgb[3]);
        Assert.True(result.Rgb[4] > 0 && result.Rgb[4] < result.Rgb[3]);

        Assert.InRange(result.MaxCll, 627, 628);                  // brightest channel: red at 627 nits in 2020
        Assert.InRange(result.MaxFall, (280 + 627) / 2, (280 + 628) / 2 + 1);
    }

    [Fact]
    public void HdrPngIsSixteenBitAndTaggedBeforeThePixels()
    {
        ushort H(double v) => BitConverter.HalfToUInt16Bits((Half)v);
        ushort[] frame = [H(3.5), H(3.5), H(3.5), H(1), H(12.5), H(0), H(0), H(1)];
        var image = Hdr10Pixels.FromScRgb(frame, 2, PixelRect.FromSize(0, 0, 2, 1), bits: 16);
        Assert.Equal((ushort)Math.Round(Hdr10Pixels.Pq(280) * 65535), image.Rgb[0]);

        byte[] png = PngEncoder.EncodeHdr(image);
        string text = System.Text.Encoding.Latin1.GetString(png);
        Assert.Equal(16, png[24]);  // IHDR bit depth
        Assert.Equal(2, png[25]);   // RGB
        int cicp = text.IndexOf("cICP", StringComparison.Ordinal);
        Assert.True(cicp > 0 && cicp < text.IndexOf("IDAT", StringComparison.Ordinal));
        Assert.Equal(new byte[] { 9, 16, 0, 1 }, png[(cicp + 4)..(cicp + 8)]);
        Assert.Contains("cLLi", text);
        Assert.Throws<ArgumentException>(() => PngEncoder.EncodeHdr(Hdr10Pixels.FromScRgb(frame, 2, PixelRect.FromSize(0, 0, 2, 1))));
    }

    [Fact]
    public void ConvertsOnlyTheRegion()
    {
        ushort H(double v) => BitConverter.HalfToUInt16Bits((Half)v);
        var frame = new ushort[4 * 4 * 4];
        for (int p = 0; p < 16; p++)
            for (int c = 0; c < 4; c++)
                frame[p * 4 + c] = H(p == 10 ? 1.0 : 0.0); // only pixel (2, 2) lit
        var result = Hdr10Pixels.FromScRgb(frame, 4, PixelRect.FromSize(2, 2, 2, 2));
        Assert.Equal(2, result.Width);
        Assert.Equal((ushort)Math.Round(Hdr10Pixels.Pq(80) * 1023), result.Rgb[0]);
        Assert.Equal(0, result.Rgb[3]);
    }
}
