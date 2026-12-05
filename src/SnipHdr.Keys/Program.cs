using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SnipHdr.App.Resident;

namespace SnipHdr.Keys;

/// <summary>
/// SnipHdr.Keys.exe --parent &lt;SnipHDR pid&gt;: the Print Screen keys for SnipHDR while an administrator window is in
/// front. Windows doesn't pass those keys to a normal program's keyboard hook then (some games run as administrator),
/// but it does to a UI Access program, which this is. Each Print Screen press is offered to the tray app; if it takes
/// it, the key is swallowed, otherwise it goes on to Windows. Exits with the tray app.
/// </summary>
/// <remarks>
/// It holds no administrator rights and only reads Print Screen. The tray app starts it; Windows refuses to unless the
/// file is signed and in Program Files (the installer signs it), and the tray app then carries on with its own hook.
/// </remarks>
internal static class Program
{
    private const string ResidentWindowClass = "SnipHDR.Resident";
    private const uint WM_APP = 0x8000, WM_KEYS_QUERY = WM_APP + 4, WM_TIMER = 0x113;
    private const uint SMTO_BLOCK = 0x1, SMTO_ABORTIFHUNG = 0x2;

    [STAThread]
    private static int Main(string[] args)
    {
        // One per session. A previous copy may still be closing after the tray app restarted, so wait for it briefly.
        using var single = new Mutex(false, @"Local\SnipHDR.Keys");
        try
        {
            if (!single.WaitOne(3000))
                return 0;
        }
        catch (AbandonedMutexException)
        {
        }

        Process? parent = null;
        int index = Array.IndexOf(args, "--parent");
        if (index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out int parentId))
        {
            try { parent = Process.GetProcessById(parentId); }
            catch (ArgumentException) { return 0; } // already gone
        }

        var hook = new KeyboardHook(Offer);
        bool opensSnip = PrintScreenOpensSnip(), rehookNextTick = false;
        SetTimer(IntPtr.Zero, IntPtr.Zero, 1000, IntPtr.Zero);
        while (GetMessage(out MSG message, IntPtr.Zero, 0, 0) > 0)
        {
            if (message.message == WM_TIMER && message.hwnd == IntPtr.Zero)
            {
                if (parent is { HasExited: true } || (parent is null && FindWindow(ResidentWindowClass, null) == IntPtr.Zero))
                    break;

                // When "Use the Print Screen key to open screen capture" changes, Windows hooks PrtScn again, ahead of
                // this hook: hook again too, now and once more a second later.
                bool now = PrintScreenOpensSnip();
                if (now != opensSnip || rehookNextTick)
                {
                    rehookNextTick = now != opensSnip;
                    opensSnip = now;
                    hook.Dispose();
                    hook = new KeyboardHook(Offer);
                }

                continue;
            }

            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }

        hook.Dispose();
        return 0;
    }

    /// <summary>Asks the tray app whether it takes this press, and lets it bring its overlay to the front.</summary>
    private static bool Offer(PrintScreenKey which)
    {
        IntPtr window = FindWindow(ResidentWindowClass, null);
        if (window == IntPtr.Zero)
            return false;

        GetWindowThreadProcessId(window, out uint processId);
        AllowSetForegroundWindow(processId);
        return SendMessageTimeout(window, WM_KEYS_QUERY, (IntPtr)(int)which, IntPtr.Zero, SMTO_BLOCK | SMTO_ABORTIFHUNG, 300, out IntPtr taken) != IntPtr.Zero
            && taken == (IntPtr)1;
    }

    private static bool PrintScreenOpensSnip()
        => Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Keyboard", "PrintScreenKeyForSnippingEnabled", 0) is int on && on != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr window, IntPtr id, uint ms, IntPtr callback);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG message, IntPtr window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG message);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG message);
}
