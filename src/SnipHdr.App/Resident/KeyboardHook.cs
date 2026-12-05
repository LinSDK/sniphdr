using System.Runtime.InteropServices;

namespace SnipHdr.App.Resident;

/// <summary>
/// Takes Win+PrtScn, which Explorer owns as a hotkey, with a low-level keyboard hook. The press is swallowed so
/// Explorer saves nothing, and a dummy key tap stops Start from opening when Win is released. The callback
/// runs on the installing thread, which must keep pumping messages and stay quick.
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    private const int VK_SNAPSHOT = 0x2C, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const ushort VK_DUMMY = 0xE8; // unassigned
    private static readonly IntPtr OwnInput = new(0x534E4950); // tags SnipHDR's own injected keys

    private readonly LowLevelKeyboardProc _callback;
    private readonly IntPtr _hook;
    private readonly Func<bool> _shouldTake;
    private readonly Action _onWinPrintScreen;
    private bool _swallowingUp;

    /// <param name="shouldTake">Asked on each Win+PrtScn; false lets Windows handle it (e.g. HDR is off).</param>
    public KeyboardHook(Func<bool> shouldTake, Action onWinPrintScreen)
    {
        _shouldTake = shouldTake;
        _onWinPrintScreen = onWinPrintScreen;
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
                if (down && WinHeld() && _shouldTake())
                {
                    _swallowingUp = true;
                    TapDummyKey();
                    _onWinPrintScreen();
                    return 1;
                }

                if (!down && _swallowingUp)
                {
                    _swallowingUp = false;
                    return 1;
                }
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private static bool WinHeld() => (GetAsyncKeyState(VK_LWIN) & 0x8000) != 0 || (GetAsyncKeyState(VK_RWIN) & 0x8000) != 0;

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
