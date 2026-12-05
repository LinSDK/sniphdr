using System.Runtime.InteropServices;
using SnipHdr.Core;

namespace SnipHdr.App.Output;

/// <summary>
/// Puts snips and colour codes on the clipboard the way Snipping Tool does: an image goes on as PNG plus
/// CF_DIBV5 (Windows derives CF_DIB and CF_BITMAP), so it pastes everywhere and shows in Win+V history.
/// </summary>
internal static class ClipboardWriter
{
    private const uint CF_UNICODETEXT = 13, CF_DIBV5 = 17, GMEM_MOVEABLE = 0x2;
    private static readonly uint PngFormat = RegisterClipboardFormat("PNG");

    /// <summary>The window that owns what SnipHDR puts on the clipboard; the resident app's hidden window when it runs.</summary>
    public static IntPtr Owner { get; set; }

    public static bool SetImage(int width, int height, byte[] bgra, byte[]? png = null)
    {
        png ??= PngEncoder.EncodeBgra(width, height, bgra);
        byte[] dib = DibV5.FromBgra(width, height, bgra);
        return Write([(PngFormat, png), (CF_DIBV5, dib)]);
    }

    public static bool SetText(string text)
    {
        var bytes = new byte[(text.Length + 1) * 2];
        System.Text.Encoding.Unicode.GetBytes(text, bytes);
        return Write([(CF_UNICODETEXT, bytes)]);
    }

    private static bool Write(IReadOnlyList<(uint Format, byte[] Data)> items)
    {
        // Another app may hold the clipboard for a moment (clipboard managers, Win+V history).
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (!OpenClipboard(Owner))
            {
                Thread.Sleep(25);
                continue;
            }

            try
            {
                EmptyClipboard();
                foreach ((uint format, byte[] data) in items)
                {
                    IntPtr memory = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)data.Length);
                    if (memory == IntPtr.Zero)
                        return false;
                    Marshal.Copy(data, 0, GlobalLock(memory), data.Length);
                    GlobalUnlock(memory);
                    if (SetClipboardData(format, memory) == IntPtr.Zero)
                    {
                        GlobalFree(memory);
                        return false;
                    }
                }

                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        return false;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
}
