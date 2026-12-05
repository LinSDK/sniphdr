namespace SnipHdr.Lab;

/// <summary>How closely one BGRA image matches a reference over a region.</summary>
internal readonly record struct MatchResult(
    long Pixels,
    double Exact,
    double Within1,
    double Within2,
    double DeltaEUnder1,
    double MeanDeltaE,
    double MaxDeltaE);

internal static class MatchMetrics
{
    /// <summary>
    /// Compares two BGRA images over a rectangle. "Within N" means every channel of the pixel
    /// differs by at most N levels; ΔE is CIEDE2000 on sRGB.
    /// </summary>
    public static MatchResult Compare(
        ReadOnlySpan<byte> image, int imageStride, int imageX, int imageY,
        ReadOnlySpan<byte> reference, int referenceStride, int referenceX, int referenceY,
        int width, int height)
    {
        long pixels = 0, exact = 0, within1 = 0, within2 = 0, deUnder1 = 0;
        double sumDe = 0, maxDe = 0;
        for (int y = 0; y < height; y++)
        {
            int a = (imageY + y) * imageStride + imageX * 4;
            int b = (referenceY + y) * referenceStride + referenceX * 4;
            for (int x = 0; x < width; x++, a += 4, b += 4)
            {
                int diff = Math.Max(Math.Abs(image[a] - reference[b]),
                    Math.Max(Math.Abs(image[a + 1] - reference[b + 1]), Math.Abs(image[a + 2] - reference[b + 2])));
                pixels++;
                if (diff == 0) { exact++; within1++; within2++; deUnder1++; continue; }
                if (diff <= 1) within1++;
                if (diff <= 2) within2++;

                double de = DeltaE2000(
                    image[a + 2], image[a + 1], image[a],
                    reference[b + 2], reference[b + 1], reference[b]);
                sumDe += de;
                if (de < 1) deUnder1++;
                if (de > maxDe) maxDe = de;
            }
        }

        return new MatchResult(pixels, (double)exact / pixels, (double)within1 / pixels,
            (double)within2 / pixels, (double)deUnder1 / pixels, sumDe / pixels, maxDe);
    }

    private static double DeltaE2000(int r1, int g1, int b1, int r2, int g2, int b2)
    {
        var (l1, a1, bb1) = ToLab(r1, g1, b1);
        var (l2, a2, bb2) = ToLab(r2, g2, b2);

        double c1 = Math.Sqrt(a1 * a1 + bb1 * bb1), c2 = Math.Sqrt(a2 * a2 + bb2 * bb2);
        double cMean = (c1 + c2) / 2;
        double g = 0.5 * (1 - Math.Sqrt(Math.Pow(cMean, 7) / (Math.Pow(cMean, 7) + Math.Pow(25, 7))));
        double ap1 = (1 + g) * a1, ap2 = (1 + g) * a2;
        double cp1 = Math.Sqrt(ap1 * ap1 + bb1 * bb1), cp2 = Math.Sqrt(ap2 * ap2 + bb2 * bb2);
        double hp1 = Hue(bb1, ap1), hp2 = Hue(bb2, ap2);

        double dl = l2 - l1, dc = cp2 - cp1;
        double dhp = cp1 * cp2 == 0 ? 0
            : Math.Abs(hp2 - hp1) <= 180 ? hp2 - hp1
            : hp2 - hp1 > 180 ? hp2 - hp1 - 360 : hp2 - hp1 + 360;
        double dh = 2 * Math.Sqrt(cp1 * cp2) * Math.Sin(Rad(dhp / 2));

        double lMean = (l1 + l2) / 2, cpMean = (cp1 + cp2) / 2;
        double hMean = cp1 * cp2 == 0 ? hp1 + hp2
            : Math.Abs(hp1 - hp2) <= 180 ? (hp1 + hp2) / 2
            : hp1 + hp2 < 360 ? (hp1 + hp2 + 360) / 2 : (hp1 + hp2 - 360) / 2;
        double t = 1 - 0.17 * Math.Cos(Rad(hMean - 30)) + 0.24 * Math.Cos(Rad(2 * hMean))
            + 0.32 * Math.Cos(Rad(3 * hMean + 6)) - 0.20 * Math.Cos(Rad(4 * hMean - 63));
        double sl = 1 + 0.015 * (lMean - 50) * (lMean - 50) / Math.Sqrt(20 + (lMean - 50) * (lMean - 50));
        double sc = 1 + 0.045 * cpMean, sh = 1 + 0.015 * cpMean * t;
        double rt = -2 * Math.Sqrt(Math.Pow(cpMean, 7) / (Math.Pow(cpMean, 7) + Math.Pow(25, 7)))
            * Math.Sin(Rad(60 * Math.Exp(-Math.Pow((hMean - 275) / 25, 2))));

        double x = dl / sl, y = dc / sc, z = dh / sh;
        return Math.Sqrt(x * x + y * y + z * z + rt * y * z);
    }

    private static (double L, double A, double B) ToLab(int r, int g, int b)
    {
        double lr = SnipHdr.Core.Transfer.ToLinear(r / 255.0, SnipHdr.Core.TransferFunction.SrgbPiecewise);
        double lg = SnipHdr.Core.Transfer.ToLinear(g / 255.0, SnipHdr.Core.TransferFunction.SrgbPiecewise);
        double lb = SnipHdr.Core.Transfer.ToLinear(b / 255.0, SnipHdr.Core.TransferFunction.SrgbPiecewise);
        double x = (0.4124564 * lr + 0.3575761 * lg + 0.1804375 * lb) / 0.95047;
        double y = 0.2126729 * lr + 0.7151522 * lg + 0.0721750 * lb;
        double z = (0.0193339 * lr + 0.1191920 * lg + 0.9503041 * lb) / 1.08883;
        double fx = F(x), fy = F(y), fz = F(z);
        return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));

        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (24389.0 / 27 * t + 16) / 116;
    }

    private static double Hue(double b, double a)
    {
        if (a == 0 && b == 0) return 0;
        double h = Math.Atan2(b, a) * 180 / Math.PI;
        return h < 0 ? h + 360 : h;
    }

    private static double Rad(double degrees) => degrees * Math.PI / 180;
}
