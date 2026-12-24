using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.Mathematics;

namespace SnipHdr.App.Overlay;

/// <summary>
/// Places UI drawn in ordinary sRGB onto the overlay. On HDR monitors the layer is converted to linear scRGB
/// and lifted to the monitor's SDR white, so it looks the way the same UI looks in Windows.
/// </summary>
internal static class SdrLayer
{
    public static void Draw(ID2D1DeviceContext dc, ID2D1Image layer, Vector2 offset, double sdrWhiteScale, bool hdr)
    {
        if (!hdr)
        {
            dc.DrawImage(layer, offset, null, InterpolationMode.NearestNeighbor, CompositeMode.SourceOver);
            return;
        }

        using var toLinear = new ColorManagement(dc);
        using ID2D1ColorContext srgb = dc.CreateColorContext(ColorSpace.Srgb, Array.Empty<byte>(), 0);
        using ID2D1ColorContext scRgb = dc.CreateColorContext(ColorSpace.ScRgb, Array.Empty<byte>(), 0);
        toLinear.SetInput(0, layer, true);
        toLinear.SourceColorContext = srgb;
        toLinear.DestinationColorContext = scRgb;
        toLinear.Quality = ColormanagementQuality.Best;

        using var lift = new ColorMatrix(dc);
        lift.SetInputEffect(0, toLinear, true);
        float s = (float)sdrWhiteScale;
        lift.Matrix = new Matrix5x4(
            s, 0, 0, 0,
            0, s, 0, 0,
            0, 0, s, 0,
            0, 0, 0, 1,
            0, 0, 0, 0);
        // Output hands out a new reference each time. One left behind keeps the whole graphics device alive: its
        // driver threads and the full-screen textures, about 240 MB for every snip on a 4K HDR display.
        using ID2D1Image lifted = lift.Output;
        dc.DrawImage(lifted, offset, null, InterpolationMode.NearestNeighbor, CompositeMode.SourceOver);
    }
}
