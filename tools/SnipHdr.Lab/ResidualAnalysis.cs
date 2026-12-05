using System.Runtime.InteropServices;
using SnipHdr.Core;
using SnipHdr.Platform.Capture;

namespace SnipHdr.Lab;

/// <summary>How often each FP16 channel value occurs in the SDR pixels of a capture.</summary>
internal sealed class ChannelHistogram
{
    public long[] Counts { get; } = new long[ushort.MaxValue + 1];
    public long SdrPixels { get; set; }
    public long AboveWhitePixels { get; set; }
    public long NegativePixels { get; set; }
    public long NanPixels { get; set; }
}

/// <summary>How well one composition model explains the captured values.</summary>
internal readonly record struct ModelFit(
    double Scale,
    TransferFunction Transfer,
    long Samples,
    int DistinctValues,
    double Within005,
    double Within010,
    double Within025,
    double MeanAbsResidual);

/// <summary>
/// Checks the composition model from a single HDR capture, with no SDR reference needed.
/// </summary>
/// <remarks>
/// If DWM stored SDR content as piecewise-sRGB-to-linear times the white scale, undoing that
/// puts every channel within FP16 rounding (a few hundredths of a level) of a whole 8-bit
/// value. A wrong curve or scale spreads the leftovers evenly between -0.5 and +0.5, so only
/// about 10% would land within 0.05 by chance.
/// </remarks>
internal static class ResidualAnalysis
{
    private const byte Sdr = 0, Negative = 1, AboveWhite = 2, NotANumber = 3;

    public static ChannelHistogram Collect(CapturedFrame frame, double whiteScale)
    {
        if (frame.Format != CapturePixelFormat.RgbaHalf)
            throw new ArgumentException("Residual analysis needs an FP16 capture.", nameof(frame));

        // Small margin above white so FP16 rounding of white itself still counts as SDR.
        double aboveWhite = whiteScale * (1 + 1.0 / 256);
        var kind = new byte[ushort.MaxValue + 1];
        for (int bits = 0; bits <= ushort.MaxValue; bits++)
        {
            double value = (double)BitConverter.UInt16BitsToHalf((ushort)bits);
            kind[bits] = double.IsNaN(value) ? NotANumber
                : value < 0 ? Negative
                : value > aboveWhite ? AboveWhite
                : Sdr;
        }

        var histogram = new ChannelHistogram();
        long[] counts = histogram.Counts;
        ReadOnlySpan<ushort> pixels = MemoryMarshal.Cast<byte, ushort>(frame.Pixels);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            ushort r = pixels[i], g = pixels[i + 1], b = pixels[i + 2];
            byte worst = Math.Max(kind[r], Math.Max(kind[g], kind[b]));
            switch (worst)
            {
                case Sdr:
                    histogram.SdrPixels++;
                    counts[r]++;
                    counts[g]++;
                    counts[b]++;
                    break;
                case Negative:
                    histogram.NegativePixels++;
                    break;
                case AboveWhite:
                    histogram.AboveWhitePixels++;
                    break;
                default:
                    histogram.NanPixels++;
                    break;
            }
        }

        return histogram;
    }

    /// <summary>
    /// Scores one model. Channels that convert to pure black or white are skipped: they round
    /// to a whole value under any model and would only inflate the score.
    /// </summary>
    public static ModelFit Evaluate(ChannelHistogram histogram, double scale, TransferFunction transfer)
    {
        long samples = 0, within005 = 0, within010 = 0, within025 = 0;
        int distinct = 0;
        double sumAbs = 0;
        long[] counts = histogram.Counts;
        for (int bits = 0; bits <= ushort.MaxValue; bits++)
        {
            long count = counts[bits];
            if (count == 0)
                continue;

            double value = (double)BitConverter.UInt16BitsToHalf((ushort)bits);
            double level = ScRgbConverter.ToSrgb8Unrounded(value, scale, transfer);
            if (level < 0.5 || level > 254.5)
                continue;

            double residual = Math.Abs(level - Math.Round(level));
            distinct++;
            samples += count;
            sumAbs += residual * count;
            if (residual <= 0.05) within005 += count;
            if (residual <= 0.10) within010 += count;
            if (residual <= 0.25) within025 += count;
        }

        return samples == 0
            ? new ModelFit(scale, transfer, 0, 0, 0, 0, 0, 0)
            : new ModelFit(scale, transfer, samples, distinct,
                (double)within005 / samples, (double)within010 / samples, (double)within025 / samples, sumAbs / samples);
    }

    /// <summary>Finds the white scale that best explains the capture, searching ±10% around a starting guess.</summary>
    public static ModelFit BestScale(ChannelHistogram histogram, double around, TransferFunction transfer)
    {
        ModelFit best = Evaluate(histogram, around, transfer);
        for (int step = -400; step <= 400; step++)
        {
            double scale = around * (1 + step / 4000.0);
            ModelFit fit = Evaluate(histogram, scale, transfer);
            if (fit.Samples > 0 && fit.MeanAbsResidual < best.MeanAbsResidual)
                best = fit;
        }

        return best;
    }
}
