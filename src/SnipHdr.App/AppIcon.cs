using System.Runtime.InteropServices;
using Microsoft.Win32;
using SnipHdr.Core;

namespace SnipHdr.App;

/// <summary>
/// SnipHDR's icon, drawn in code: the four corners of a snip selection around a dot of light.
/// The tray version is a plain glyph that follows the taskbar theme; the notification logo sits on a blue tile.
/// </summary>
/// <summary>What the tray icon shows.</summary>
internal enum TrayState
{
    /// <summary>Switched off, or no display has HDR on: Windows handles every shortcut.</summary>
    Off,
    /// <summary>Fixing HDR screenshots.</summary>
    Fixing,
    /// <summary>Fixing HDR screenshots and saving HDR files too.</summary>
    SavingHdr,
}

internal static class AppIcon
{
    /// <summary>
    /// Tray icon for the given size and state. Off is the plain glyph (black on a light taskbar, white on a dark one,
    /// where black would vanish); fixing HDR screenshots is red; also saving HDR files is green.
    /// </summary>
    public static IntPtr CreateTrayIcon(int size, TrayState state)
    {
        bool lightTaskbar = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 0) is int light && light != 0;
        byte shade = lightTaskbar ? (byte)0 : (byte)255;
        (byte, byte, byte) ink = state switch
        {
            TrayState.Fixing => (0xE8, 0x11, 0x23),      // red
            TrayState.SavingHdr => (0x16, 0xC6, 0x0C),   // green
            _ => (shade, shade, shade),
        };
        byte[] pixels = Draw(size, ink, null);
        return ToIcon(size, pixels);
    }

    /// <summary>Writes the notification logo (a PNG) and returns its path.</summary>
    public static string WriteLogo()
    {
        const int size = 96;
        string path = Path.Combine(AppSettings.Folder, "logo.png");
        Directory.CreateDirectory(AppSettings.Folder);
        byte[] pixels = Draw(size, (255, 255, 255), (0x00, 0x67, 0xC0));
        for (int i = 0; i < pixels.Length; i += 4) // PNG wants straight alpha
        {
            int alpha = pixels[i + 3];
            for (int c = 0; c < 3 && alpha is > 0 and < 255; c++)
                pixels[i + c] = (byte)Math.Min(255, pixels[i + c] * 255 / alpha);
        }

        PngEncoder.WriteBgra(path, size, size, pixels);
        return path;
    }

    /// <summary>
    /// Writes the app icon (the notification logo: white glyph on the blue tile) as a .ico with 16 to 256 px images,
    /// for the exe and the installer. Run once with --write-icon; the result is kept in the repo.
    /// </summary>
    public static void WriteIco(string path)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];
        var images = new List<byte[]>();
        foreach (int size in sizes)
        {
            byte[] pixels = Draw(size, (255, 255, 255), (0x00, 0x67, 0xC0));
            for (int i = 0; i < pixels.Length; i += 4) // PNG wants straight alpha
            {
                int alpha = pixels[i + 3];
                for (int c = 0; c < 3 && alpha is > 0 and < 255; c++)
                    pixels[i + c] = (byte)Math.Min(255, pixels[i + c] * 255 / alpha);
            }

            images.Add(PngEncoder.EncodeBgra(size, size, pixels));
        }

        using var file = new BinaryWriter(File.Create(path));
        file.Write((short)0); file.Write((short)1); file.Write((short)sizes.Length); // ICONDIR
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++) // ICONDIRENTRY, PNG-compressed images (Windows Vista and later)
        {
            file.Write((byte)(sizes[i] % 256)); file.Write((byte)(sizes[i] % 256)); file.Write((byte)0); file.Write((byte)0);
            file.Write((short)1); file.Write((short)32); file.Write(images[i].Length); file.Write(offset);
            offset += images[i].Length;
        }

        foreach (byte[] image in images)
            file.Write(image);
    }

    /// <summary>Premultiplied BGRA, 4x4 supersampled.</summary>
    private static byte[] Draw(int size, (byte R, byte G, byte B) ink, (byte R, byte G, byte B)? tile)
    {
        var pixels = new byte[size * size * 4];
        const int samples = 4;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int glyph = 0, background = 0;
                for (int sy = 0; sy < samples; sy++)
                {
                    for (int sx = 0; sx < samples; sx++)
                    {
                        float u = (x + (sx + 0.5f) / samples) / size, v = (y + (sy + 0.5f) / samples) / size;
                        bool inGlyph = tile is null ? Glyph(u, v) : Glyph(0.5f + (u - 0.5f) / 0.72f, 0.5f + (v - 0.5f) / 0.72f);
                        if (inGlyph)
                            glyph++;
                        else if (tile is not null && Tile(u, v))
                            background++;
                    }
                }

                float g = glyph / (float)(samples * samples), b = background / (float)(samples * samples);
                (byte R, byte G, byte B) back = tile ?? (0, 0, 0);
                float alpha = g + b;
                int o = (y * size + x) * 4;
                pixels[o] = (byte)MathF.Round(ink.B * g + back.B * b);
                pixels[o + 1] = (byte)MathF.Round(ink.G * g + back.G * b);
                pixels[o + 2] = (byte)MathF.Round(ink.R * g + back.R * b);
                pixels[o + 3] = (byte)MathF.Round(255 * Math.Min(alpha, 1));
            }
        }

        return pixels;
    }

    private static bool Glyph(float u, float v)
    {
        const float lo = 0.1f, hi = 0.9f, stroke = 0.1f, arm = 0.3f;
        if (u < lo || u > hi || v < lo || v > hi)
            return false;
        bool nearX = u < lo + arm || u > hi - arm, nearY = v < lo + arm || v > hi - arm;
        bool onVertical = (u < lo + stroke || u > hi - stroke) && nearY;
        bool onHorizontal = (v < lo + stroke || v > hi - stroke) && nearX;
        float du = u - 0.5f, dv = v - 0.5f;
        return onVertical || onHorizontal || du * du + dv * dv < 0.16f * 0.16f;
    }

    private static bool Tile(float u, float v)
    {
        const float radius = 0.2f;
        float cu = Math.Clamp(u, radius, 1 - radius), cv = Math.Clamp(v, radius, 1 - radius);
        return (u - cu) * (u - cu) + (v - cv) * (v - cv) <= radius * radius;
    }

    private static IntPtr ToIcon(int size, byte[] pixels)
    {
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32,
        };
        IntPtr color = CreateDIBSection(IntPtr.Zero, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        Marshal.Copy(pixels, 0, bits, pixels.Length);
        IntPtr mask = CreateBitmap(size, size, 1, 1, IntPtr.Zero);
        var info = new ICONINFO { fIcon = true, hbmColor = color, hbmMask = mask };
        IntPtr icon = CreateIconIndirect(ref info);
        DeleteObject(color);
        DeleteObject(mask);
        return icon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitCount, IntPtr bits);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO info);
}
