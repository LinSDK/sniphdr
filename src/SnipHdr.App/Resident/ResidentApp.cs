using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SnipHdr.App.Output;
using SnipHdr.Core;
using SnipHdr.Platform.Displays;
using SnipHdr.Platform.Setup;

namespace SnipHdr.App.Resident;

/// <summary>
/// The always-running part of SnipHDR: a tray icon, the Print Screen shortcuts, and the pipe that receives
/// Win+Shift+S links from the handler. Snips and screenshots run one at a time on their own thread, so the
/// keyboard hook on this thread always answers quickly.
/// </summary>
internal sealed class ResidentApp
{
    private const string WindowClass = "SnipHDR.Resident";
    private const uint WM_APP = 0x8000, WM_TRAY = WM_APP + 1, WM_LINK = WM_APP + 2, WM_WIN_PRINTSCREEN = WM_APP + 3;
    private const uint WM_DESTROY = 0x2, WM_SETTINGCHANGE = 0x1A, WM_DISPLAYCHANGE = 0x7E, WM_CONTEXTMENU = 0x7B;
    private const uint WM_HOTKEY = 0x312, WM_TIMER = 0x113, WM_DPICHANGED = 0x2E0, WM_CLOSE = 0x10;
    private const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401;
    private const int HotkeyPrintScreen = 1, HotkeyAltPrintScreen = 2, StateTimer = 1;
    private const uint MOD_ALT = 0x1, MOD_NOREPEAT = 0x4000, VK_SNAPSHOT = 0x2C;

    private enum Command
    {
        Enabled = 1, Status, FixDefault, Exit, HdrAvif, HdrJxr, HdrPng,
    }

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly ConcurrentQueue<string> _links = new();
    private readonly WndProc _procedure;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private IntPtr _window, _icon;
    private KeyboardHook? _hook;
    private volatile bool _engaged;
    private bool _anyHdr, _altRegistered, _printScreenRegistered, _isDefault = true, _stateKnown;
    private int _busy;

    public ResidentApp() => _procedure = WindowProcedure;

    public int Run(string? firstLink)
    {
        using var single = new Mutex(true, @"Local\SnipHDR.Resident", out bool first);
        if (!first)
        {
            // Already running: pass the link on (or nothing to do).
            bool passed = firstLink is null || LinkPipe.Send(firstLink, 2000);
            Program.Log(firstLink is null ? "already running" : $"already running; passed {firstLink}: {passed}");
            return passed ? 0 : 1;
        }

        IntPtr instance = GetModuleHandle(null);
        var windowClass = new WNDCLASSEX { cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _procedure, hInstance = instance, lpszClassName = WindowClass };
        RegisterClassEx(ref windowClass);
        _window = CreateWindowEx(0, WindowClass, "SnipHDR", 0x80000000 /* WS_POPUP */, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        ClipboardWriter.Owner = _window;

        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\SnipHDR"))
            key.SetValue("AppPath", Environment.ProcessPath!);

        RefreshState();
        AddTrayIcon();
        LinkPipe.Serve(link =>
        {
            _links.Enqueue(link);
            PostMessage(_window, WM_LINK, IntPtr.Zero, IntPtr.Zero);
        });
        SetTimer(_window, StateTimer, 5000, IntPtr.Zero);
        Program.Log($"resident: {(_settings.Enabled ? "on" : "off")}, HDR {(_anyHdr ? "on" : "off")}, {ShortcutState}, default handler {_isDefault}");

        if (firstLink is not null)
            HandleLink(firstLink);
        else if (_engaged)
            StartJob("warm-up", () => SnipJobs.WarmUp(_settings));

        while (GetMessage(out MSG message, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }

        _engaged = false;
        UpdateShortcuts();
        RemoveTrayIcon();
        Program.Log("resident: exit");
        return 0;
    }

    private IntPtr WindowProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case WM_HOTKEY when wParam == HotkeyPrintScreen:
                StartJob("PrtScn", () => SnipJobs.Screenshot(flash: false, "PrtScn", _settings.SaveHdrFiles));
                return IntPtr.Zero;

            case WM_HOTKEY when wParam == HotkeyAltPrintScreen:
                IntPtr active = Platform.Windows.WindowList.RootOf(GetForegroundWindow());
                StartJob("Alt+PrtScn", () => SnipJobs.ActiveWindow(active));
                return IntPtr.Zero;

            case WM_WIN_PRINTSCREEN:
                StartJob("Win+PrtScn", () => SnipJobs.Screenshot(flash: true, "Win+PrtScn", _settings.SaveHdrFiles));
                return IntPtr.Zero;

            case WM_LINK:
                while (_links.TryDequeue(out string? link))
                    HandleLink(link);
                return IntPtr.Zero;

            case WM_TRAY:
                uint trayEvent = (uint)(lParam.ToInt64() & 0xFFFF);
                if (trayEvent is NIN_SELECT or NIN_KEYSELECT or WM_CONTEXTMENU)
                    ShowMenu((short)(wParam.ToInt64() & 0xFFFF), (short)((wParam.ToInt64() >> 16) & 0xFFFF));
                return IntPtr.Zero;

            case WM_TIMER:
            case WM_DISPLAYCHANGE:
                RefreshState();
                return IntPtr.Zero;

            case WM_SETTINGCHANGE:
            case WM_DPICHANGED:
                RefreshState();
                UpdateTrayIcon(NIM_MODIFY); // taskbar theme or scale may have changed
                return IntPtr.Zero;

            case WM_CLOSE:
                DestroyWindow(hwnd);
                return IntPtr.Zero;

            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        if (message == _taskbarCreated && _taskbarCreated != 0)
            AddTrayIcon(); // Explorer restarted

        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    private void HandleLink(string link)
    {
        ScreenClipRequest request = ScreenClipRequest.Parse(link);
        Program.Log($"link {link} -> {request.Route}{(request.Mode is { } m ? $" ({m})" : "")}");
        switch (request.Route)
        {
            case ScreenClipRoute.Screenshot when _engaged:
                StartJob("PrtScn link", () => SnipJobs.Screenshot(flash: false, "PrtScn link", _settings.SaveHdrFiles));
                break;

            case ScreenClipRoute.Snip when _engaged:
                StartSnip(request.Mode, request.Source);
                break;

            default:
                // Not ours, SnipHDR is off, or HDR is off: Snipping Tool gets the link exactly as Windows sent it.
                Task.Run(() => Program.Log($"forwarded to Snipping Tool: {SnipJobs.ForwardToSnippingTool(link)}"));
                break;
        }
    }

    private void StartSnip(SnipMode? mode, string source) => StartJob($"snip ({source})", () => SnipJobs.Snip(_settings, mode));

    /// <summary>Runs a job on its own STA thread. One at a time: a second shortcut while the overlay is up is ignored, as in Windows.</summary>
    private void StartJob(string name, Func<int> job)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            Program.Log($"{name} ignored: busy");
            return;
        }

        var thread = new Thread(() =>
        {
            try
            {
                job();
            }
            catch (Exception e)
            {
                Program.Log($"{name} failed: {e}");
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        }) { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>Follows the On switch, HDR and the default-handler choice. SnipHDR steps aside (hands everything to Windows) when off or when no display has HDR on.</summary>
    private void RefreshState()
    {
        bool anyHdr;
        try
        {
            anyHdr = DisplayConfig.GetActiveDisplays().Any(d => d.IsHdrActive);
        }
        catch (Exception e)
        {
            Program.Log($"display query failed: {e.Message}");
            anyHdr = _anyHdr;
        }

        bool engaged = _settings.Enabled && anyHdr;
        if (engaged != _engaged || anyHdr != _anyHdr || !_stateKnown)
        {
            _anyHdr = anyHdr;
            _engaged = engaged;
            UpdateShortcuts();
            if (_stateKnown)
                Program.Log($"{(_settings.Enabled ? "on" : "off")}, HDR {(anyHdr ? "on" : "off")}: {ShortcutState}");
            if (_stateKnown)
                UpdateTrayIcon(NIM_MODIFY);
        }

        bool isDefault = ProtocolRegistration.IsDefault;
        if (isDefault != _isDefault || !_stateKnown)
        {
            if (!isDefault && _settings.Enabled)
            {
                Program.Log($"Win+Shift+S no longer opens SnipHDR (default is {ProtocolRegistration.CurrentDefaultProgId() ?? "unset"})");
                Notifications.Message("Win+Shift+S isn't using SnipHDR",
                    "Windows has a different app set for screen snips. Select here to choose SnipHDR again.",
                    ProtocolRegistration.DefaultAppsSettingsUri, "default");
            }

            _isDefault = isDefault;
            if (_stateKnown)
                UpdateTrayIcon(NIM_MODIFY);
        }

        _stateKnown = true;
    }

    /// <summary>
    /// While engaged, SnipHDR owns PrtScn, Alt+PrtScn (hotkeys) and Win+PrtScn (keyboard hook). Otherwise all three
    /// are released, so Windows handles them exactly as without SnipHDR.
    /// </summary>
    private void UpdateShortcuts()
    {
        if (_engaged)
        {
            if (!_printScreenRegistered && !(_printScreenRegistered = RegisterHotKey(_window, HotkeyPrintScreen, MOD_NOREPEAT, VK_SNAPSHOT)))
                Program.Log($"PrtScn is taken by another app (error {Marshal.GetLastWin32Error()}); Windows keeps handling it");
            if (!_altRegistered)
                _altRegistered = RegisterHotKey(_window, HotkeyAltPrintScreen, MOD_ALT | MOD_NOREPEAT, VK_SNAPSHOT);
            _hook ??= new KeyboardHook(() => _engaged, () => PostMessage(_window, WM_WIN_PRINTSCREEN, IntPtr.Zero, IntPtr.Zero));
        }
        else
        {
            if (_printScreenRegistered)
                _printScreenRegistered = !UnregisterHotKey(_window, HotkeyPrintScreen);
            if (_altRegistered)
                _altRegistered = !UnregisterHotKey(_window, HotkeyAltPrintScreen);
            _hook?.Dispose();
            _hook = null;
        }
    }

    private string ShortcutState => _engaged
        ? $"SnipHDR handles Win+Shift+S, {(_printScreenRegistered ? "PrtScn" : "not PrtScn (taken)")}, Win+PrtScn, {(_altRegistered ? "Alt+PrtScn" : "not Alt+PrtScn (taken)")}"
        : "Windows handles every shortcut";
    private string Tooltip => !_settings.Enabled ? "SnipHDR: off"
        : !_anyHdr ? "SnipHDR: on, waiting for HDR"
        : !_isDefault ? "SnipHDR: on, but Win+Shift+S isn't set to SnipHDR"
        : _settings.SaveHdrFiles != HdrFileFormats.None ? $"SnipHDR: on, fixing HDR screenshots and saving HDR {HdrSnipFile.Describe(_settings.SaveHdrFiles)}"
        : "SnipHDR: on, fixing HDR screenshots";

    private TrayState IconState => !_engaged ? TrayState.Off
        : _settings.SaveHdrFiles != HdrFileFormats.None ? TrayState.SavingHdr
        : TrayState.Fixing;

    private void ShowMenu(int x, int y)
    {
        IntPtr menu = CreatePopupMenu();
        Append(menu, Command.Enabled, "Apply SnipHDR Fix", isChecked: _settings.Enabled);

        // "Save HDR File" > one tick per format; a file is saved for each format ticked.
        IntPtr formats = CreatePopupMenu();
        Append(formats, Command.HdrJxr, "JPEG XR\t.jxr", isChecked: _settings.SaveHdrFiles.HasFlag(HdrFileFormats.JpegXr));
        Append(formats, Command.HdrAvif, "AVIF\t.avif", isChecked: _settings.SaveHdrFiles.HasFlag(HdrFileFormats.Avif));
        Append(formats, Command.HdrPng, "PNG (HDR)\t HDR.png", isChecked: _settings.SaveHdrFiles.HasFlag(HdrFileFormats.Png));
        AppendMenu(menu, 0x10 /* MF_POPUP */ | (_settings.Enabled ? 0 : 0x3u /* MF_GRAYED */), (UIntPtr)(nuint)formats, "Save HDR File");

        if (_settings.Enabled && !_isDefault)
            Append(menu, Command.FixDefault, "Make Win+Shift+S use SnipHDR...");
        AppendMenu(menu, 0x800 /* MF_SEPARATOR */, 0, null);
        Append(menu, Command.Exit, "Exit");

        SetForegroundWindow(_window);
        var command = (Command)TrackPopupMenuEx(menu, 0x100 /* TPM_RETURNCMD */ | 0x2 /* TPM_RIGHTBUTTON */, x, y, _window, IntPtr.Zero);
        PostMessage(_window, 0, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);

        switch (command)
        {
            case Command.Enabled:
                _settings.Enabled = !_settings.Enabled;
                _settings.Save();
                _stateKnown = false; // re-apply everything and log it
                RefreshState();
                UpdateTrayIcon(NIM_MODIFY);
                Program.Log($"switched {(_settings.Enabled ? "on" : "off")}: {ShortcutState}");
                break;
            case Command.HdrJxr or Command.HdrAvif or Command.HdrPng:
                _settings.SaveHdrFiles ^= command switch
                {
                    Command.HdrJxr => HdrFileFormats.JpegXr,
                    Command.HdrAvif => HdrFileFormats.Avif,
                    _ => HdrFileFormats.Png,
                };
                _settings.Save();
                UpdateTrayIcon(NIM_MODIFY);
                Program.Log($"save HDR files: {(_settings.SaveHdrFiles == HdrFileFormats.None ? "off" : HdrSnipFile.Describe(_settings.SaveHdrFiles))}");
                break;
            case Command.FixDefault:
                Process.Start(new ProcessStartInfo(ProtocolRegistration.DefaultAppsSettingsUri) { UseShellExecute = true });
                break;
            case Command.Exit:
                DestroyWindow(_window);
                break;
        }
    }
    private static void Append(IntPtr menu, Command command, string text, bool isChecked = false, bool disabled = false)
        => AppendMenu(menu, (isChecked ? 0x8u : 0) | (disabled ? 0x3u : 0), (UIntPtr)(uint)command, text);

    // ----- tray icon -----

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;

    private void AddTrayIcon()
    {
        UpdateTrayIcon(NIM_ADD);
        var data = NewIconData();
        data.uVersion = 4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    private void UpdateTrayIcon(uint action)
    {
        IntPtr old = _icon;
        uint dpi = GetDpiForWindow(_window);
        _icon = AppIcon.CreateTrayIcon(GetSystemMetricsForDpi(49 /* SM_CXSMICON */, dpi == 0 ? 96 : dpi), IconState);
        var data = NewIconData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = WM_TRAY;
        data.hIcon = _icon;
        data.szTip = Tooltip;
        if (!Shell_NotifyIcon(action, ref data) && action == NIM_MODIFY)
            Shell_NotifyIcon(NIM_ADD, ref data);
        if (old != IntPtr.Zero)
            DestroyIcon(old);
    }

    private void RemoveTrayIcon()
    {
        var data = NewIconData();
        Shell_NotifyIcon(NIM_DELETE, ref data);
    }

    private NOTIFYICONDATA NewIconData() => new() { cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _window, uID = 1, szTip = "", szInfo = "", szInfoTitle = "" };

    // ----- Win32 -----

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint elapse, IntPtr callback);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
