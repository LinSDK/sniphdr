using System.Diagnostics;
using System.Runtime.InteropServices;
using SnipHdr.Core;

namespace SnipHdr.App.Output;

/// <summary>
/// The brief dimming Windows shows after Win+PrtScn, so you can tell the screenshot was taken. Click-through and
/// never activated; skipped when Windows' animation effects are off.
/// </summary>
internal static class ScreenFlash
{
    private const string ClassName = "SnipHDR.Flash";
    private const uint WS_POPUP = 0x80000000, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x8;
    private const uint WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, LWA_ALPHA = 0x2, SPI_GETCLIENTAREAANIMATION = 0x1042;
    private const byte PeakAlpha = 96;
    private static readonly WndProc Procedure = DefWindowProc;
    private static bool _registered;

    public static void Show(IEnumerable<PixelRect> monitors)
    {
        if (SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out int animate, 0) && animate == 0)
            return;

        IntPtr instance = GetModuleHandle(null);
        if (!_registered)
        {
            var windowClass = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Procedure, hInstance = instance,
                hbrBackground = GetStockObject(4 /* BLACK_BRUSH */), lpszClassName = ClassName,
            };
            RegisterClassEx(ref windowClass);
            _registered = true;
        }

        var windows = new List<IntPtr>();
        foreach (PixelRect bounds in monitors)
        {
            IntPtr hwnd = CreateWindowEx(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, ClassName, "",
                WS_POPUP, bounds.Left, bounds.Top, bounds.Width, bounds.Height, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            SetLayeredWindowAttributes(hwnd, 0, PeakAlpha, LWA_ALPHA);
            ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */);
            windows.Add(hwnd);
        }

        // Hold, then fade out: about a third of a second in all.
        var clock = Stopwatch.StartNew();
        const double hold = 120, fade = 220;
        while (clock.Elapsed.TotalMilliseconds < hold + fade)
        {
            double t = Math.Clamp((clock.Elapsed.TotalMilliseconds - hold) / fade, 0, 1);
            foreach (IntPtr hwnd in windows)
                SetLayeredWindowAttributes(hwnd, 0, (byte)(PeakAlpha * (1 - t)), LWA_ALPHA);
            while (PeekMessage(out MSG message, IntPtr.Zero, 0, 0, 1))
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }

            Thread.Sleep(15);
        }

        foreach (IntPtr hwnd in windows)
            DestroyWindow(hwnd);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
