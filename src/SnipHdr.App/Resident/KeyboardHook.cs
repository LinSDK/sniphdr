using System.Runtime.InteropServices;

namespace SnipHdr.App.Resident;

/// <summary>Which Print Screen shortcut was pressed.</summary>
internal enum PrintScreenKey
{
    /// <summary>PrtScn alone.</summary>
    Plain,
    /// <summary>Win+PrtScn.</summary>
    Win,
    /// <summary>Alt+PrtScn.</summary>
    Alt,
}

/// <summary>
/// Takes the Print Screen shortcuts (PrtScn, Win+PrtScn, Alt+PrtScn) with a low-level keyboard hook, before Windows
/// sees them: Explorer owns Win+PrtScn, and with "Use the Print Screen key to open screen capture" on, Windows takes
/// PrtScn itself. Taken presses are swallowed (down, repeats and up); a dummy key tap stops Start from opening when
/// Win is released, and an app's menu bar from activating when Alt is. Ctrl or Shift with PrtScn is left alone.
/// </summary>
/// <remarks>
/// Low-level hooks run newest first, so whoever hooked last sees keys first. When Windows hooks PrtScn after
/// SnipHDR (it does when that setting changes), SnipHDR re-installs its hook to be first again.
/// The callback runs on the installing thread, which must keep pumping messages and stay quick.
/// </remarks>
internal sealed class KeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    private const int VK_SNAPSHOT = 0x2C, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_SHIFT = 0x10, VK_CONTROL = 0x11;
    private const uint LLKHF_ALTDOWN = 0x20;
    private const ushort VK_DUMMY = 0xE8; // unassigned
    private static readonly IntPtr OwnInput = new(0x534E4950); // tags SnipHDR's own injected keys

    private readonly LowLevelKeyboardProc _callback;
    private readonly IntPtr _hook;
    private readonly Func<PrintScreenKey, bool> _take;
    private bool _swallowing;

    /// <param name="take">Called on each new press; returns whether SnipHDR handles it (false lets Windows have it).</param>
    public KeyboardHook(Func<PrintScreenKey, bool> take)
    {
        _take = take;
        _callback = Callback;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _callback, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            throw new InvalidOperationException($"Keyboard hook failed (error {Marshal.GetLastWin32Error()}).");
    }

    private IntPtr Callback(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(data);
            if (key.vkCode == VK_SNAPSHOT && key.dwExtraInfo != OwnInput)
            {
                bool down = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;
                if (down && _swallowing)
                    return 1; // auto-repeat of a press already taken

                if (down && Which(key) is { } which && _take(which))
                {
                    _swallowing = true;
                    if (which != PrintScreenKey.Plain)
                        TapDummyKey();
                    return 1;
                }

                if (!down && _swallowing)
                {
                    _swallowing = false;
                    return 1;
                }
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private static PrintScreenKey? Which(KBDLLHOOKSTRUCT key)
    {
        if (Held(VK_CONTROL) || Held(VK_SHIFT))
            return null;
        if (Held(VK_LWIN) || Held(VK_RWIN))
            return PrintScreenKey.Win;
        return (key.flags & LLKHF_ALTDOWN) != 0 ? PrintScreenKey.Alt : PrintScreenKey.Plain;
    }

    private static bool Held(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void TapDummyKey()
    {
        var inputs = new INPUT[]
        {
            new() { type = 1, ki = new KEYBDINPUT { wVk = VK_DUMMY, dwExtraInfo = OwnInput } },
            new() { type = 1, ki = new KEYBDINPUT { wVk = VK_DUMMY, dwFlags = 2, dwExtraInfo = OwnInput } },
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public void Dispose() => UnhookWindowsHookEx(_hook);

    private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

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
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
