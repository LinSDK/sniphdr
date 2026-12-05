using SnipHdr.Core;
using Vortice.Mathematics;

namespace SnipHdr.App.Overlay;

/// <summary>
/// UI colors for one monitor. On an HDR monitor the overlay draws in linear scRGB, so ordinary sRGB
/// colors are linearized and lifted to the monitor's SDR white; otherwise they would look dim.
/// </summary>
internal readonly struct Palette(bool hdr, double sdrWhiteScale)
{
    /// <summary>How strongly the frozen screen is darkened outside the selection, as seen in SDR.</summary>
    public const float DimStrength = 0.5f; // measured from Snipping Tool's overlay

    public Color4 FromSrgb(byte r, byte g, byte b, float alpha = 1f)
        => hdr
            ? new Color4(Lift(r), Lift(g), Lift(b), alpha)
            : new Color4(r / 255f, g / 255f, b / 255f, alpha);

    /// <summary>
    /// Black at this alpha gives the same darkening in either mode. SDR blends gamma-encoded values,
    /// HDR blends light, so the same look needs a stronger alpha in linear light.
    /// </summary>
    public Color4 Dim => new(0, 0, 0, hdr ? 1f - MathF.Pow(1f - DimStrength, 2.2f) : DimStrength);

    private float Lift(byte value)
        => (float)(Transfer.ToLinear(value / 255.0, TransferFunction.SrgbPiecewise) * sdrWhiteScale);
}
