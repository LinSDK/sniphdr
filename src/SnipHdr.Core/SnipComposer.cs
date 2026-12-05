using System.Numerics;
using System.Runtime.InteropServices;

namespace SnipHdr.Core;

/// <summary>One monitor's captured desktop, as raw pixels placed in desktop coordinates.</summary>
/// <param name="Bounds">Where the image sits on the desktop, in physical pixels.</param>
/// <param name="IsHalfFloat">True for R16G16B16A16_FLOAT scRGB (HDR), false for B8G8R8A8 (SDR).</param>
/// <param name="Pixels">Rows packed with no padding.</param>
/// <param name="SdrWhiteScale">The monitor's SDR white in scRGB units; only used for half-float images.</param>
public sealed record MonitorImage(PixelRect Bounds, bool IsHalfFloat, byte[] Pixels, double SdrWhiteScale)
{
    public int BytesPerPixel => IsHalfFloat ? 8 : 4;
}

/// <summary>
/// Cuts a snip out of the captured monitors and turns it into ordinary 8-bit sRGB.
/// Each monitor's part is converted with that monitor's own SDR white level.
/// </summary>
public static class SnipComposer
{
    private static readonly Dictionary<double, ScRgbConverter> Converters = [];

    /// <summary>
    /// Returns BGRA pixels for <paramref name="area"/>. Parts no monitor covers, and parts outside
    /// <paramref name="outline"/> when one is given (freeform snips), come out fully transparent.
    /// </summary>
    public static byte[] Compose(IReadOnlyList<MonitorImage> monitors, PixelRect area, IReadOnlyList<Vector2>? outline = null)
    {
        if (area.IsEmpty)
            throw new ArgumentException("Snip area is empty.", nameof(area));

        int width = area.Width;
        var output = new byte[width * area.Height * 4];

        foreach (MonitorImage monitor in monitors)
        {
            PixelRect part = monitor.Bounds.Intersect(area);
            if (part.IsEmpty)
                continue;

            ScRgbConverter? converter = monitor.IsHalfFloat ? ConverterFor(monitor.SdrWhiteScale) : null;
            int sourceStride = monitor.Bounds.Width * monitor.BytesPerPixel;
            for (int y = part.Top; y < part.Bottom; y++)
            {
                int sourceOffset = (y - monitor.Bounds.Top) * sourceStride + (part.Left - monitor.Bounds.Left) * monitor.BytesPerPixel;
                Span<byte> destination = output.AsSpan(((y - area.Top) * width + (part.Left - area.Left)) * 4, part.Width * 4);
                if (converter is not null)
                {
                    ReadOnlySpan<byte> row = monitor.Pixels.AsSpan(sourceOffset, part.Width * 8);
                    converter.ConvertPixels(MemoryMarshal.Cast<byte, ushort>(row), destination);
                }
                else
                {
                    monitor.Pixels.AsSpan(sourceOffset, part.Width * 4).CopyTo(destination);
                    for (int i = 3; i < destination.Length; i += 4)
                        destination[i] = 255;
                }
            }
        }

        if (outline is { Count: >= 3 })
            PolygonMask.ClearOutside(output, area, outline);

        return output;
    }

    private static ScRgbConverter ConverterFor(double scale)
    {
        lock (Converters)
        {
            if (!Converters.TryGetValue(scale, out ScRgbConverter? converter))
                Converters[scale] = converter = new ScRgbConverter(scale);
            return converter;
        }
    }
}
