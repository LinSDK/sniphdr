using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SnipHdr.Lab;

/// <summary>
/// An opaque, borderless window showing known 8-bit colors, so captures can be checked against exact
/// expected values with no app color management or translucency in the way.
/// </summary>
/// <remarks>
/// Layout (1024x768): four 64-pixel bands with 256 steps of gray, red, green and blue, then a
/// 64x64 grid of seeded random colors in 16x8 cells.
/// </remarks>
internal sealed class TestPattern : IDisposable
{
    public const int Width = 1024;
    public const int Height = 768;

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _shown = new();
    private Form? _form;

    public TestPattern(int left, int top)
    {
        Left = left;
        Top = top;
        Pixels = BuildBgra();
        _thread = new Thread(Run) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        if (!_shown.Wait(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("The test pattern window did not appear.");
    }

    public int Left { get; }
    public int Top { get; }

    /// <summary>The expected pattern, BGRA, Width x Height.</summary>
    public byte[] Pixels { get; }

    public void Dispose()
    {
        _form?.BeginInvoke(() => _form.Close());
        _thread.Join(TimeSpan.FromSeconds(5));
        _shown.Dispose();
    }

    private void Run()
    {
        using var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        for (int y = 0; y < Height; y++)
            Marshal.Copy(Pixels, y * Width * 4, data.Scan0 + y * data.Stride, Width * 4);
        bitmap.UnlockBits(data);

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        _form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            AutoScaleMode = AutoScaleMode.None,
            ShowInTaskbar = false,
            TopMost = true,
            Bounds = new Rectangle(Left, Top, Width, Height),
        };
        // Copy pixels 1:1 in pixel units so the bitmap's DPI can't trigger scaling or smoothing.
        _form.Paint += (_, e) =>
        {
            e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            var area = new Rectangle(0, 0, Width, Height);
            e.Graphics.DrawImage(bitmap, area, area, GraphicsUnit.Pixel);
        };
        _form.Shown += (_, _) => _shown.Set();
        Application.Run(_form);
    }

    internal static byte[] BuildBgra()
    {
        var pixels = new byte[Width * Height * 4];
        void Set(int x, int y, int r, int g, int b)
        {
            int i = (y * Width + x) * 4;
            pixels[i] = (byte)b;
            pixels[i + 1] = (byte)g;
            pixels[i + 2] = (byte)r;
            pixels[i + 3] = 255;
        }

        for (int y = 0; y < 256; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int level = x / 4;
                switch (y / 64)
                {
                    case 0: Set(x, y, level, level, level); break;
                    case 1: Set(x, y, level, 0, 0); break;
                    case 2: Set(x, y, 0, level, 0); break;
                    default: Set(x, y, 0, 0, level); break;
                }
            }
        }

        var random = new Random(1234);
        for (int cell = 0; cell < 64 * 64; cell++)
        {
            int r = random.Next(256), g = random.Next(256), b = random.Next(256);
            int cx = cell % 64 * 16, cy = 256 + cell / 64 * 8;
            for (int y = cy; y < cy + 8; y++)
                for (int x = cx; x < cx + 16; x++)
                    Set(x, y, r, g, b);
        }

        return pixels;
    }
}
