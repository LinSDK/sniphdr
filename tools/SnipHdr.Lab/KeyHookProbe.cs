using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SnipHdr.Lab;

/// <summary>
/// Claims the Print Screen shortcuts for a limited time and reports every press it receives, so we can
/// see which route works: RegisterHotKey for PrtScn and Alt+PrtScn, a low-level keyboard hook for
/// Win+PrtScn (Explorer owns that hotkey). Win+PrtScn is swallowed, so Explorer should save nothing.
/// </summary>
internal static class KeyHookProbe
{
    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const int WM_HOTKEY = 0x312, WM_TIMER = 0x113;
    private const uint MOD_ALT = 0x1, MOD_NOREPEAT = 0x4000, LLKHF_INJECTED = 0x10;
    private const int VK_SNAPSHOT = 0x2C, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    // Unassigned key code: pressing it between Win down and Win up stops Start from opening.
    private const ushort VK_DUMMY = 0xE8;

    private static LowLevelKeyboardProc? _proc;
    private static bool _swallowingPrintScreen;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static int Run(int seconds)
    {
        string screenshots = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        int filesBefore = CountFiles(screenshots);

        _proc = HookCallback;
        IntPtr hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        bool printScreen = RegisterHotKey(IntPtr.Zero, 1, MOD_NOREPEAT, VK_SNAPSHOT);
        bool altPrintScreen = RegisterHotKey(IntPtr.Zero, 2, MOD_ALT | MOD_NOREPEAT, VK_SNAPSHOT);
        Console.WriteLine($"Keyboard hook: {(hook != IntPtr.Zero ? "on" : "FAILED")}, PrtScn hotkey: {printScreen}, Alt+PrtScn hotkey: {altPrintScreen}");
        Console.WriteLine($"Listening for {seconds} s. Win+PrtScn is swallowed; PrtScn and Alt+PrtScn are only reported.");

        SetTimer(IntPtr.Zero, IntPtr.Zero, (uint)seconds * 1000, IntPtr.Zero);
        while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == WM_TIMER)
                break;
            if (msg.message == WM_HOTKEY)
                Report(msg.wParam == 1 ? "PrtScn via RegisterHotKey" : "Alt+PrtScn via RegisterHotKey");
        }

        UnregisterHotKey(IntPtr.Zero, 1);
        UnregisterHotKey(IntPtr.Zero, 2);
        UnhookWindowsHookEx(hook);
        Console.WriteLine($"Done. New files in Screenshots while listening: {CountFiles(screenshots) - filesBefore}");
        return 0;
    }

    private static IntPtr HookCallback(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(data);
            if (key.vkCode == VK_SNAPSHOT && (key.flags & LLKHF_INJECTED) == 0)
            {
                bool down = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;
                bool winHeld = (GetAsyncKeyState(VK_LWIN) & 0x8000) != 0 || (GetAsyncKeyState(VK_RWIN) & 0x8000) != 0;
                if (down && winHeld)
                {
                    _swallowingPrintScreen = true;
                    TapDummyKey();
                    Report("Win+PrtScn via keyboard hook (swallowed)");
                    return 1;
                }
                if (!down && _swallowingPrintScreen)
                {
                    _swallowingPrintScreen = false;
                    return 1;
                }
                if (down)
                    Report("hook saw PrtScn (passed on)");
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private static void Report(string what)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        string foreground;
        try { foreground = Process.GetProcessById((int)pid).ProcessName; }
        catch { foreground = $"pid {pid}"; }
        Console.WriteLine($"{Clock.Elapsed.TotalSeconds,7:0.00}s  {what}  [foreground: {foreground}]");
    }

    private static void TapDummyKey()
    {
        var inputs = new INPUT[]
        {
            new() { type = 1, ki = new KEYBDINPUT { wVk = VK_DUMMY } },
            new() { type = 1, ki = new KEYBDINPUT { wVk = VK_DUMMY, dwFlags = 2 } },
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static int CountFiles(string folder) => Directory.Exists(folder) ? Directory.GetFiles(folder).Length : 0;

    private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    // INPUT is a union; the mouse member is the largest, so pad the keyboard member to its size.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hWnd, IntPtr id, uint elapse, IntPtr proc);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}
