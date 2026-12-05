namespace SnipHdr.Core;

/// <summary>
/// Turns the screen's HDR frame (FP16 scRGB, as Windows composes it) into HDR10 pixels: BT.2020 primaries, the PQ
/// curve (SMPTE ST 2084), 10 bits per channel for AVIF or 16 for PNG. That is what HDR AVIF and HDR PNG files
/// store, so the file shows what the screen showed, including brightness above SDR white.
/// </summary>
public static class Hdr10Pixels
{
    /// <summary>scRGB 1.0 is 80 nits.</summary>
    public const double ScRgbNits = 80;

    /// <summary>The result: 10-bit R, G, B per pixel (no alpha), plus the content light levels HDR files carry.</summary>
    /// <param name="Rgb">Interleaved R, G, B, each 0 to 2^Bits - 1 (PQ, BT.2020, full range).</param>
    /// <param name="MaxCll">Brightest channel of any pixel, in nits (CTA-861.3 MaxCLL).</param>
    /// <param name="MaxFall">Average over the image of each pixel's brightest channel, in nits (MaxFALL).</param>
    public sealed record Result(ushort[] Rgb, int Width, int Height, int MaxCll, int MaxFall, int Bits = 10);

    // BT.709 to BT.2020, linear light (ITU-R BT.2087).
    private static readonly double[] To2020 =
    [
        0.627403895934699, 0.329283038377884, 0.043313065687417,
        0.069097289358232, 0.919540395075459, 0.011362315566309,
        0.016391438875150, 0.088013307877226, 0.895595253247624,
    ];

    /// <summary>Converts a region of an FP16 scRGB frame (RGBA, rows packed) to <paramref name="bits"/>-bit code values (10 for AVIF, 16 for PNG).</summary>
    public static Result FromScRgb(ReadOnlySpan<ushort> rgbaHalf, int frameWidth, PixelRect region, int bits = 10)
    {
        int width = region.Width, height = region.Height;
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Empty region.", nameof(region));
        if (bits is < 8 or > 16)
            throw new ArgumentOutOfRangeException(nameof(bits));
        double top = (1 << bits) - 1;

        var rgb = new ushort[width * height * 3];
        var rowMax = new double[height];
        var rowSum = new double[height];
        ushort[] source = rgbaHalf.ToArray(); // Parallel.For can't capture a span
        Parallel.For(0, height, y =>
        {
            double max = 0, sum = 0;
            for (int x = 0; x < width; x++)
            {
                long i = ((long)(region.Top + y) * frameWidth + region.Left + x) * 4;
                double r = Half(source[i]), g = Half(source[i + 1]), b = Half(source[i + 2]);
                double r2 = Math.Max(0, To2020[0] * r + To2020[1] * g + To2020[2] * b) * ScRgbNits;
                double g2 = Math.Max(0, To2020[3] * r + To2020[4] * g + To2020[5] * b) * ScRgbNits;
                double b2 = Math.Max(0, To2020[6] * r + To2020[7] * g + To2020[8] * b) * ScRgbNits;
                double brightest = Math.Min(Math.Max(r2, Math.Max(g2, b2)), 10000);
                max = Math.Max(max, brightest);
                sum += brightest;
                int o = (y * width + x) * 3;
                rgb[o] = ToCode(r2, top);
                rgb[o + 1] = ToCode(g2, top);
                rgb[o + 2] = ToCode(b2, top);
            }

            rowMax[y] = max;
            rowSum[y] = sum;
        });

        return new Result(rgb, width, height, (int)Math.Ceiling(rowMax.Max()), (int)Math.Ceiling(rowSum.Sum() / ((double)width * height)), bits);
    }

    /// <summary>PQ (SMPTE ST 2084) encoding of an absolute luminance in nits, 0-1.</summary>
    public static double Pq(double nits)
    {
        const double m1 = 2610.0 / 16384, m2 = 2523.0 / 4096 * 128, c1 = 3424.0 / 4096, c2 = 2413.0 / 4096 * 32, c3 = 2392.0 / 4096 * 32;
        double y = Math.Clamp(nits / 10000, 0, 1);
        double p = Math.Pow(y, m1);
        return Math.Pow((c1 + c2 * p) / (1 + c3 * p), m2);
    }

    /// <summary>Inverse of <see cref="Pq"/>: nits for a PQ value 0-1.</summary>
    public static double PqToNits(double pq)
    {
        const double m1 = 2610.0 / 16384, m2 = 2523.0 / 4096 * 128, c1 = 3424.0 / 4096, c2 = 2413.0 / 4096 * 32, c3 = 2392.0 / 4096 * 32;
        double e = Math.Pow(Math.Clamp(pq, 0, 1), 1 / m2);
        return 10000 * Math.Pow(Math.Max(e - c1, 0) / (c2 - c3 * e), 1 / m1);
    }

    private static ushort ToCode(double nits, double top) => (ushort)Math.Round(Pq(nits) * top);

    private static double Half(ushort bits)
    {
        double v = (double)BitConverter.UInt16BitsToHalf(bits);
        return double.IsNaN(v) ? 0 : v;
    }
}
