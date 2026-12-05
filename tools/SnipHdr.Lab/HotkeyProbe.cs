using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SnipHdr.Lab;

/// <summary>Tries to claim each screenshot shortcut with RegisterHotKey and releases it straight away.</summary>
internal static class HotkeyProbe
{
    private const uint MOD_ALT = 0x1, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
    private const uint VK_SNAPSHOT = 0x2C, VK_S = 0x53;

    public static void Run()
    {
        Probe("PrtScn", 0, VK_SNAPSHOT);
        Probe("Alt+PrtScn", MOD_ALT, VK_SNAPSHOT);
        Probe("Win+PrtScn", MOD_WIN, VK_SNAPSHOT);
        Probe("Win+Shift+S", MOD_WIN | MOD_SHIFT, VK_S);
    }

    private static void Probe(string name, uint modifiers, uint key)
    {
        const int id = 1;
        bool claimed = RegisterHotKey(IntPtr.Zero, id, modifiers | MOD_NOREPEAT, key);
        string detail = claimed ? "available" : $"taken ({new Win32Exception(Marshal.GetLastWin32Error()).Message})";
        if (claimed)
            UnregisterHotKey(IntPtr.Zero, id);
        Console.WriteLine($"{name,-12} {detail}");
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
