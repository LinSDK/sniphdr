using SnipHdr.Core;
using SnipHdr.Platform.Capture;

namespace SnipHdr.App.Overlay;

/// <summary>
/// Windows' acrylic, recreated on the CPU: the dimmed screen behind a surface, blurred,
/// tinted and lightly grained. Works on the SDR values so it matches what SDR composition shows.
/// </summary>
internal static class Acrylic
{
    private const double BlurDip = 30;

    /// <summary>
    /// Returns opaque BGRA pixels for <paramref name="area"/> (desktop pixels). <paramref name="dim"/> is the
    /// overlay's darkening (0.5 = half), applied before blurring because acrylic sees the dimmed screen.
    /// </summary>
    public static byte[] Render(IReadOnlyList<MonitorCapture> monitors, PixelRect area, double dim, byte tint, float opacity, double scale,
        PixelRect patchArea = default, byte[]? patch = null)
    {
        // WinUI acrylic: Gaussian blur of 30 DIPs standard deviation, sampling only what lies under the surface
        // and repeating its edge pixels beyond that. Three box passes of radius ~sigma approximate the Gaussian.
        double sigma = BlurDip * scale;
        int radius = Math.Max(1, (int)Math.Round((Math.Sqrt(4 * sigma * sigma + 1) - 1) / 2));
        PixelRect source = area;
        PixelRect monitor = monitors.Select(m => m.ToMonitorImage().Bounds).FirstOrDefault(b => !b.Intersect(area).IsEmpty);
        PixelRect available = monitor.IsEmpty ? source : source.Intersect(monitor);
        byte[] backdrop = SnipComposer.Compose(monitors.Select(m => m.ToMonitorImage()).ToList(), available);

        int w = source.Width, h = source.Height;
        var plane = new float[w * h * 3];
        float keep = (float)(1 - dim);
        for (int y = 0; y < h; y++)
        {
            int sy = Math.Clamp(source.Top + y, available.Top, available.Bottom - 1) - available.Top;
            for (int x = 0; x < w; x++)
            {
                int sx = Math.Clamp(source.Left + x, available.Left, available.Right - 1) - available.Left;
                int i = (sy * available.Width + sx) * 4, p = (y * w + x) * 3;
                plane[p] = backdrop[i] * keep;
                plane[p + 1] = backdrop[i + 1] * keep;
                plane[p + 2] = backdrop[i + 2] * keep;
            }
        }

        // Surfaces already on screen (the toolbar, under the menu) are part of the backdrop, undimmed.
        if (patch is not null)
        {
            PixelRect overlap = patchArea.Intersect(source);
            for (int y = overlap.Top; y < overlap.Bottom; y++)
            {
                for (int x = overlap.Left; x < overlap.Right; x++)
                {
                    int q = ((y - patchArea.Top) * patchArea.Width + x - patchArea.Left) * 4;
                    int p = ((y - source.Top) * w + x - source.Left) * 3;
                    plane[p] = patch[q];
                    plane[p + 1] = patch[q + 1];
                    plane[p + 2] = patch[q + 2];
                }
            }
        }

        // Three box passes in each direction approximate a Gaussian.
        var scratch = new float[plane.Length];
        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlur(plane, scratch, w, h, radius, horizontal: true);
            BoxBlur(scratch, plane, w, h, radius, horizontal: false);
        }

        var output = new byte[area.Width * area.Height * 4];
        int ox = area.Left - source.Left, oy = area.Top - source.Top;
        for (int y = 0; y < area.Height; y++)
        {
            for (int x = 0; x < area.Width; x++)
            {
                int p = ((y + oy) * w + x + ox) * 3, o = (y * area.Width + x) * 4;
                float grain = Noise(x + area.Left, y + area.Top) * 1.6f;
                for (int c = 0; c < 3; c++)
                    output[o + c] = (byte)Math.Clamp(opacity * tint + (1 - opacity) * plane[p + c] + grain + 0.5f, 0, 255);
                output[o + 3] = 255;
            }
        }

        return output;
    }

    private static void BoxBlur(float[] input, float[] output, int w, int h, int r, bool horizontal)
    {
        int lines = horizontal ? h : w, length = horizontal ? w : h;
        int step = horizontal ? 3 : w * 3, lineStep = horizontal ? w * 3 : 3;
        float scale = 1f / (2 * r + 1);
        Parallel.For(0, lines, line =>
        {
            int start = line * lineStep;
            for (int c = 0; c < 3; c++)
            {
                float sum = 0;
                for (int k = -r; k <= r; k++)
                    sum += input[start + Math.Clamp(k, 0, length - 1) * step + c];
                for (int i = 0; i < length; i++)
                {
                    output[start + i * step + c] = sum * scale;
                    sum += input[start + Math.Min(i + r + 1, length - 1) * step + c] - input[start + Math.Max(i - r, 0) * step + c];
                }
            }
        });
    }

    /// <summary>Fixed per-pixel grain in [-1, 1], like acrylic's noise texture.</summary>
    private static float Noise(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177;
        return ((h ^ (h >> 16)) & 0xFFFF) / 32767.5f - 1f;
    }
}
