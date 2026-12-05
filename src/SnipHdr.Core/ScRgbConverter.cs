namespace SnipHdr.Core;

/// <summary>
/// Turns DWM's FP16 scRGB composition back into the 8-bit sRGB values that SDR content had.
/// </summary>
/// <remarks>
/// In HDR mode DWM linearizes SDR content and multiplies it by the SDR white scale
/// (SDR white level / 80 nits). Undoing that is independent per channel, so the whole
/// conversion is one 65,536-entry lookup indexed by the raw FP16 bits.
/// </remarks>
public sealed class ScRgbConverter
{
    private readonly byte[] _lut = new byte[ushort.MaxValue + 1];

    /// <param name="hdrWhite">
    /// Null converts exactly and clips above SDR white (right for SDR content). Otherwise, where the HDR content puts
    /// white, as a multiple of SDR white (Auto HDR puts a game's white near the display's peak): values are passed
    /// through <see cref="UndoAutoHdr"/> first, so HDR surfaces (Auto HDR games, HDR video) come out the way the
    /// content looks in SDR. Values of 1 or less mean no headroom: exact.
    /// </param>
    public ScRgbConverter(double sdrWhiteScale, TransferFunction transfer = TransferFunction.SrgbPiecewise, double? hdrWhite = null)
    {
        if (hdrWhite is { } white && (!(white > 0) || double.IsInfinity(white)))
            throw new ArgumentOutOfRangeException(nameof(hdrWhite), hdrWhite, "White must be positive and finite.");

        if (!(sdrWhiteScale > 0) || double.IsInfinity(sdrWhiteScale))
            throw new ArgumentOutOfRangeException(nameof(sdrWhiteScale), sdrWhiteScale, "Scale must be positive and finite.");

        SdrWhiteScale = sdrWhiteScale;
        Transfer = transfer;
        HdrWhite = hdrWhite;
        for (int bits = 0; bits <= ushort.MaxValue; bits++)
        {
            double value = (double)BitConverter.UInt16BitsToHalf((ushort)bits);
            double sdr = hdrWhite is { } w ? UndoAutoHdr(value / sdrWhiteScale, w, sdrWhiteScale) : value / sdrWhiteScale;
            _lut[bits] = double.IsNaN(value)
                ? (byte)0
                : (byte)Math.Round(255 * Core.Transfer.ToEncoded(Math.Clamp(sdr, 0, 1), transfer), MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>Creates a converter from a DISPLAYCONFIG_SDR_WHITE_LEVEL value, where 1000 means 80 nits.</summary>
    public static ScRgbConverter FromSdrWhiteLevel(uint sdrWhiteLevel, TransferFunction transfer = TransferFunction.SrgbPiecewise)
        => new(sdrWhiteLevel / 1000.0, transfer);

    /// <summary>scRGB value of SDR white: SDR white level in nits divided by 80.</summary>
    public double SdrWhiteScale { get; }

    public TransferFunction Transfer { get; }

    /// <summary>Where HDR content puts white (multiple of SDR white), or null for the exact conversion.</summary>
    public double? HdrWhite { get; }

    /// <summary>Converts one FP16 channel value, given as raw bits, to its 8-bit sRGB value.</summary>
    public byte Map(ushort halfBits) => _lut[halfBits];

    private bool[]? _onLevel;

    /// <summary>
    /// True when the value is exactly what DWM makes of an 8-bit SDR level at this scale: within 0.06 of a whole
    /// level before rounding, and not above SDR white. SDR content drawn inside an HDR surface (a browser page
    /// next to an HDR video) lands on these levels. Auto HDR output and HDR media mostly do not.
    /// </summary>
    public bool IsSdrLevel(ushort halfBits)
    {
        bool[] table = _onLevel ??= BuildLevelTable();
        return table[halfBits];
    }

    private bool[] BuildLevelTable()
    {
        var table = new bool[ushort.MaxValue + 1];
        for (int bits = 0; bits <= ushort.MaxValue; bits++)
        {
            double value = (double)BitConverter.UInt16BitsToHalf((ushort)bits) / SdrWhiteScale;
            if (double.IsNaN(value) || value < 0 || value > 1.0005)
                continue;
            double level = 255 * Core.Transfer.ToEncoded(Math.Min(value, 1), Transfer);
            table[bits] = Math.Abs(level - Math.Round(level)) <= 0.06;
        }

        return table;
    }

    /// <summary>Converts R16G16B16A16_FLOAT pixels to opaque B8G8R8A8 pixels.</summary>
    public void ConvertPixels(ReadOnlySpan<ushort> rgbaHalf, Span<byte> bgra)
    {
        if (rgbaHalf.Length % 4 != 0)
            throw new ArgumentException("Input must hold whole RGBA pixels.", nameof(rgbaHalf));
        if (bgra.Length < rgbaHalf.Length)
            throw new ArgumentException("Output is smaller than the input.", nameof(bgra));

        byte[] lut = _lut;
        for (int i = 0; i < rgbaHalf.Length; i += 4)
        {
            bgra[i] = lut[rgbaHalf[i + 2]];
            bgra[i + 1] = lut[rgbaHalf[i + 1]];
            bgra[i + 2] = lut[rgbaHalf[i]];
            bgra[i + 3] = 255;
        }
    }

    /// <summary>
    /// Maps HDR linear light (relative to SDR white) back to SDR linear light, undoing Windows' Auto HDR expansion.
    /// </summary>
    /// <param name="linear">HDR value, relative to SDR white.</param>
    /// <param name="white">Where the content puts SDR white (relative to SDR white): Auto HDR's target peak.</param>
    /// <param name="sdrWhiteScale">The SDR brightness setting (SDR white nits / 80).</param>
    /// <remarks>
    /// Auto HDR is undocumented, so this is a model fitted to measurements: Genshin Impact under Auto HDR against
    /// the same screen with HDR off, at SDR brightness 80, 120, 200, 280 and 400 nits and with targets of 420 and
    /// about 1000 nits. Tuned on colour difference: mean ΔE 5.6-9.2 per setting against HDR off (the old
    /// single-setting curve: 7.6-10; Windows' own screenshot: 27-38), much of it animation between the captures. Auto HDR lifts shadows by a gain <c>a</c> and
    /// bends highlights up to <c>white</c>:
    /// <c>hdr = a·sdr·(1 + (white/a - 1)·sdr²)</c> with <c>a = 1.6·white^0.2·s^-0.3</c>, kept between 1 and
    /// <c>white</c>. This method solves that for <c>sdr</c>. Values at or above <c>white</c> clip to SDR white.
    /// </remarks>
    public static double UndoAutoHdr(double linear, double white, double sdrWhiteScale = 1.0)
    {
        if (white <= 1 + 1e-6 || linear <= 0 || double.IsNaN(linear))
            return linear;
        if (linear >= white)
            return 1;

        double a = ShadowGain(white, sdrWhiteScale);
        double bend = white / a - 1;
        double low = 0, high = 1;
        for (int i = 0; i < 48; i++)
        {
            double mid = (low + high) / 2;
            if (a * mid * (1 + bend * Math.Pow(mid, HighlightShape)) < linear)
                low = mid;
            else
                high = mid;
        }

        return (low + high) / 2;
    }

    /// <summary>The forward model of <see cref="UndoAutoHdr"/>: what Auto HDR makes of an SDR value.</summary>
    public static double ApplyAutoHdr(double sdr, double white, double sdrWhiteScale = 1.0)
    {
        if (white <= 1 + 1e-6)
            return sdr;
        double a = ShadowGain(white, sdrWhiteScale);
        return a * sdr * (1 + (white / a - 1) * Math.Pow(Math.Clamp(sdr, 0, 1), HighlightShape));
    }

    private const double HighlightShape = 2.0;

    private static double ShadowGain(double white, double sdrWhiteScale)
        => Math.Clamp(1.6 * Math.Pow(white, 0.2) * Math.Pow(sdrWhiteScale, -0.3), 1, white);

    /// <summary>
    /// The 8-bit sRGB value an scRGB channel value stands for, before rounding.
    /// Values outside SDR range are clipped to black or white.
    /// </summary>
    public static double ToSrgb8Unrounded(double scRgb, double sdrWhiteScale, TransferFunction transfer)
        => 255 * SnipHdr.Core.Transfer.ToEncoded(Math.Clamp(scRgb / sdrWhiteScale, 0, 1), transfer);
}
