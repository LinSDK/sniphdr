namespace SnipHdr.Core;

/// <summary>The colour codes Snipping Tool's colour picker offers.</summary>
public enum ColorFormat
{
    Hex,
    Rgb,
    Hsl,
}

/// <summary>Writes an 8-bit sRGB colour as a HEX, RGB or HSL code.</summary>
public static class ColorText
{
    public static string Format(byte r, byte g, byte b, ColorFormat format) => format switch
    {
        ColorFormat.Hex => $"#{r:X2}{g:X2}{b:X2}",
        ColorFormat.Rgb => $"rgb({r}, {g}, {b})",
        ColorFormat.Hsl => FormatHsl(r, g, b),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static string Label(ColorFormat format) => format switch
    {
        ColorFormat.Hex => "HEX",
        ColorFormat.Rgb => "RGB",
        ColorFormat.Hsl => "HSL",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>Hue in degrees [0, 360), saturation and lightness in percent, each rounded to a whole number.</summary>
    public static (int Hue, int Saturation, int Lightness) ToHsl(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
        double lightness = (max + min) / 2, delta = max - min;
        double hue = 0, saturation = 0;
        if (delta > 0)
        {
            saturation = delta / (1 - Math.Abs(2 * lightness - 1));
            if (max == rf)
                hue = 60 * (((gf - bf) / delta) % 6);
            else if (max == gf)
                hue = 60 * ((bf - rf) / delta + 2);
            else
                hue = 60 * ((rf - gf) / delta + 4);
            if (hue < 0)
                hue += 360;
        }

        int h = (int)Math.Round(hue, MidpointRounding.AwayFromZero) % 360;
        return (h, (int)Math.Round(saturation * 100, MidpointRounding.AwayFromZero), (int)Math.Round(lightness * 100, MidpointRounding.AwayFromZero));
    }

    private static string FormatHsl(byte r, byte g, byte b)
    {
        (int h, int s, int l) = ToHsl(r, g, b);
        return $"hsl({h}, {s}%, {l}%)";
    }
}
