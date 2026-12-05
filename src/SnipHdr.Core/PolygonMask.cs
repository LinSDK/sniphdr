using System.Numerics;

namespace SnipHdr.Core;

/// <summary>Freeform snips: everything outside the traced outline becomes transparent.</summary>
public static class PolygonMask
{
    /// <summary>
    /// Clears (to transparent black) every pixel of <paramref name="bgra"/> whose center lies outside
    /// the closed polygon. Uses the even-odd rule, scanning one row at a time.
    /// </summary>
    public static void ClearOutside(Span<byte> bgra, PixelRect area, IReadOnlyList<Vector2> outline)
    {
        int width = area.Width;
        var crossings = new List<float>();
        for (int row = 0; row < area.Height; row++)
        {
            float y = area.Top + row + 0.5f;
            crossings.Clear();
            for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
            {
                Vector2 a = outline[i], b = outline[j];
                if ((a.Y > y) != (b.Y > y))
                    crossings.Add(a.X + (y - a.Y) / (b.Y - a.Y) * (b.X - a.X));
            }

            crossings.Sort();
            Span<byte> line = bgra.Slice(row * width * 4, width * 4);
            int x = 0;
            for (int k = 0; k + 1 < crossings.Count; k += 2)
            {
                // Pixel centers at area.Left + x + 0.5 inside [start, end) stay.
                int start = Math.Clamp((int)MathF.Ceiling(crossings[k] - area.Left - 0.5f), 0, width);
                int end = Math.Clamp((int)MathF.Ceiling(crossings[k + 1] - area.Left - 0.5f), 0, width);
                line[(x * 4)..(Math.Max(x, start) * 4)].Clear();
                x = Math.Max(x, end);
            }

            line[(x * 4)..].Clear();
        }
    }
}
