using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SnipHdr.Lab;

/// <summary>
/// Takes a screenshot the stock Windows way (Win+PrtScn) as a baseline, reads it back, then removes the file and
/// puts Explorer's ScreenshotIndex back, leaving the Screenshots folder as it was. SnipHDR must not be running.
/// </summary>
internal static class StockScreenshot
{
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer";

    /// <summary>
    /// Snips the whole screen with Snipping Tool's own overlay (rectangle drag corner to corner) and returns its
    /// auto-saved PNG, then deletes the file. Null if Snipping Tool's overlay or file doesn't appear.
    /// </summary>
    public static (byte[] Pixels, int Width, int Height)? SnippingTool(int screenWidth, int screenHeight)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        var before = new HashSet<string>(Directory.GetFiles(folder), StringComparer.OrdinalIgnoreCase);
        bool launched = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-screenclip:?source=HotKey"),
            new Windows.System.LauncherOptions { TargetApplicationPackageFamilyName = "Microsoft.ScreenSketch_8wekyb3d8bbwe" }).AsTask().GetAwaiter().GetResult();
        if (!launched || !WaitForeground(["ScreenClippingHost", "SnippingTool"], 6000))
            return null;
        Thread.Sleep(1200);
        if (!WaitForeground(["ScreenClippingHost", "SnippingTool"], 100))
            return null;

        Move(0, 0);
        mouse_event(0x2, 0, 0, 0, IntPtr.Zero);
        for (int i = 1; i <= 20; i++)
        {
            Move(screenWidth * i / 20, screenHeight * i / 20);
            Thread.Sleep(20);
        }

        mouse_event(0x4, 0, 0, 0, IntPtr.Zero);

        string? file = null;
        for (int i = 0; i < 100 && file is null; i++)
        {
            Thread.Sleep(100);
            file = Directory.GetFiles(folder).FirstOrDefault(f => !before.Contains(f));
        }

        if (file is null)
            return null;
        (byte[] Pixels, int Width, int Height)? result = null;
        for (int attempt = 0; attempt < 20 && result is null; attempt++)
        {
            try
            {
                result = ReadAny(file);
            }
            catch (Exception e) when (e is IOException or ArgumentException or ExternalException)
            {
                Thread.Sleep(150);
            }
        }

        File.Delete(file);
        return result;

        void Move(int x, int y) => mouse_event(0x8001, (uint)(x * 65535 / (screenWidth - 1)), (uint)(y * 65535 / (screenHeight - 1)), 0, IntPtr.Zero);
    }

    private static bool WaitForeground(string[] names, int ms)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            try
            {
                if (names.Contains(System.Diagnostics.Process.GetProcessById((int)pid).ProcessName))
                    return true;
            }
            catch (ArgumentException)
            {
            }

            Thread.Sleep(50);
        }
        while (clock.ElapsedMilliseconds < ms);
        return false;
    }

    private static (byte[] Pixels, int Width, int Height) ReadAny(string file)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(file));
        using var bitmap = new Bitmap(stream);
        return (Read(bitmap), bitmap.Width, bitmap.Height);
    }

    /// <summary>Runs "SnipHDR.exe --screenshot" (all screens to Pictures\Screenshots) and reads back its file, then removes it.</summary>
    public static byte[]? SnipHdr(string exe, int width, int height)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        var before = new HashSet<string>(Directory.GetFiles(folder), StringComparer.OrdinalIgnoreCase);
        using RegistryKey explorer = Registry.CurrentUser.CreateSubKey(ExplorerKey);
        object? index = explorer.GetValue("ScreenshotIndex");
        using (var process = System.Diagnostics.Process.Start(exe, "--screenshot"))
            process.WaitForExit(15000);
        string? file = Directory.GetFiles(folder).FirstOrDefault(f => !before.Contains(f));
        if (file is null)
            return null;
        byte[] pixels = Read(file, width, height);
        File.Delete(file);
        if (index is int value)
            explorer.SetValue("ScreenshotIndex", value, RegistryValueKind.DWord);
        return pixels;
    }

    public static byte[]? Take(int width, int height)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        var before = new HashSet<string>(Directory.Exists(folder) ? Directory.GetFiles(folder) : [], StringComparer.OrdinalIgnoreCase);
        using RegistryKey explorer = Registry.CurrentUser.CreateSubKey(ExplorerKey);
        object? index = explorer.GetValue("ScreenshotIndex");

        keybd_event(0x5B, 0, 1, IntPtr.Zero);     // Win (extended)
        keybd_event(0x2C, 0, 0, IntPtr.Zero);     // PrtScn
        keybd_event(0x2C, 0, 2, IntPtr.Zero);
        keybd_event(0x5B, 0, 3, IntPtr.Zero);

        string? file = null;
        for (int i = 0; i < 100 && file is null; i++)
        {
            Thread.Sleep(100);
            file = Directory.Exists(folder) ? Directory.GetFiles(folder).FirstOrDefault(f => !before.Contains(f)) : null;
        }

        if (file is null)
            return null;

        byte[]? pixels = null;
        for (int attempt = 0; attempt < 20 && pixels is null; attempt++)
        {
            try
            {
                pixels = Read(file, width, height);
            }
            catch (Exception e) when (e is IOException or ArgumentException or ExternalException)
            {
                Thread.Sleep(150); // still being written
            }
        }

        File.Delete(file);
        if (index is int value)
            explorer.SetValue("ScreenshotIndex", value, RegistryValueKind.DWord);
        return pixels;
    }

    private static byte[] Read(string file, int width, int height)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(file));
        using var bitmap = new Bitmap(stream);
        if (bitmap.Width != width || bitmap.Height != height)
            throw new InvalidDataException($"Win+PrtScn gave {bitmap.Width}x{bitmap.Height}, expected {width}x{height}.");
        return Read(bitmap);
    }

    private static byte[] Read(Bitmap bitmap)
    {
        int width = bitmap.Width, height = bitmap.Height;
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width * 4, width * 4);
        bitmap.UnlockBits(data);
        return pixels;
    }

    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, int data, IntPtr extra);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
}
