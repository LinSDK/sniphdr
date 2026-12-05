using System.Runtime.InteropServices;
using System.Text;
using SnipHdr.Core;

namespace SnipHdr.Platform.Windows;

/// <summary>A top-level window a Window snip can pick, with its visible frame in physical pixels.</summary>
public sealed record SnipWindow(IntPtr Handle, string Title, string ClassName, PixelRect Bounds);

public static class WindowList
{
    /// <summary>Visible top-level windows, front to back, as they stand right now.</summary>
    public static IReadOnlyList<SnipWindow> GetVisibleWindows(Func<IntPtr, bool>? skip = null)
    {
        var windows = new List<SnipWindow>();
        EnumWindows((hwnd, _) =>
        {
            if (skip?.Invoke(hwnd) == true || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd))
                return true;

            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((exStyle & WS_EX_TRANSPARENT) != 0)
                return true; // click-through overlays (game bars, GPU overlays) would hide what is under them

            string title = GetText(hwnd);
            string className = GetClass(hwnd);
            bool shellBar = className is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
            if ((exStyle & WS_EX_TOOLWINDOW) != 0 && title.Length == 0 && !shellBar)
                return true; // untitled helper windows

            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT rect, Marshal.SizeOf<RECT>()) != 0
                && !GetWindowRect(hwnd, out rect))
                return true;

            var bounds = new PixelRect(rect.left, rect.top, rect.right, rect.bottom);
            if (!bounds.IsEmpty)
                windows.Add(new SnipWindow(hwnd, title, className, bounds));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    /// <summary>
    /// The visible parts of windows' frames outside their content (title bars, borders), in physical pixels. Windows
    /// draws these itself in SDR, so they are never HDR content. A strip that another window overlaps at all is left
    /// out, so nothing drawn on top of it is mistaken for a frame.
    /// </summary>
    public static IReadOnlyList<PixelRect> VisibleFrameStrips()
    {
        var strips = new List<PixelRect>();
        var above = new List<PixelRect>();
        foreach (SnipWindow window in GetVisibleWindows())
        {
            PixelRect frame = window.Bounds;
            if (GetClientRect(window.Handle, out RECT client) && client.right > client.left && client.bottom > client.top)
            {
                var origin = new POINT();
                ClientToScreen(window.Handle, ref origin);
                var content = new PixelRect(origin.x + client.left, origin.y + client.top, origin.x + client.right, origin.y + client.bottom).Intersect(frame);
                if (!content.IsEmpty)
                {
                    foreach (PixelRect strip in new[]
                    {
                        new PixelRect(frame.Left, frame.Top, frame.Right, content.Top),         // title bar
                        new PixelRect(frame.Left, content.Bottom, frame.Right, frame.Bottom),
                        new PixelRect(frame.Left, content.Top, content.Left, content.Bottom),
                        new PixelRect(content.Right, content.Top, frame.Right, content.Bottom),
                    })
                    {
                        if (!strip.IsEmpty && above.All(a => a.Intersect(strip).IsEmpty))
                            strips.Add(strip);
                    }
                }
            }

            above.Add(frame);
        }

        return strips;
    }

    /// <summary>A window's visible frame (without the invisible resize border), in physical pixels.</summary>
    public static PixelRect? FrameBounds(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT rect, Marshal.SizeOf<RECT>()) != 0
            && !GetWindowRect(hwnd, out rect))
            return null;
        var bounds = new PixelRect(rect.left, rect.top, rect.right, rect.bottom);
        return bounds.IsEmpty ? null : bounds;
    }

    /// <summary>The top-level window owning <paramref name="hwnd"/> (Alt+PrtScn captures the whole window, not a child).</summary>
    public static IntPtr RootOf(IntPtr hwnd) => hwnd == IntPtr.Zero ? hwnd : GetAncestor(hwnd, 2 /* GA_ROOT */);

    public static string ClassOf(IntPtr hwnd) => GetClass(hwnd);

    private static bool IsCloaked(IntPtr hwnd)
        => DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    private static string GetText(IntPtr hwnd)
    {
        var text = new StringBuilder(256);
        GetWindowText(hwnd, text, text.Capacity);
        return text.ToString();
    }

    private static string GetClass(IntPtr hwnd)
    {
        var text = new StringBuilder(256);
        GetClassName(hwnd, text, text.Capacity);
        return text.ToString();
    }

    private const int GWL_EXSTYLE = -20, DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;
    private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_TRANSPARENT = 0x20;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
