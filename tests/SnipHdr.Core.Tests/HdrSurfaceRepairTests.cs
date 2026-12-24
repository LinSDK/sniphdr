using SnipHdr.Core;

namespace SnipHdr.Core.Tests;

public class HdrSurfaceRepairTests
{
    private const double Scale = 3.5;
    private static readonly ScRgbConverter Scaled = new(Scale);
    private static readonly ScRgbConverter Unscaled = new(1.0);
    private static readonly ScRgbConverter Output = new(Scale, hdrWhite: 1.5);

    /// <summary>
    /// A 128x96 screen: SDR content everywhere, with an "HDR game" in x 32..95, y 16..79. Windows renders the SDR part
    /// correctly and the game unscaled. Random colours, some game pixels above SDR white.
    /// </summary>
    private static (ushort[] Half, byte[] Windows, Func<int, int, bool> InGame) Scene(int width = 128, int height = 96)
    {
        var random = new Random(7);
        var half = new ushort[width * height * 4];
        var windows = new byte[width * height * 4];
        bool InGame(int x, int y) => x is >= 32 and < 96 && y is >= 16 and < 80;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                ScRgbConverter windowsWay = InGame(x, y) ? Unscaled : Scaled;
                for (int c = 0; c < 3; c++)
                {
                    double linear = InGame(x, y) ? random.NextDouble() * 1.4 : Transfer.ToLinear(random.Next(256) / 255.0, TransferFunction.SrgbPiecewise);
                    half[i + c] = BitConverter.HalfToUInt16Bits((Half)(linear * Scale));
                }

                half[i + 3] = BitConverter.HalfToUInt16Bits((Half)1);
                windows[i] = windowsWay.Map(half[i + 2]);
                windows[i + 1] = windowsWay.Map(half[i + 1]);
                windows[i + 2] = windowsWay.Map(half[i]);
                windows[i + 3] = 255;
            }
        }

        return (half, windows, InGame);
    }

    [Fact]
    public void RebuildsTheGameAndLeavesSdrContentAlone()
    {
        var (half, windows, inGame) = Scene();
        byte[] original = (byte[])windows.Clone();

        int rebuilt = HdrSurfaceRepair.Apply(half, windows, 128, 96, Scaled, Unscaled, Output);

        Assert.Equal(64 * 64, rebuilt);
        for (int y = 0; y < 96; y++)
        {
            for (int x = 0; x < 128; x++)
            {
                int i = (y * 128 + x) * 4;
                if (inGame(x, y))
                    Assert.Equal(Output.Map(half[i]), windows[i + 2]);
                else
                    Assert.Equal(original.AsSpan(i, 4).ToArray(), windows.AsSpan(i, 4).ToArray());
            }
        }
    }

    [Fact]
    public void WithoutAnEightBitFrameEverythingComesFromTheHdrFrame()
    {
        // No 8-bit rendering of the same moment (the character moved in between): the picture is made from the HDR frame
        // alone, so it can't show two moments. The game still gets the HDR conversion and SDR windows the exact one.
        var (half, _, inGame) = Scene();

        byte[] picture = HdrSurfaceRepair.ConvertAlone(half, 128, 96, Scaled, _ => Output, out double? white, out int rebuilt);

        Assert.NotNull(white);
        Assert.InRange(rebuilt, 64 * 64 * 99 / 100, 64 * 64);
        for (int y = 0; y < 96; y++)
        {
            for (int x = 0; x < 128; x++)
            {
                int i = (y * 128 + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    byte got = picture[i + 2 - c];
                    // A game pixel that happens to sit on SDR levels, at the game's edge, may keep the exact conversion.
                    bool onLevels = Scaled.IsSdrLevel(half[i]) && Scaled.IsSdrLevel(half[i + 1]) && Scaled.IsSdrLevel(half[i + 2]);
                    if (inGame(x, y) && !onLevels)
                        Assert.Equal(Output.Map(half[i + c]), got);
                    else if (!inGame(x, y))
                        Assert.Equal(Scaled.Map(half[i + c]), got);
                }
            }
        }
    }

    [Fact]
    public void PureSdrScreenIsUntouched()
    {
        var (half, windows, _) = Scene();
        // Make the whole screen SDR: Windows' rendering is the exact conversion everywhere.
        Scaled.ConvertPixels(half, windows);
        byte[] original = (byte[])windows.Clone();

        Assert.Equal(0, HdrSurfaceRepair.Apply(half, windows, 128, 96, Scaled, Unscaled, Output));
        Assert.Equal(original, windows);
    }

    [Fact]
    public void AtEightyNitsSdrContentIsLeftAlone()
    {
        // Scale 1: SDR content only (on levels, never above white). Windows' rendering is right; nothing changes.
        const int width = 128, height = 96;
        var random = new Random(4);
        var one = new ScRgbConverter(1.0);
        var half = new ushort[width * height * 4];
        var windows = new byte[width * height * 4];
        for (int p = 0; p < width * height; p++)
        {
            for (int c = 0; c < 3; c++)
                half[p * 4 + c] = BitConverter.HalfToUInt16Bits((Half)Transfer.ToLinear(random.Next(256) / 255.0, TransferFunction.SrgbPiecewise));
            half[p * 4 + 3] = BitConverter.HalfToUInt16Bits((Half)1);
        }

        one.ConvertPixels(half, windows);
        byte[] original = (byte[])windows.Clone();
        Assert.Equal(0, HdrSurfaceRepair.Apply(half, windows, width, height, one, one, new ScRgbConverter(1.0, hdrWhite: 5.25)));
        Assert.Equal(original, windows);
    }

    [Fact]
    public void AtEightyNitsAnAutoHdrGameIsStillRebuilt()
    {
        // Scale 1 with a 420-nit display: Auto HDR expands the game to 5.25x SDR white. Windows' 8-bit rendering
        // shows that expansion (too bright); SnipHDR must undo it, and leave the SDR windows around it alone.
        const int width = 128, height = 96;
        const double peak = 12.6; // Auto HDR's white, measured from the frame (Windows may report another peak)
        var random = new Random(8);
        var one = new ScRgbConverter(1.0);
        var half = new ushort[width * height * 4];
        var windows = new byte[width * height * 4];
        var truth = new byte[width * height * 3];
        bool InGame(int x, int y) => x is >= 32 and < 96 && y is >= 16 and < 80;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int p = y * width + x, i = p * 4;
                for (int c = 0; c < 3; c++)
                {
                    truth[p * 3 + c] = (byte)random.Next(256);
                    double sdr = Transfer.ToLinear(truth[p * 3 + c] / 255.0, TransferFunction.SrgbPiecewise);
                    double linear = InGame(x, y) ? ScRgbConverter.ApplyAutoHdr(sdr, peak, 1.0) : sdr; // Auto HDR
                    half[i + c] = BitConverter.HalfToUInt16Bits((Half)linear);
                }

                half[i + 3] = BitConverter.HalfToUInt16Bits((Half)1);
            }
        }

        // The game's UI is white: make sure some of it is there to measure.
        for (int x = 40; x < 90; x++)
            for (int c = 0; c < 3; c++)
                half[(20 * width + x) * 4 + c] = BitConverter.HalfToUInt16Bits((Half)peak);

        one.ConvertPixels(half, windows);
        HdrSurfaceRepair.Apply(half, windows, width, height, one, one, white => new ScRgbConverter(1.0, hdrWhite: white), out double? measured);
        Assert.NotNull(measured);
        Assert.InRange(measured!.Value, peak * 0.97, peak * 1.03);

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int p = y * width + x, i = p * 4;
                if (InGame(x, y) && x is >= 48 and < 80 && y is >= 32 and < 64) // the game's interior: Auto HDR undone
                    Assert.InRange(windows[i + 2] - truth[p * 3], -2, 2);
                else if (!InGame(x, y))                                         // SDR windows: untouched
                    Assert.Equal(truth[p * 3], windows[i + 2]);
            }
        }
    }

    [Fact]
    public void OddSizesWork()
    {
        var (half, windows, _) = Scene(101, 83);
        Assert.True(HdrSurfaceRepair.Apply(half, windows, 101, 83, Scaled, Unscaled, Output) > 0);
    }

    [Fact]
    public void AllBrightTilesInAGameAreRebuiltToo()
    {
        // The game from Scene(), with a 32x32 patch entirely above SDR white (a white dress under Auto HDR). Both
        // explanations give 255 there, so only brightness shows it is HDR; it must be rebuilt like the rest.
        var (half, windows, _) = Scene();
        var white = new ScRgbConverter(Scale, hdrWhite: 2.8);
        for (int y = 32; y < 64; y++)
        {
            for (int x = 48; x < 80; x++)
            {
                int i = (y * 128 + x) * 4;
                for (int c = 0; c < 3; c++)
                    half[i + c] = BitConverter.HalfToUInt16Bits((Half)(Scale * (1.3 + 0.01 * c)));
                windows[i] = windows[i + 1] = windows[i + 2] = 255; // Windows: clipped
            }
        }

        HdrSurfaceRepair.Apply(half, windows, 128, 96, Scaled, Unscaled, _ => white, out _);

        int i0 = (48 * 128 + 64) * 4;
        Assert.Equal(white.Map(half[i0]), windows[i0 + 2]);
        Assert.True(windows[i0 + 2] < 255);
    }

    [Fact]
    public void LightAreasInAGameAreRebuiltAlikeNotInBlocks()
    {
        // The game from Scene(), with a 48x48 light background (Auto HDR's light grey UI): tiles just above SDR white
        // (1.04x) and tiles just below it, off SDR levels (0.993x). Windows clips all of it to 255, and neither tile
        // can vote: before, some were rebuilt and some stayed 255, a visible patchwork. All must be rebuilt.
        var (half, windows, _) = Scene();
        var white = new ScRgbConverter(Scale, hdrWhite: 1.32);
        for (int y = 32; y < 80; y++)
        {
            for (int x = 48; x < 96; x++)
            {
                int i = (y * 128 + x) * 4;
                double level = ((x / 16) + (y / 16)) % 2 == 0 ? 1.04 : 0.993;
                for (int c = 0; c < 3; c++)
                    half[i + c] = BitConverter.HalfToUInt16Bits((Half)(Scale * (level + 0.001 * c)));
                windows[i] = windows[i + 1] = windows[i + 2] = 255;
            }
        }

        HdrSurfaceRepair.Apply(half, windows, 128, 96, Scaled, Unscaled, _ => white, out _);

        for (int y = 32; y < 80; y++)
        {
            for (int x = 48; x < 96; x++)
            {
                int i = (y * 128 + x) * 4;
                Assert.Equal(white.Map(half[i]), windows[i + 2]);
            }
        }
    }

    /// <summary>Paints part of the game from Scene() one colour (multiples of SDR white), as Windows renders a game: unscaled.</summary>
    private static void PaintGame(ushort[] half, byte[] windows, int x0, int y0, int x1, int y1, double r, double g, double b)
    {
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int i = (y * 128 + x) * 4;
                half[i] = BitConverter.HalfToUInt16Bits((Half)(r * Scale));
                half[i + 1] = BitConverter.HalfToUInt16Bits((Half)(g * Scale));
                half[i + 2] = BitConverter.HalfToUInt16Bits((Half)(b * Scale));
                windows[i] = Unscaled.Map(half[i + 2]);
                windows[i + 1] = Unscaled.Map(half[i + 1]);
                windows[i + 2] = Unscaled.Map(half[i]);
            }
        }
    }

    private static void AssertConverted(ushort[] half, byte[] windows, int x0, int y0, int x1, int y1, ScRgbConverter expected)
    {
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int i = (y * 128 + x) * 4;
                Assert.Equal((x, y, expected.Map(half[i]), expected.Map(half[i + 1]), expected.Map(half[i + 2])),
                    (x, y, windows[i + 2], windows[i + 1], windows[i]));
            }
        }
    }

    [Theory] // both measured in Umamusume: white 16-pixel squares in its light menus
    [InlineData(false)] // light grey above white, where one darker pixel happens to sit on an SDR level
    [InlineData(true)]  // lavender with a dashed line: only blue is above white, and brightness overall just below
    public void LightTilesInAGameDontBecomeWhiteSquares(bool lavender)
    {
        // Anywhere in the game, its edge included. The exact conversion would clip these tiles to pure white.
        var (half, windows, _) = Scene();
        var white = new ScRgbConverter(Scale, hdrWhite: 1.29);
        double onLevel = Transfer.ToLinear(246 / 255.0, TransferFunction.SrgbPiecewise);
        foreach ((int x, int y) in new[] { (32, 16), (64, 32), (80, 64) })
        {
            if (lavender)
            {
                PaintGame(half, windows, x, y, x + 16, y + 16, 0.9967, 0.9975, 1.06);
                PaintGame(half, windows, x, y + 6, x + 16, y + 10, 0.7109, 0.7204, 0.7122);
            }
            else
            {
                PaintGame(half, windows, x, y, x + 16, y + 16, 1.1069, 1.1069, 1.1069);
                PaintGame(half, windows, x + 5, y + 9, x + 6, y + 10, onLevel, onLevel, onLevel);
            }
        }

        HdrSurfaceRepair.Apply(half, windows, 128, 96, Scaled, Unscaled, _ => white, out _);

        AssertConverted(half, windows, 32, 16, 96, 80, white);
        Assert.True(windows[(20 * 128 + 34) * 4 + 2] < 250, "the light tile must not be clipped to white");
    }

    [Fact]
    public void AFlatGreyOnAnSdrLevelInsideAGameIsRebuiltWithTheGame()
    {
        // About one flat grey in eight lands on an SDR level by chance. Alone, such a tile looks like SDR content.
        var (half, windows, _) = Scene();
        double grey = Transfer.ToLinear(186 / 255.0, TransferFunction.SrgbPiecewise);
        PaintGame(half, windows, 48, 32, 64, 64, grey, grey, grey);

        HdrSurfaceRepair.Apply(half, windows, 128, 96, Scaled, Unscaled, Output);

        AssertConverted(half, windows, 32, 16, 96, 80, Output);
    }

    [Fact]
    public void AWhiteLabelOnAnHdrPictureStaysWhite()
    {
        // The other way round: a browser's white label (exactly SDR white) in the middle of an HDR picture is SDR content.
        var (half, windows, _) = Scene();
        PaintGame(half, windows, 48, 32, 64, 48, 1, 1, 1);

        HdrSurfaceRepair.Apply(half, windows, 128, 96, Scaled, Unscaled, Output);

        AssertConverted(half, windows, 48, 32, 64, 48, Scaled);
        Assert.Equal(255, windows[(40 * 128 + 56) * 4 + 2]);
    }

    [Fact]
    public void LightGameRowsSharingATileWithATitleBarAreRebuilt()
    {
        // The game's top edge falls inside a tile (y 20, tiles start at 16): rows 16..19 are a title bar (SDR, drawn
        // right by Windows), rows 20..31 the game's light background, which Windows clips to 255 and which can't vote.
        // That tile isn't HDR (the title bar outvotes the game), but the game rows in it must still be rebuilt.
        var (half, windows, _) = Scene();
        var white = new ScRgbConverter(Scale, hdrWhite: 1.32);
        var random = new Random(3);
        for (int y = 16; y < 32; y++)
        {
            for (int x = 32; x < 96; x++)
            {
                int i = (y * 128 + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    double linear = y < 20
                        ? Transfer.ToLinear(random.Next(256) / 255.0, TransferFunction.SrgbPiecewise)
                        : (x % 2 == 0 ? 1.04 : 0.993) + 0.001 * c;
                    half[i + c] = BitConverter.HalfToUInt16Bits((Half)(linear * Scale));
                }

                ScRgbConverter windowsWay = y < 20 ? Scaled : Unscaled;
                windows[i] = windowsWay.Map(half[i + 2]);
                windows[i + 1] = windowsWay.Map(half[i + 1]);
                windows[i + 2] = windowsWay.Map(half[i]);
            }
        }

        byte[] original = (byte[])windows.Clone();
        HdrSurfaceRepair.Apply(half, windows, 128, 96, Scaled, Unscaled, _ => white, out _);

        for (int x = 32; x < 96; x++)
        {
            int title = (17 * 128 + x) * 4, game = (21 * 128 + x) * 4;
            Assert.Equal(original[title + 2], windows[title + 2]); // title bar untouched
            Assert.Equal(white.Map(half[game]), windows[game + 2]); // game row rebuilt, not left at 255
        }
    }

    [Fact]
    public void WindowFramesAreNeverRebuilt()
    {
        // The rebuilt game from RebuildsTheGameAndLeavesSdrContentAlone, with a "title bar" strip marked over its top rows.
        var (half, windows, inGame) = Scene();
        byte[] original = (byte[])windows.Clone();
        var titleBar = new PixelRect(32, 16, 96, 24);

        HdrSurfaceRepair.Apply(half, windows, 128, 96, Scaled, Unscaled, _ => Output, out _, [titleBar]);

        for (int y = 16; y < 24; y++)
            for (int x = 32; x < 96; x++)
                Assert.Equal(original.AsSpan((y * 128 + x) * 4, 4).ToArray(), windows.AsSpan((y * 128 + x) * 4, 4).ToArray());
        Assert.Equal(Output.Map(half[(40 * 128 + 60) * 4]), windows[(40 * 128 + 60) * 4 + 2]); // the game below: rebuilt
    }

    [Fact]
    public void UndoAutoHdrInvertsTheModel()
    {
        foreach (double s in new[] { 1.0, 1.5, 2.5, 3.5, 5.0 })
            foreach (double white in new[] { 1.5, 3.7, 5.25, 12.6 })
                foreach (double sdr in new[] { 0.0, 0.001, 0.01, 0.1, 0.3, 0.5, 0.8, 0.99 })
                    Assert.Equal(sdr, ScRgbConverter.UndoAutoHdr(ScRgbConverter.ApplyAutoHdr(sdr, white, s), white, s), 6);

        Assert.Equal(1.0, ScRgbConverter.UndoAutoHdr(20.0, 5.25));   // at or above white: white
        Assert.Equal(0.7, ScRgbConverter.UndoAutoHdr(0.7, 1.0));     // no headroom: unchanged
        Assert.Equal(5.25, ScRgbConverter.ApplyAutoHdr(1.0, 5.25), 9); // SDR white lands on the white level

        // Measured shadow lift (median of Genshin UI against HDR off): about 2.2-3x at 80 nits with white at
        // 5.3-12.6x, and about 1x at 280 nits with white at 1.5x.
        Assert.InRange(ScRgbConverter.ApplyAutoHdr(0.02, 12.6, 1.0) / 0.02, 2.6, 3.2);
        Assert.InRange(ScRgbConverter.ApplyAutoHdr(0.02, 5.28, 1.0) / 0.02, 2.0, 2.6);
        Assert.InRange(ScRgbConverter.ApplyAutoHdr(0.02, 1.51, 3.5) / 0.02, 1.0, 1.25);

        // No headroom gives the exact converter.
        var exact = new ScRgbConverter(Scale);
        var noHeadroom = new ScRgbConverter(Scale, hdrWhite: 1.0);
        for (int bits = 0; bits <= ushort.MaxValue; bits += 7)
            Assert.Equal(exact.Map((ushort)bits), noHeadroom.Map((ushort)bits));
    }

    [Fact]
    public void SdrContentInsideAnHdrSurfaceStaysExact()
    {
        // A "browser": an HDR surface (Windows renders it unscaled) whose page is SDR, drawn on exact SDR levels,
        // with an "HDR video" (values up to 3x SDR white) in the middle. Ordinary SDR windows around it.
        const int width = 160, height = 128;
        var random = new Random(3);
        var half = new ushort[width * height * 4];
        var windows = new byte[width * height * 4];
        var level = new byte[width * height * 3];
        bool InBrowser(int x, int y) => x is >= 16 and < 144 && y is >= 16 and < 112;
        bool InVideo(int x, int y) => x is >= 64 and < 112 && y is >= 48 and < 80;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int p = y * width + x, i = p * 4;
                for (int c = 0; c < 3; c++)
                {
                    level[p * 3 + c] = (byte)random.Next(256);
                    double linear = InVideo(x, y) ? random.NextDouble() * 3 : Transfer.ToLinear(level[p * 3 + c] / 255.0, TransferFunction.SrgbPiecewise);
                    half[i + c] = BitConverter.HalfToUInt16Bits((Half)(linear * Scale));
                }

                half[i + 3] = BitConverter.HalfToUInt16Bits((Half)1);
                ScRgbConverter windowsWay = InBrowser(x, y) ? Unscaled : Scaled;
                windows[i] = windowsWay.Map(half[i + 2]);
                windows[i + 1] = windowsWay.Map(half[i + 1]);
                windows[i + 2] = windowsWay.Map(half[i]);
                windows[i + 3] = 255;
            }
        }

        HdrSurfaceRepair.Apply(half, windows, width, height, Scaled, Unscaled, Output);

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int p = y * width + x, i = p * 4;
                if (InVideo(x, y))
                    Assert.Equal(Output.Map(half[i]), windows[i + 2]); // HDR media: the HDR conversion
                else
                    Assert.Equal(level[p * 3], windows[i + 2]);        // SDR page and SDR windows: exact
            }
        }
    }
    [Fact]
    public void WhitePageWithScaledPhotosStaysExact()
    {
        // A browser drawing a page as an HDR surface: white background, photos the browser has scaled (values between
        // SDR levels, never above white) and a few slight overshoots from scaling. Nothing here is HDR.
        const int width = 160, height = 128;
        var random = new Random(5);
        var half = new ushort[width * height * 4];
        var windows = new byte[width * height * 4];
        bool InPhoto(int x, int y) => (x is >= 20 and < 70 || x is >= 90 and < 140) && y is >= 30 and < 100;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    double linear = !InPhoto(x, y) ? 1.0 : random.Next(50) == 0 ? 1.02 : random.NextDouble();
                    half[i + c] = BitConverter.HalfToUInt16Bits((Half)(linear * Scale));
                }

                half[i + 3] = BitConverter.HalfToUInt16Bits((Half)1);
                windows[i] = Unscaled.Map(half[i + 2]);
                windows[i + 1] = Unscaled.Map(half[i + 1]);
                windows[i + 2] = Unscaled.Map(half[i]);
                windows[i + 3] = 255;
            }
        }

        HdrSurfaceRepair.Apply(half, windows, width, height, Scaled, Unscaled, Output);

        for (int p = 0; p < width * height; p++)
            for (int c = 0; c < 3; c++)
                Assert.Equal(Scaled.Map(half[p * 4 + c]), windows[p * 4 + 2 - c]);
    }
    [Fact]
    public void TextNextToAnHdrPhotoStaysExact()
    {
        // A page drawn as an HDR surface: white background, an HDR photo (up to 3x SDR white), and lines of "text"
        // right above it: sparse dark pixels with anti-aliased edges between SDR levels, touching the photo.
        const int width = 192, height = 160;
        var random = new Random(9);
        var half = new ushort[width * height * 4];
        var windows = new byte[width * height * 4];
        bool InPhoto(int x, int y) => x is >= 32 and < 160 && y is >= 80 and < 144;
        bool InText(int x, int y) => x is >= 32 and < 160 && y is >= 16 and < 80 && y % 8 < 5 && random.Next(4) == 0;
        var text = new bool[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int p = y * width + x, i = p * 4;
                text[p] = InText(x, y);
                double grey = random.NextDouble() * 0.9; // anti-aliased: anywhere between levels, below white
                for (int c = 0; c < 3; c++)
                {
                    double linear = InPhoto(x, y) ? random.NextDouble() * 3 : text[p] ? grey : 1.0;
                    half[i + c] = BitConverter.HalfToUInt16Bits((Half)(linear * Scale));
                }

                half[i + 3] = BitConverter.HalfToUInt16Bits((Half)1);
                windows[i] = Unscaled.Map(half[i + 2]);
                windows[i + 1] = Unscaled.Map(half[i + 1]);
                windows[i + 2] = Unscaled.Map(half[i]);
                windows[i + 3] = 255;
            }
        }

        HdrSurfaceRepair.Apply(half, windows, width, height, Scaled, Unscaled, Output);

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int p = y * width + x, i = p * 4;
                if (InPhoto(x, y))
                    Assert.Equal(Output.Map(half[i]), windows[i + 2]);
                else if (y < 72) // text and white page, away from the photo's edge row of tiles
                    Assert.Equal(Scaled.Map(half[i]), windows[i + 2]);
            }
        }
    }

    [Fact]
    public void ClearTypeFringesAreNotHdr()
    {
        // Dense ClearType text on a white page drawn as an HDR surface: coloured fringes overshoot white in one
        // channel (measured in Edge: 1.09, 0.58, 0.26 x SDR white). Far from any HDR content, all of it stays exact.
        const int width = 192, height = 96;
        var random = new Random(11);
        var half = new ushort[width * height * 4];
        var windows = new byte[width * height * 4];
        for (int p = 0; p < width * height; p++)
        {
            int x = p % width, y = p / width;
            bool glyph = y % 12 < 8 && random.Next(3) == 0;
            double[] rgb = !glyph ? [1, 1, 1]
                : random.Next(4) switch { 0 => [1.09, 0.58, 0.26], 1 => [0.26, 0.58, 1.07], _ => [random.NextDouble() * 0.6, random.NextDouble() * 0.6, random.NextDouble() * 0.6] };
            int i = p * 4;
            for (int c = 0; c < 3; c++)
                half[i + c] = BitConverter.HalfToUInt16Bits((Half)(rgb[c] * Scale));
            half[i + 3] = BitConverter.HalfToUInt16Bits((Half)1);
            windows[i] = Unscaled.Map(half[i + 2]);
            windows[i + 1] = Unscaled.Map(half[i + 1]);
            windows[i + 2] = Unscaled.Map(half[i]);
            windows[i + 3] = 255;
        }

        HdrSurfaceRepair.Apply(half, windows, width, height, Scaled, Unscaled, Output);

        for (int p = 0; p < width * height; p++)
            for (int c = 0; c < 3; c++)
                Assert.Equal(Scaled.Map(half[p * 4 + c]), windows[p * 4 + 2 - c]);
    }
}
