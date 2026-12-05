using System.Numerics;
using SnipHdr.Core;

namespace SnipHdr.Core.Tests;

public class SnipComposerTests
{
    private static MonitorImage SdrMonitor(PixelRect bounds, byte value)
    {
        var pixels = new byte[bounds.Width * bounds.Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = value;
            pixels[i + 1] = value;
            pixels[i + 2] = value;
            pixels[i + 3] = 0; // desktop alpha is junk; output must still be opaque
        }

        return new MonitorImage(bounds, false, pixels, 1);
    }

    private static MonitorImage HdrMonitor(PixelRect bounds, byte srgbValue, double scale)
    {
        double linear = Transfer.ToLinear(srgbValue / 255.0, TransferFunction.SrgbPiecewise) * scale;
        ushort bits = BitConverter.HalfToUInt16Bits((Half)linear);
        var pixels = new byte[bounds.Width * bounds.Height * 8];
        var halves = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(pixels.AsSpan());
        for (int i = 0; i < halves.Length; i += 4)
        {
            halves[i] = halves[i + 1] = halves[i + 2] = bits;
            halves[i + 3] = BitConverter.HalfToUInt16Bits((Half)1);
        }

        return new MonitorImage(bounds, true, pixels, scale);
    }

    [Fact]
    public void SnipAcrossHdrAndSdrMonitorsUsesEachMonitorsOwnScale()
    {
        MonitorImage left = HdrMonitor(new PixelRect(0, 0, 10, 10), 200, 3.5);
        MonitorImage right = SdrMonitor(new PixelRect(10, 0, 20, 10), 50);

        byte[] output = SnipComposer.Compose([left, right], new PixelRect(8, 2, 12, 4));

        // Row of 4: two from the HDR monitor, two from the SDR one.
        Assert.Equal([200, 200, 200, 255, 200, 200, 200, 255, 50, 50, 50, 255, 50, 50, 50, 255], output.AsSpan(0, 16).ToArray());
    }

    [Fact]
    public void AreaNoMonitorCoversIsTransparent()
    {
        MonitorImage only = SdrMonitor(new PixelRect(0, 0, 4, 4), 9);

        byte[] output = SnipComposer.Compose([only], new PixelRect(2, 0, 6, 1));

        Assert.Equal(255, output[3]);   // x=2, on the monitor
        Assert.Equal(0, output[2 * 4 + 3]); // x=4, off the desktop
    }

    [Fact]
    public void FreeformClearsPixelsOutsideTheOutline()
    {
        MonitorImage only = SdrMonitor(new PixelRect(0, 0, 10, 10), 100);
        var triangle = new List<Vector2> { new(0, 0), new(10, 0), new(0, 10) };

        byte[] output = SnipComposer.Compose([only], new PixelRect(0, 0, 10, 10), triangle);

        Assert.Equal(255, output[(1 * 10 + 1) * 4 + 3]); // near the right angle: inside
        Assert.Equal(0, output[(9 * 10 + 9) * 4 + 3]);   // far corner: outside
        Assert.Equal(0, output[(9 * 10 + 9) * 4]);       // and cleared, not just transparent
    }

    [Fact]
    public void PngRoundTripsSizeAndTransparencyFlag()
    {
        var opaque = new byte[2 * 2 * 4];
        Array.Fill<byte>(opaque, 255);
        byte[] rgb = PngEncoder.EncodeBgra(2, 2, opaque);
        Assert.Equal(2, rgb[25]); // IHDR colour type: RGB

        opaque[3] = 0;
        byte[] rgba = PngEncoder.EncodeBgra(2, 2, opaque);
        Assert.Equal(6, rgba[25]); // RGBA once a pixel is see-through
    }
}
