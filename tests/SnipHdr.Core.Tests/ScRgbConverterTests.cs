using SnipHdr.Core;

namespace SnipHdr.Core.Tests;

public class ScRgbConverterTests
{
    // 1.0 is 80 nits; 3.5 is the 280-nit setting on the AOC test monitor; 6.0 is 480 nits, the slider maximum.
    public static TheoryData<double> WhiteScales => new() { 1.0, 1.5, 2.5, 3.0, 3.5, 5.0, 6.0 };

    [Theory]
    [MemberData(nameof(WhiteScales))]
    public void EverySdrLevelRoundTripsExactly(double scale)
    {
        var converter = new ScRgbConverter(scale);

        for (int level = 0; level < 256; level++)
            Assert.Equal(level, converter.Map(ComposeLikeDwm(level, scale)));
    }

    [Fact]
    public void AllSrgbColorsRoundTripExactly()
    {
        const double scale = 3.5;
        var converter = new ScRgbConverter(scale);
        var composed = new ushort[256];
        for (int level = 0; level < 256; level++)
            composed[level] = ComposeLikeDwm(level, scale);

        // One row per red level: 65,536 pixels covering every green/blue pair.
        var row = new ushort[256 * 256 * 4];
        var bgra = new byte[row.Length];
        for (int r = 0; r < 256; r++)
        {
            for (int g = 0, i = 0; g < 256; g++)
            {
                for (int b = 0; b < 256; b++, i += 4)
                {
                    row[i] = composed[r];
                    row[i + 1] = composed[g];
                    row[i + 2] = composed[b];
                    row[i + 3] = BitConverter.HalfToUInt16Bits(Half.One);
                }
            }

            converter.ConvertPixels(row, bgra);

            for (int g = 0, i = 0; g < 256; g++)
            {
                for (int b = 0; b < 256; b++, i += 4)
                {
                    if (bgra[i] != b || bgra[i + 1] != g || bgra[i + 2] != r || bgra[i + 3] != 255)
                        Assert.Fail($"({r},{g},{b}) came back as ({bgra[i + 2]},{bgra[i + 1]},{bgra[i]},{bgra[i + 3]})");
                }
            }
        }
    }

    [Fact]
    public void LookupMatchesDoublePrecisionReferenceForEveryHalfValue()
    {
        const double scale = 3.5;
        var converter = new ScRgbConverter(scale);

        for (int bits = 0; bits <= ushort.MaxValue; bits++)
        {
            double value = (double)BitConverter.UInt16BitsToHalf((ushort)bits);
            Assert.Equal(ReferenceSrgb8(value, scale), converter.Map((ushort)bits));
        }
    }

    [Theory]
    [InlineData(-0.5, 0)]
    [InlineData(-0.0, 0)]
    [InlineData(4.0, 255)]
    [InlineData(1000.0, 255)]
    [InlineData(double.PositiveInfinity, 255)]
    [InlineData(double.NegativeInfinity, 0)]
    [InlineData(double.NaN, 0)]
    public void ValuesOutsideSdrRangeClip(double scRgb, byte expected)
    {
        var converter = new ScRgbConverter(3.5);

        Assert.Equal(expected, converter.Map(BitConverter.HalfToUInt16Bits((Half)scRgb)));
    }

    [Fact]
    public void ConvertPixelsWritesOpaqueBgraInChannelOrder()
    {
        const double scale = 2.5;
        var converter = new ScRgbConverter(scale);
        ushort[] rgba = [ComposeLikeDwm(10, scale), ComposeLikeDwm(20, scale), ComposeLikeDwm(30, scale), 0];
        var bgra = new byte[4];

        converter.ConvertPixels(rgba, bgra);

        Assert.Equal(new byte[] { 30, 20, 10, 255 }, bgra);
    }

    [Fact]
    public void FromSdrWhiteLevelUsesThousandAsEightyNits()
    {
        Assert.Equal(3.5, ScRgbConverter.FromSdrWhiteLevel(3500).SdrWhiteScale);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void RejectsInvalidScale(double scale)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScRgbConverter(scale));
    }

    /// <summary>What DWM stores for an 8-bit SDR level: piecewise sRGB to linear, times the white scale, rounded to FP16.</summary>
    private static ushort ComposeLikeDwm(int level, double scale)
        => BitConverter.HalfToUInt16Bits((Half)(Transfer.ToLinear(level / 255.0, TransferFunction.SrgbPiecewise) * scale));

    /// <summary>Independent restatement of the conversion, kept separate from the production code on purpose.</summary>
    private static byte ReferenceSrgb8(double scRgb, double scale)
    {
        if (double.IsNaN(scRgb))
            return 0;
        double linear = Math.Min(Math.Max(scRgb / scale, 0), 1);
        double encoded = linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
        return (byte)Math.Floor(encoded * 255 + 0.5);
    }
}
