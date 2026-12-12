using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SnipHdr.App.Output;

/// <summary>
/// Message boxes for things the user must see. Not notifications: Windows drops those without a trace when
/// notifications are turned off for SnipHDR. Each box runs on its own thread, so the tray app and its keyboard hook
/// keep working while it's open.
/// </summary>
internal static class Dialogs
{
    private const uint MB_OK = 0x0, MB_YESNO = 0x4, MB_ICONINFORMATION = 0x40, MB_ICONWARNING = 0x30, MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000;
    private const int IDYES = 6;

    /// <summary>Shows <paramref name="text"/>. With <paramref name="openOnYes"/>, the box asks Yes/No and Yes opens that link or file.</summary>
    public static void Show(string text, string? openOnYes = null, bool warning = false)
        => new Thread(() =>
        {
            uint type = (openOnYes is null ? MB_OK : MB_YESNO) | (warning ? MB_ICONWARNING : MB_ICONINFORMATION) | MB_SETFOREGROUND | MB_TOPMOST;
            if (MessageBox(IntPtr.Zero, text, "SnipHDR", type) == IDYES && openOnYes is not null)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(openOnYes) { UseShellExecute = true });
                }
                catch (Exception e)
                {
                    Program.Log($"couldn't open {openOnYes}: {e.Message}");
                }
            }
        }) { IsBackground = true, Name = "Dialog" }.Start();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
