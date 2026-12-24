namespace SnipHdr.Core;

/// <summary>
/// Fixes the parts of Windows' own 8-bit rendering of an HDR screen that come out too bright.
/// </summary>
/// <remarks>
/// With HDR on, Windows renders SDR windows into its 8-bit capture correctly: the SDR brightness scale is
/// undone. HDR surfaces don't get that treatment. Auto HDR games, HDR video and other FP16 swap chains come out
/// as if SDR white were 80 nits, so at 280 nits they are 3.5 times too bright and mostly clipped to white
/// (measured on build 26300 with Genshin Impact under Auto HDR). Windows' Win+PrtScn has the same flaw.
///
/// Every pixel can be checked against both explanations, because the FP16 frame of the same moment is known.
/// One is "scaled" (the exact conversion matches) and the other is "unscaled" (conversion with scale 1 matches).
/// The screen is judged in 16-pixel tiles, because single pixels are noisy. Tiles where the unscaled explanation wins
/// are rebuilt from the FP16 frame. At a tile's edge with ordinary windows, each pixel goes with its own explanation,
/// so the edge of a game window stays sharp.
///
/// Both frames must show the same moment (see <see cref="FramePairing"/>). Where something moved in between, neither
/// explanation fits, and the picture would be stitched together from both moments: ghosting. Without an 8-bit
/// rendering of the same moment, use <see cref="ConvertAlone"/>.
///
/// Some tiles can't vote: where content is near or just above SDR white (Auto HDR lifts a light grey UI background
/// to about 1.05x white), both explanations and Windows' rendering are all (nearly) pure white. Such tiles join an
/// HDR surface they touch when their pixels are above white or off SDR levels and none look like SDR content, so the
/// whole surface is rebuilt alike instead of in a patchwork of rebuilt and clipped tiles.
///
/// The reverse happens too: a few tiles inside a game look like SDR content by chance, such as a flat grey that lands
/// on an SDR level. See <see cref="JoinEnclosedPatches"/>.
/// </remarks>
public static class HdrSurfaceRepair
{
    public const int TileSize = 16;

    /// <summary>How far apart the two explanations must be, in 8-bit levels, before a pixel's vote counts.</summary>
    private const int Margin = 2;

    /// <summary>Unscaled votes a tile needs before it is rebuilt (out of 256 pixels).</summary>
    private const int MinimumVotes = 8;

    /// <summary>
    /// Above SDR white at all (luminance, as a multiple of it). SDR content composed by Windows never exceeds SDR
    /// white; page white in an HDR browser is 1.000 or just under. Only used to grow a surface already found.
    /// </summary>
    private const float AboveWhite = 1.005f;

    /// <summary>
    /// Makes the 8-bit picture from the FP16 frame alone, for when there is no 8-bit rendering of the same moment.
    /// Everything gets the exact conversion, except HDR surfaces, which are found from their own evidence as at 80 nits
    /// (see <see cref="ClassifySdrInside"/>). Only translucent system surfaces come out slightly different from Windows'
    /// rendering.
    /// </summary>
    /// <param name="scaled">The exact conversion at the monitor's SDR white scale.</param>
    /// <param name="outputForWhite">Makes the HDR conversion for a white level (multiple of SDR white).</param>
    /// <param name="measuredWhite">The white measured in the HDR regions; null when there were none.</param>
    /// <param name="sdrOnly">Areas known to be SDR (window title bars and borders), in this image's pixels.</param>
    /// <param name="rebuilt">The number of pixels that got the HDR conversion.</param>
    public static byte[] ConvertAlone(ReadOnlySpan<ushort> rgbaHalf, int width, int height, ScRgbConverter scaled,
        Func<double, ScRgbConverter> outputForWhite, out double? measuredWhite, out int rebuilt, IReadOnlyList<PixelRect>? sdrOnly = null)
    {
        int length = checked(width * height * 4);
        var bgra = new byte[length];
        scaled.ConvertPixels(rgbaHalf[..length], bgra);
        // With the same conversion for both explanations no pixel votes, and the frame is judged by its own evidence.
        rebuilt = Apply(rgbaHalf, bgra, width, height, scaled, scaled, outputForWhite, out measuredWhite, sdrOnly);
        return bgra;
    }

    /// <summary>
    /// Rebuilds the over-bright parts of <paramref name="bgra"/> (Windows' 8-bit rendering, changed in place) from
    /// <paramref name="rgbaHalf"/> (the FP16 frame of the same monitor at the same moment).
    /// </summary>
    /// <param name="scaled">The exact conversion at the monitor's SDR white scale.</param>
    /// <param name="unscaled">The conversion at scale 1: what Windows does to HDR surfaces.</param>
    /// <param name="output">The conversion used for rebuilt pixels, usually <paramref name="scaled"/> with a highlight roll-off.</param>
    /// <returns>The number of pixels rebuilt.</returns>
    public static int Apply(ReadOnlySpan<ushort> rgbaHalf, Span<byte> bgra, int width, int height,
        ScRgbConverter scaled, ScRgbConverter unscaled, ScRgbConverter output)
        => Apply(rgbaHalf, bgra, width, height, scaled, unscaled, _ => output, out _);

    /// <inheritdoc cref="Apply(ReadOnlySpan{ushort}, Span{byte}, int, int, ScRgbConverter, ScRgbConverter, Func{double, ScRgbConverter}, out double?, IReadOnlyList{PixelRect}?)"/>
    public static int Apply(ReadOnlySpan<ushort> rgbaHalf, Span<byte> bgra, int width, int height,
        ScRgbConverter scaled, ScRgbConverter unscaled, Func<double, ScRgbConverter> outputForWhite, out double? measuredWhite)
        => Apply(rgbaHalf, bgra, width, height, scaled, unscaled, outputForWhite, out measuredWhite, null);

    /// <summary>
    /// As above, with the HDR conversion made for the white the HDR regions actually reach: Auto HDR's target
    /// isn't always the peak Windows reports (measured: 1200 reported, about 1010 used), but game UI is white, so
    /// the brightest content of the regions shows it.
    /// </summary>
    /// <param name="outputForWhite">Makes the HDR conversion for a white level (multiple of SDR white).</param>
    /// <param name="measuredWhite">The white measured in the HDR regions; null when there were none.</param>
    /// <param name="sdrOnly">
    /// Areas (in this image's pixels) known to be SDR, such as window title bars and borders, which Windows draws
    /// itself. Never rebuilt. At 80 nits they matter: translucent title bars sit between SDR levels like a game does.
    /// </param>
    public static unsafe int Apply(ReadOnlySpan<ushort> rgbaHalf, Span<byte> bgra, int width, int height,
        ScRgbConverter scaled, ScRgbConverter unscaled, Func<double, ScRgbConverter> outputForWhite, out double? measuredWhite,
        IReadOnlyList<PixelRect>? sdrOnly)
    {
        measuredWhite = null;
        long count = (long)width * height;
        if (rgbaHalf.Length < count * 4 || bgra.Length < count * 4)
            throw new ArgumentException("Buffers are smaller than the frame.");

        if (count == 0)
            return 0;

        // At 80 nits (scale 1), and in ConvertAlone, the two explanations are the same conversion, so pixels can't vote:
        // SDR content is already right, and HDR surfaces are found from their own evidence alone (see
        // ClassifySdrInside). Auto HDR still expands games to the display's peak, so they still need rebuilding.
        bool blind = scaled.SdrWhiteScale == unscaled.SdrWhiteScale;

        // Clearly above SDR white: scaling an SDR image can overshoot white a little, HDR content goes well past it.
        float brightLimit = (float)(scaled.SdrWhiteScale * 1.05);
        float aboveWhiteLimit = (float)(scaled.SdrWhiteScale * AboveWhite);

        int tilesX = (width + TileSize - 1) / TileSize, tilesY = (height + TileSize - 1) / TileSize;
        var votes = new sbyte[count]; // +1 unscaled, -1 scaled, 0 undecided
        var hdrTile = new bool[tilesX * tilesY];
        var onLevel = new int[tilesX * tilesY];   // pixels on SDR levels (SDR content inside an HDR surface)
        var offLevel = new int[tilesX * tilesY];  // pixels that are not (Auto HDR output, HDR media)
        var bright = new int[tilesX * tilesY];    // pixels clearly above SDR white
        var near = new int[tilesX * tilesY];      // pixels above SDR white at all
        var pageWhite = new int[tilesX * tilesY]; // pixels exactly at SDR white
        var scaledCount = new int[tilesX * tilesY]; // pixels voting scaled (SDR evidence)
        _ = scaled.IsSdrLevel(0); // build the table before the parallel passes
        int rebuilt = 0;

        fixed (ushort* halfPointer = rgbaHalf)
        fixed (byte* bgraPointer = bgra)
        {
            nint source = (nint)halfPointer, target = (nint)bgraPointer;

            // Pass 1, one band of tiles per task: vote per pixel and decide each tile.
            Parallel.For(0, tilesY, ty =>
            {
                var score = new int[tilesX];
                var unscaledVotes = new int[tilesX];
                var on = new int[tilesX];
                var off = new int[tilesX];
                var above = new int[tilesX];
                var nearWhite = new int[tilesX];
                var exactWhite = new int[tilesX];
                var scaledVotes = new int[tilesX];
                ushort* half = (ushort*)source;
                byte* image = (byte*)target;
                int y1 = Math.Min((ty + 1) * TileSize, height);
                for (int y = ty * TileSize; y < y1; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        long p = (long)y * width + x, i = p * 4;
                        ushort r = half[i], g = half[i + 1], b = half[i + 2];
                        sbyte vote = 0;
                        int errorScaled = MaxDifference(image, i, scaled.Map(r), scaled.Map(g), scaled.Map(b));
                        int errorUnscaled = MaxDifference(image, i, unscaled.Map(r), unscaled.Map(g), unscaled.Map(b));
                        if (errorUnscaled + Margin < errorScaled)
                            vote = 1;
                        else if (errorScaled + Margin < errorUnscaled || (errorScaled == 0 && errorUnscaled > Margin))
                            vote = -1;

                        // Pure black and pure white say nothing about how the content was made.
                        byte sr = scaled.Map(r), sg = scaled.Map(g), sb = scaled.Map(b);
                        bool clipsToWhite = (sr & sg & sb) == 255;
                        if (clipsToWhite && IsSdrWhite(scaled, r, g, b))
                            exactWhite[x / TileSize]++;
                        if (!((sr | sg | sb) == 0 || clipsToWhite))
                        {
                            if (scaled.IsSdrLevel(r) && scaled.IsSdrLevel(g) && scaled.IsSdrLevel(b))
                                on[x / TileSize]++;
                            else
                                off[x / TileSize]++;
                        }

                        // Bright means bright overall (luminance). ClearType text drawn into an FP16 surface
                        // overshoots white in single channels (e.g. red 1.09x, green 0.6x); that isn't HDR.
                        float luminance = 0.2126f * (float)BitConverter.UInt16BitsToHalf(r) + 0.7152f * (float)BitConverter.UInt16BitsToHalf(g)
                            + 0.0722f * (float)BitConverter.UInt16BitsToHalf(b);
                        // A light tint can be above white in one channel only (lavender: blue 1.06x, the rest 0.997x).
                        // Unlike a ClearType fringe, all of it is at least about white, so the exact conversion clips it.
                        if (luminance > aboveWhiteLimit || (clipsToWhite && Highest(r, g, b) > aboveWhiteLimit))
                            nearWhite[x / TileSize]++;
                        if (luminance > brightLimit)
                        {
                            above[x / TileSize]++;
                            // Brighter than SDR white overall: only an HDR surface can do that. Both explanations
                            // give pure white here, so without this, all-bright tiles (a white dress in an Auto HDR
                            // game) would never be rebuilt and stay clipped while the tiles around them are.
                            if (vote == 0)
                                vote = 1;
                        }

                        if (vote != 0)
                        {
                            votes[p] = vote;
                            score[x / TileSize] += vote;
                            if (vote > 0)
                                unscaledVotes[x / TileSize]++;
                            else
                                scaledVotes[x / TileSize]++;
                        }
                    }
                }

                for (int tx = 0; tx < tilesX; tx++)
                {
                    int t = ty * tilesX + tx;
                    hdrTile[t] = blind ? off[tx] + above[tx] > on[tx] : unscaledVotes[tx] >= MinimumVotes && score[tx] > 0;
                    onLevel[t] = on[tx];
                    offLevel[t] = off[tx];
                    bright[t] = above[tx];
                    near[t] = nearWhite[tx];
                    pageWhite[t] = exactWhite[tx];
                    scaledCount[t] = scaledVotes[tx];
                }
            });

            GrowIntoNearWhite(hdrTile, near, scaledCount, onLevel, offLevel, tilesX, tilesY);
            bool[] sdrInside = ClassifySdrInside(hdrTile, onLevel, offLevel, bright, near, tilesX, tilesY);
            if (blind)
            {
                // Windows' rendering is already right everywhere except real HDR regions: rebuild only those.
                for (int t = 0; t < hdrTile.Length; t++)
                    hdrTile[t] &= !sdrInside[t];
            }
            else
            {
                JoinEnclosedPatches(hdrTile, sdrInside, pageWhite, tilesX, tilesY);
            }

            // The white the HDR regions reach: 99.9th percentile of their brightest channel.
            var histogram = new long[ushort.MaxValue + 1];
            long hdrPixels = 0;
            for (int t = 0; t < hdrTile.Length; t++)
            {
                if (!hdrTile[t] || sdrInside[t])
                    continue;
                ushort* half = (ushort*)source;
                int x0 = t % tilesX * TileSize, y0 = t / tilesX * TileSize;
                for (int y = y0; y < Math.Min(y0 + TileSize, height); y++)
                {
                    for (int x = x0; x < Math.Min(x0 + TileSize, width); x++)
                    {
                        long i = ((long)y * width + x) * 4;
                        ushort r = half[i], g = half[i + 1], b = half[i + 2];
                        // Positive halves order like their bits; negatives (sign bit) count as zero.
                        ushort m = Math.Max((short)r < 0 ? (ushort)0 : r, Math.Max((short)g < 0 ? (ushort)0 : g, (short)b < 0 ? (ushort)0 : b));
                        histogram[m]++;
                        hdrPixels++;
                    }
                }
            }

            ScRgbConverter output = scaled;
            if (hdrPixels > 0)
            {
                long wanted = hdrPixels - hdrPixels / 1000, seen = 0;
                int bits = 0;
                for (; bits < histogram.Length; bits++)
                    if ((seen += histogram[bits]) >= wanted)
                        break;
                double white = Math.Max(1.0, (double)BitConverter.UInt16BitsToHalf((ushort)Math.Min(bits, 0x7BFF)) / scaled.SdrWhiteScale);
                measuredWhite = white;
                output = outputForWhite(white);
            }

            // Pass 2: rebuild HDR tiles, and pixels voting unscaled in the tiles around them.
            Parallel.For(0, tilesY, () => 0, (ty, _, done) =>
            {
                ushort* half = (ushort*)source;
                byte* image = (byte*)target;
                for (int tx = 0; tx < tilesX; tx++)
                {
                    bool self = hdrTile[ty * tilesX + tx];
                    bool allNeighbours = true, anyNeighbour = false;
                    int sdrNeighbours = 0, hdrNeighbours = 0;
                    for (int ny = ty - 1; ny <= ty + 1; ny++)
                    {
                        for (int nx = tx - 1; nx <= tx + 1; nx++)
                        {
                            if ((nx == tx && ny == ty) || nx < 0 || ny < 0 || nx >= tilesX || ny >= tilesY)
                                continue;
                            bool hdr = hdrTile[ny * tilesX + nx];
                            allNeighbours &= hdr;
                            anyNeighbour |= hdr;
                            if (hdr)
                            {
                                if (sdrInside[ny * tilesX + nx])
                                    sdrNeighbours++;
                                else
                                    hdrNeighbours++;
                            }
                        }
                    }

                    // Far from any HDR surface: Windows' rendering is right, so stray votes are noise.
                    if (!self && !anyNeighbour)
                        continue;

                    // A tile at the edge of an HDR surface takes its kind from the surface tiles around it.
                    bool exact = self ? sdrInside[ty * tilesX + tx] : sdrNeighbours >= hdrNeighbours;
                    ScRgbConverter convert = exact ? scaled : output;

                    int x0 = tx * TileSize, y0 = ty * TileSize;
                    int x1 = Math.Min(x0 + TileSize, width), y1 = Math.Min(y0 + TileSize, height);
                    PixelRect[]? keep = null;
                    if (sdrOnly is { Count: > 0 })
                    {
                        var tile = new PixelRect(x0, y0, x1, y1);
                        keep = sdrOnly.Where(r => !r.Intersect(tile).IsEmpty).ToArray();
                        if (keep.Length == 0)
                            keep = null;
                    }

                    for (int y = y0; y < y1; y++)
                    {
                        for (int x = x0; x < x1; x++)
                        {
                            if (keep is not null && Array.Exists(keep, r => r.Contains(x, y)))
                                continue;
                            long p = (long)y * width + x;
                            // Inside an HDR surface everything is rebuilt, so the result is one consistent frame.
                            // At its edges each pixel follows its own vote, and undecided pixels follow their tile.
                            long i = p * 4;
                            bool rebuild = self && allNeighbours || (votes[p] != 0 ? votes[p] > 0 : self);
                            // Undecided pixels next to an HDR surface that SDR content can't have made are the
                            // surface's: above SDR white, or off SDR levels. Both explanations clip such light pixels
                            // to about 255 (the game's light background where its top edge shares a tile with the
                            // title bar). Page white and SDR colours stay.
                            if (!rebuild && votes[p] == 0 && !exact && !IsSdrWhite(scaled, half[i], half[i + 1], half[i + 2])
                                && (AboveSdrWhite(scaled, half[i], half[i + 1], half[i + 2])
                                    || !(scaled.IsSdrLevel(half[i]) && scaled.IsSdrLevel(half[i + 1]) && scaled.IsSdrLevel(half[i + 2]))))
                                rebuild = true;
                            if (!rebuild)
                                continue;
                            // At 80 nits, pixels at a region's edge that are on SDR levels are the SDR content around it.
                            if (blind && !(self && allNeighbours)
                                && scaled.IsSdrLevel(half[i]) && scaled.IsSdrLevel(half[i + 1]) && scaled.IsSdrLevel(half[i + 2]))
                                continue;

                            // At a surface's edge, page white next to an HDR photo stays white.
                            if (!exact && !(self && allNeighbours) && IsSdrWhite(scaled, half[i], half[i + 1], half[i + 2]))
                            {
                                image[i] = image[i + 1] = image[i + 2] = image[i + 3] = 255;
                                done++;
                                continue;
                            }

                            image[i] = convert.Map(half[i + 2]);
                            image[i + 1] = convert.Map(half[i + 1]);
                            image[i + 2] = convert.Map(half[i]);
                            image[i + 3] = 255;
                            done++;
                        }
                    }
                }

                return done;
            }, done => Interlocked.Add(ref rebuilt, done));
        }

        return rebuilt;
    }

    /// <summary>The highest of the three channels.</summary>
    private static float Highest(ushort r, ushort g, ushort b)
        => Math.Max((float)BitConverter.UInt16BitsToHalf(r), Math.Max((float)BitConverter.UInt16BitsToHalf(g), (float)BitConverter.UInt16BitsToHalf(b)));

    /// <summary>Some channel above SDR white (beyond the 0.05% that page white can be off by).</summary>
    private static bool AboveSdrWhite(ScRgbConverter scaled, ushort r, ushort g, ushort b)
    {
        float high = (float)(scaled.SdrWhiteScale * 1.0005);
        return (float)BitConverter.UInt16BitsToHalf(r) > high || (float)BitConverter.UInt16BitsToHalf(g) > high
            || (float)BitConverter.UInt16BitsToHalf(b) > high;
    }

    /// <summary>Within half a percent of SDR white and not above it (Edge draws page white as 1.000, 0.999, 0.999).</summary>
    private static bool IsSdrWhite(ScRgbConverter scaled, ushort r, ushort g, ushort b)
    {
        float low = (float)(scaled.SdrWhiteScale * 0.995), high = (float)(scaled.SdrWhiteScale * 1.0005);
        static float F(ushort bits) => (float)BitConverter.UInt16BitsToHalf(bits);
        return F(r) is var fr && fr >= low && fr <= high
            && F(g) is var fg && fg >= low && fg <= high
            && F(b) is var fb && fb >= low && fb <= high;
    }

    /// <summary>
    /// Adds to HDR surfaces the touching tiles that couldn't vote (see the class remarks), repeatedly, so a large light
    /// area is reached from any edge. A tile joins when it has pixels above SDR white, or is mostly pixels off SDR
    /// levels (made by the game, not by Windows' SDR composition), and next to no SDR votes.
    /// </summary>
    private static void GrowIntoNearWhite(bool[] hdrTile, int[] near, int[] scaledCount, int[] onLevel, int[] offLevel, int tilesX, int tilesY)
    {
        bool Joins(int t) => scaledCount[t] < MinimumVotes
            && (near[t] >= MinimumVotes || (offLevel[t] >= TileSize * TileSize / 2 && offLevel[t] > 4 * onLevel[t]));

        var queue = new Queue<int>();
        for (int t = 0; t < hdrTile.Length; t++)
            if (hdrTile[t])
                queue.Enqueue(t);

        while (queue.Count > 0)
        {
            int t = queue.Dequeue();
            int tx = t % tilesX, ty = t / tilesX;
            for (int ny = Math.Max(ty - 1, 0); ny <= Math.Min(ty + 1, tilesY - 1); ny++)
            {
                for (int nx = Math.Max(tx - 1, 0); nx <= Math.Min(tx + 1, tilesX - 1); nx++)
                {
                    int n = ny * tilesX + nx;
                    if (hdrTile[n] || !Joins(n))
                        continue;
                    hdrTile[n] = true;
                    queue.Enqueue(n);
                }
            }
        }
    }

    /// <summary>
    /// Which rebuilt tiles hold SDR content drawn inside an HDR surface (a browser page, an app's UI). Those get the
    /// exact conversion. Only regions that really are HDR (Auto HDR games, HDR video and images) get the HDR one.
    /// </summary>
    /// <remarks>
    /// The exact conversion is the default, because it is right for everything SDR and keeps black and white as they
    /// are. A region is HDR only on evidence:
    /// - Most of its informative pixels are not on SDR levels. Pure black and pure white say nothing.
    /// - At least 0.1% of its pixels (and 32 or more) are clearly above SDR white. Auto HDR games put their white
    ///   at the display's peak, and HDR media go past SDR white. SDR pictures a browser has scaled land between
    ///   levels too, but stay at or below white.
    /// Regions are groups of touching tiles without SDR-level majority, so a game or a video is judged as a whole.
    /// Only tiles that are mostly content (or hold bright pixels) join a region, so text next to an HDR photo stays SDR.
    /// </remarks>
    private static bool[] ClassifySdrInside(bool[] hdrTile, int[] onLevel, int[] offLevel, int[] bright, int[] near, int tilesX, int tilesY)
    {
        var sdr = new bool[hdrTile.Length];
        var candidate = new bool[hdrTile.Length];
        for (int t = 0; t < sdr.Length; t++)
        {
            sdr[t] = true;
            // Pixels above SDR white can't be SDR content either, so they weigh against the ones on SDR levels. (In a
            // light tile they can be nearly all of it, and a single darker pixel on a level used to decide the tile.)
            bool sdrLevels = onLevel[t] > 0 && onLevel[t] >= offLevel[t] + near[t];
            // Mostly-background tiles (text on a page, thin borders) never join an HDR region: anti-aliased glyph
            // edges fall between SDR levels, and chains of text tiles would otherwise reach an HDR photo nearby.
            bool dense = onLevel[t] + offLevel[t] >= TileSize * TileSize / 2;
            // Tiles above SDR white join too: clipped to pure white by both explanations, they look like nothing.
            candidate[t] = hdrTile[t] && !sdrLevels && (dense || bright[t] > 0 || near[t] >= MinimumVotes);
        }

        var seen = new bool[hdrTile.Length];
        var group = new List<int>();
        var queue = new Queue<int>();
        for (int start = 0; start < sdr.Length; start++)
        {
            if (!candidate[start] || seen[start])
                continue;

            group.Clear();
            long brightPixels = 0;
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int t = queue.Dequeue();
                group.Add(t);
                brightPixels += bright[t];
                int tx = t % tilesX, ty = t / tilesX;
                for (int ny = Math.Max(ty - 1, 0); ny <= Math.Min(ty + 1, tilesY - 1); ny++)
                {
                    for (int nx = Math.Max(tx - 1, 0); nx <= Math.Min(tx + 1, tilesX - 1); nx++)
                    {
                        int n = ny * tilesX + nx;
                        if (candidate[n] && !seen[n])
                        {
                            seen[n] = true;
                            queue.Enqueue(n);
                        }
                    }
                }
            }

            long pixels = (long)group.Count * TileSize * TileSize;
            if (brightPixels >= 32 && brightPixels * 1000 >= pixels)
                foreach (int t in group)
                    sdr[t] = false;
        }

        return sdr;
    }

    /// <summary>
    /// Gives small patches of "SDR content" that lie entirely inside an HDR region the conversion of that region. In a
    /// game they are chance: about one flat grey in eight lands on an SDR level, and with the exact conversion it would
    /// show as a lighter or darker block. Patches holding page white (exactly SDR white) are real SDR content, such as
    /// a white label on an HDR picture, and stay exact. So does anything that reaches the surface's edge: that is a page
    /// around HDR media, not a patch inside it.
    /// </summary>
    private static void JoinEnclosedPatches(bool[] hdrTile, bool[] sdrInside, int[] pageWhite, int tilesX, int tilesY)
    {
        int region = 0;
        for (int t = 0; t < hdrTile.Length; t++)
            if (hdrTile[t] && !sdrInside[t])
                region++;

        var seen = new bool[hdrTile.Length];
        var patch = new List<int>();
        var queue = new Queue<int>();
        for (int start = 0; start < hdrTile.Length; start++)
        {
            if (!hdrTile[start] || !sdrInside[start] || seen[start])
                continue;

            patch.Clear();
            bool enclosed = true;
            long white = 0;
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int t = queue.Dequeue();
                patch.Add(t);
                white += pageWhite[t];
                int tx = t % tilesX, ty = t / tilesX;
                enclosed &= tx > 0 && ty > 0 && tx < tilesX - 1 && ty < tilesY - 1;
                for (int ny = Math.Max(ty - 1, 0); ny <= Math.Min(ty + 1, tilesY - 1); ny++)
                {
                    for (int nx = Math.Max(tx - 1, 0); nx <= Math.Min(tx + 1, tilesX - 1); nx++)
                    {
                        int n = ny * tilesX + nx;
                        enclosed &= hdrTile[n];
                        if (hdrTile[n] && sdrInside[n] && !seen[n])
                        {
                            seen[n] = true;
                            queue.Enqueue(n);
                        }
                    }
                }
            }

            if (enclosed && patch.Count * 4L <= region && white * 100 < (long)patch.Count * TileSize * TileSize)
                foreach (int t in patch)
                    sdrInside[t] = false;
        }
    }

    private static unsafe int MaxDifference(byte* bgra, long i, byte r, byte g, byte b)
        => Math.Max(Math.Abs(bgra[i + 2] - r), Math.Max(Math.Abs(bgra[i + 1] - g), Math.Abs(bgra[i] - b)));
}
