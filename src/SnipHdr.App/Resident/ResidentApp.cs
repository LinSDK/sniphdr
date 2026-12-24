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
    private const uint WM_APP = 0x8000, WM_TRAY = WM_APP + 1, WM_LINK = WM_APP + 2, WM_PRINTSCREEN = WM_APP + 3, WM_KEYS_QUERY = WM_APP + 4, WM_UPDATE_CHECKED = WM_APP + 5,
        WM_SHOW_MENU = WM_APP + 6, WM_MENU_COMMAND = WM_APP + 7;
    private const uint MF_GRAYED = 0x3, MF_POPUP = 0x10, MF_SEPARATOR = 0x800, TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2;
    private const uint WM_DESTROY = 0x2, WM_SETTINGCHANGE = 0x1A, WM_DISPLAYCHANGE = 0x7E, WM_CONTEXTMENU = 0x7B;
    private const uint WM_TIMER = 0x113, WM_DPICHANGED = 0x2E0, WM_CLOSE = 0x10, WM_HOTKEY = 0x312;
    private const int HotkeyPrintScreen = 1, HotkeyAltPrintScreen = 2;
    private const uint MOD_ALT = 0x1, MOD_NOREPEAT = 0x4000, VK_SNAPSHOT = 0x2C;
    private const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401;
    private const int StateTimer = 1;

    private enum Command
    {
        Enabled = 1, Status, FixDefault, Exit, HdrAvif, HdrJxr, HdrPng, Autostart, DownloadUpdate, CheckUpdatesNow, CheckUpdatesAtStartup, PrintScreenSaves, HideIcon, Version, Diagnostics,
    }

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly ConcurrentQueue<string> _links = new();
    private readonly WndProc _procedure;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private IntPtr _window, _icon;
    private KeyboardHook? _hook;
    private volatile bool _engaged;
    private bool _anyHdr, _isDefault = true, _stateKnown, _printScreenOpensSnip, _rehookOnNextTick;
    private bool _hotkeyPlain, _hotkeyAlt, _hotkeyFailureLogged;
    private Process? _keyHelper;
    private int _keyHelperStarts;
    private readonly DateTime _startedAt = DateTime.UtcNow;
    private AvailableUpdate? _update;
    private DateTime? _lastUpdateCheck;
    private Version? _announcedUpdate;
    private (AvailableUpdate? Update, string? Error) _updateResult;
    private int _checkingUpdates;
    private int _busy;
    private long _jobEnded; // Environment.TickCount64 when the last job ended; 0 once its memory is released

    public ResidentApp() => _procedure = WindowProcedure;

    public int Run(string? firstLink)
    {
        using var single = new Mutex(true, @"Local\SnipHDR.Resident", out bool first);
        if (!first)
        {
            // Already running: pass the link on (or nothing to do). If it declines, this process has the
            // foreground rights the handler passed on, so it opens Snipping Tool.
            if (firstLink is null)
            {
                // Opened again (Start menu): show the running SnipHDR's menu, the way back in with the icon hidden.
                bool shown = LinkPipe.Send(LinkPipe.ShowMenu, 2000) == LinkPipe.Taken;
                Program.Log($"already running; menu shown: {shown}");
                return 0;
            }

            string? reply = LinkPipe.Send(firstLink, 2000);
            bool done = reply == LinkPipe.Taken || (reply == LinkPipe.Forward && SnipJobs.ForwardToSnippingTool(firstLink));
            Program.Log($"already running; passed {firstLink}: {reply ?? "no answer"}{(reply == LinkPipe.Forward ? $", forwarded to Snipping Tool: {done}" : "")}");
            return done ? 0 : 1;
        }

        IntPtr instance = GetModuleHandle(null);
        var windowClass = new WNDCLASSEX { cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _procedure, hInstance = instance, lpszClassName = WindowClass };
        RegisterClassEx(ref windowClass);
        _window = CreateWindowEx(0, WindowClass, "SnipHDR", 0x80000000 /* WS_POPUP */, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        ClipboardWriter.Owner = _window;

        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\SnipHDR"))
            key.SetValue("AppPath", Environment.ProcessPath!);

        MenuTheme.Apply();
        RefreshState();
        AddTrayIcon();
        LinkPipe.Serve(link =>
        {
            if (link == LinkPipe.ShowMenu)
            {
                PostMessage(_window, WM_SHOW_MENU, IntPtr.Zero, IntPtr.Zero);
                return true;
            }

            // Links SnipHDR won't handle go back to the handler, which opens Snipping Tool itself: Windows gave it,
            // not this background app, the right to bring Snipping Tool's overlay to the front.
            ScreenClipRequest request = ScreenClipRequest.Parse(link);
            if (request.Route != ScreenClipRoute.Snip || !_engaged)
            {
                Program.Log($"link {link} -> {request.Route}; {(_engaged ? "for Snipping Tool" : "SnipHDR is off or HDR is off")}: handler opens Snipping Tool");
                return false;
            }

            _links.Enqueue(link);
            PostMessage(_window, WM_LINK, IntPtr.Zero, IntPtr.Zero);
            return true;
        });
        SetTimer(_window, StateTimer, 5000, IntPtr.Zero);
        Program.Log($"resident: {(_settings.Enabled ? "on" : "off")}, HDR {(_anyHdr ? "on" : "off")}, {ShortcutState}, default handler {_isDefault}");
        StartKeyHelper();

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
            case WM_SHOW_MENU:
                GetCursorPos(out POINT pointer);
                ShowMenu(pointer.X, pointer.Y);
                return IntPtr.Zero;

            case WM_MENU_COMMAND:
                RunCommand((Command)(int)wParam);
                return IntPtr.Zero;

            case WM_UPDATE_CHECKED:
                Interlocked.Exchange(ref _checkingUpdates, 0);
                UpdateChecked(_updateResult, manual: wParam != IntPtr.Zero);
                return IntPtr.Zero;

            case WM_KEYS_QUERY:
                // SnipHdr.Keys offers a Print Screen press it saw (it also sees them over administrator windows).
                if (!_engaged)
                    return IntPtr.Zero;
                PostMessage(_window, WM_PRINTSCREEN, wParam, IntPtr.Zero);
                return (IntPtr)1;

            case WM_HOTKEY:
                // Only reaches here when the keyboard hook didn't see the key: an administrator window (a game run as
                // admin, Task Manager) is in front, and Windows keeps those keys from non-admin hooks.
                if (_engaged && (int)wParam is HotkeyPrintScreen or HotkeyAltPrintScreen)
                    PostMessage(_window, WM_PRINTSCREEN, (IntPtr)(int)((int)wParam == HotkeyAltPrintScreen ? PrintScreenKey.Alt : PrintScreenKey.Plain), IntPtr.Zero);
                return IntPtr.Zero;

            case WM_PRINTSCREEN:
                switch ((PrintScreenKey)(int)wParam)
                {
                    case PrintScreenKey.Plain when _printScreenOpensSnip:
                        // "Use the Print Screen key to open screen capture" is on: PrtScn opens the snip overlay, like Win+Shift+S.
                        StartSnip(null, "PrtScn");
                        break;
                    case PrintScreenKey.Plain:
                        StartJob("PrtScn", () => SnipJobs.Screenshot(flash: false, "PrtScn", _settings.SaveHdrFiles,
                            _settings.PrintScreenSavesFile ? ScreenshotSave.LikeSnip : ScreenshotSave.None));
                        break;
                    case PrintScreenKey.Win:
                        StartJob("Win+PrtScn", () => SnipJobs.Screenshot(flash: true, "Win+PrtScn", _settings.SaveHdrFiles));
                        break;
                    case PrintScreenKey.Alt:
                        IntPtr active = Platform.Windows.WindowList.RootOf(GetForegroundWindow());
                        StartJob("Alt+PrtScn", () => SnipJobs.ActiveWindow(active));
                        break;
                }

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
                ReleaseSnipMemory();
                RefreshState();
                return IntPtr.Zero;

            case WM_DISPLAYCHANGE:
                RefreshState();
                return IntPtr.Zero;

            case WM_SETTINGCHANGE:
            case WM_DPICHANGED:
                MenuTheme.Apply(); // dark or light mode may have changed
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
        {
            AddTrayIcon(); // Explorer restarted
            Rehook("Explorer restarted");
        }

        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    private void HandleLink(string link)
    {
        ScreenClipRequest request = ScreenClipRequest.Parse(link);
        Program.Log($"link {link} -> {request.Route}{(request.Mode is { } m ? $" ({m})" : "")}");
        switch (request.Route)
        {
            case ScreenClipRoute.Snip when _engaged:
                StartSnip(request.Mode, request.Source);
                break;

            default:
                // Not ours, SnipHDR is off, or HDR is off: Snipping Tool gets the link exactly as Windows sent it.
                Task.Run(() => Program.Log($"forwarded to Snipping Tool: {SnipJobs.ForwardToSnippingTool(link)}"));
                break;
        }
    }

    private void StartSnip(SnipMode? mode, string source) => StartJob($"snip ({source})", () => SnipJobs.Snip(_settings, mode, contextMenu: ShowMenuOverOverlay));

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
                Volatile.Write(ref _jobEnded, Environment.TickCount64);
                Volatile.Write(ref _busy, 0);
            }
        }) { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>
    /// Hands a finished snip's memory back to Windows once SnipHDR is idle: a 4K HDR snip needs a few hundred MB, and
    /// .NET would otherwise sit on it until the next one. Called every few seconds. The log line shows whether memory
    /// grows from snip to snip.
    /// </summary>
    private void ReleaseSnipMemory()
    {
        long ended = Volatile.Read(ref _jobEnded);
        if (ended == 0 || Volatile.Read(ref _busy) == 1 || Environment.TickCount64 - ended < 1000)
            return;

        Volatile.Write(ref _jobEnded, 0);
        Task.Run(async () =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers(); // releases Windows' capture objects
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

            // .NET and the graphics driver let go of the last of it within about 20 seconds.
            await Task.Delay(TimeSpan.FromSeconds(25));
            if (Volatile.Read(ref _busy) == 1 || Volatile.Read(ref _jobEnded) != 0)
                return; // another snip came in between; it gets its own line
            using var process = Process.GetCurrentProcess();
            Program.Log($"idle: {process.PrivateMemorySize64 / 1048576} MB, {process.Threads.Count} threads");
        });
    }

    /// <summary>Follows the On switch, HDR and the default-handler choice. SnipHDR steps aside (hands everything to Windows) when off or when no display has HDR on.</summary>
    private void RefreshState()
    {
        // At startup (a few seconds in, not to slow down sign-in), then daily while SnipHDR keeps running.
        if (_settings.CheckForUpdates && DateTime.UtcNow - _startedAt > TimeSpan.FromSeconds(10)
            && (_lastUpdateCheck is not { } last || DateTime.UtcNow - last > TimeSpan.FromDays(1)))
            CheckForUpdates(manual: false);

        if (_keyHelper is not null && KeyHelperStopped())
        {
            Program.Log("SnipHdr.Keys stopped; starting it again");
            StartKeyHelper();
        }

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
                // A message box, not a notification: those are easy to miss or turned off, and without SnipHDR
                // Win+Shift+S quietly gives washed-out snips again.
                Dialogs.Show("Win+Shift+S isn't using SnipHDR anymore. Windows has a different app set for screen snips, "
                    + "often after a Windows or Snipping Tool update, so snips will be washed out again.\n\n"
                    + "Open Settings to choose SnipHDR again?", ProtocolRegistration.DefaultAppsSettingsUri, warning: true);
            }

            _isDefault = isDefault;
            if (_stateKnown)
                UpdateTrayIcon(NIM_MODIFY);
        }

        // "Use the Print Screen key to open screen capture": when it changes, Windows hooks PrtScn again, ahead of
        // SnipHDR, so SnipHDR hooks again too: now, and once more on the next tick in case Windows was slower.
        bool opensSnip = PrintScreenOpensSnip();
        if (opensSnip != _printScreenOpensSnip || _rehookOnNextTick)
        {
            bool changed = opensSnip != _printScreenOpensSnip;
            _printScreenOpensSnip = opensSnip;
            _rehookOnNextTick = changed && _stateKnown;
            if (_stateKnown)
                Rehook(changed ? $"Windows' Print Screen setting changed (PrtScn {(opensSnip ? "opens the snip overlay" : "saves the screen")})" : null);
        }

        _stateKnown = true;
    }

    /// <summary>
    /// Starts SnipHdr.Keys, which catches Print Screen while an administrator window is in front (see its Program).
    /// Windows only starts it once the installer has signed it; without it, SnipHDR's own hook and hotkeys still work
    /// everywhere else. Restarted if it stops, a few times at most.
    /// </summary>
    private void StartKeyHelper()
    {
        if ((_keyHelper is not null && !KeyHelperStopped()) || _keyHelperStarts >= 3)
            return;
        string path = Path.Combine(AppContext.BaseDirectory, "SnipHdr.Keys.exe");
        if (!File.Exists(path))
            return;

        _keyHelperStarts++;
        try
        {
            // Through the shell: Windows grants UI Access only to programs started that way.
            _keyHelper = Process.Start(new ProcessStartInfo(path, $"--parent {Environment.ProcessId}") { UseShellExecute = true });
            Program.Log("Print Screen over administrator windows: on (SnipHdr.Keys started)");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            _keyHelperStarts = 3; // won't start (not signed, or not in Program Files): don't keep trying
            Program.Log($"Print Screen over administrator windows: off, SnipHdr.Keys didn't start ({e.Message})");
        }
    }

    /// <summary>Asks GitHub for a newer release in the background; the answer arrives as WM_UPDATE_CHECKED.</summary>
    private void CheckForUpdates(bool manual)
    {
        if (Interlocked.Exchange(ref _checkingUpdates, 1) == 1)
            return;
        _lastUpdateCheck = DateTime.UtcNow;
        Task.Run(async () =>
        {
            try { _updateResult = (await UpdateCheck.NewerReleaseAsync(), null); }
            catch (Exception e) { _updateResult = (null, e.Message); }
            PostMessage(_window, WM_UPDATE_CHECKED, manual ? 1 : 0, IntPtr.Zero);
        });
    }

    /// <summary>
    /// Answers in a message box, never a notification (Windows drops those when SnipHDR's notifications are turned
    /// off). "Check for updates" always answers: a newer release, up to date, or GitHub not reachable. The automatic
    /// check speaks only when a newer release is out: each time SnipHDR starts, and when a newer one appears while it
    /// runs. The tray menu then also offers "Download SnipHDR x.y.z...".
    /// </summary>
    private void UpdateChecked((AvailableUpdate? Update, string? Error) result, bool manual)
    {
        if (result.Error is { } error)
        {
            Program.Log($"update check failed: {error}");
            if (manual)
                UpdateDialog($"SnipHDR couldn't reach GitHub to check for updates.\n\n{error}", null);
            else
                _lastUpdateCheck = DateTime.UtcNow - TimeSpan.FromDays(1) + TimeSpan.FromHours(1); // offline: try again in an hour

            return;
        }

        _update = result.Update;
        if (result.Update is not { } update)
        {
            Program.Log($"update check: {UpdateCheck.Current} is the latest");
            if (manual)
                UpdateDialog($"SnipHDR is up to date.\n\nYou have the latest version, {UpdateCheck.Current}.", null);
            return;
        }

        Program.Log($"update check: SnipHDR {update.Version} is available ({update.Page}); this is {UpdateCheck.Current}");
        if (!manual && _announcedUpdate == update.Version)
            return;
        _announcedUpdate = update.Version;
        UpdateDialog($"SnipHDR {update.Version} is available. You have {UpdateCheck.Current}.\n\n"
            + "Open the download page? Run the new installer to update; your settings are kept.", update);
    }

    private int _updateDialogOpen;

    /// <summary>
    /// A message box on its own thread, so the tray app (and its keyboard hook) keeps running while it's open. With
    /// an update: Yes opens its download page. One at a time.
    /// </summary>
    private void UpdateDialog(string text, AvailableUpdate? update)
    {
        if (Interlocked.Exchange(ref _updateDialogOpen, 1) == 1)
            return;
        new Thread(() =>
        {
            try
            {
                const uint MB_OK = 0x0, MB_YESNO = 0x4, MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000;
                const int IDYES = 6;
                int answer = MessageBox(IntPtr.Zero, text, "SnipHDR", (update is null ? MB_OK : MB_YESNO) | MB_ICONINFORMATION | MB_SETFOREGROUND | MB_TOPMOST);
                if (answer == IDYES && update is not null)
                    Process.Start(new ProcessStartInfo(update.Page) { UseShellExecute = true });
            }
            finally
            {
                Interlocked.Exchange(ref _updateDialogOpen, 0);
            }
        }) { IsBackground = true, Name = "Update dialog" }.Start();
    }

    private bool KeyHelperStopped()
    {
        try { return _keyHelper!.HasExited; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; } // can't tell: assume running
    }

    private static bool PrintScreenOpensSnip()
        => Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Keyboard", "PrintScreenKeyForSnippingEnabled", 0) is int on && on != 0;

    /// <summary>Re-installs the keyboard hook so SnipHDR sees Print Screen before Windows does again.</summary>
    private void Rehook(string? reason)
    {
        if (!_engaged)
            return;
        _hook?.Dispose();
        _hook = null;
        UpdateShortcuts();
        if (reason is not null)
            Program.Log($"keyboard hook renewed: {reason}");
    }

    /// <summary>
    /// While engaged, SnipHDR takes PrtScn, Win+PrtScn and Alt+PrtScn with its keyboard hook. Otherwise the hook is
    /// removed, so Windows handles them exactly as without SnipHDR.
    /// </summary>
    /// <remarks>
    /// PrtScn and Alt+PrtScn are also registered as hotkeys, for when an administrator window is in front: Windows
    /// doesn't pass keys to a non-admin hook then, but it still delivers hotkeys. When the hook takes a key it never
    /// reaches the hotkey, so nothing runs twice. Win+PrtScn can't be registered (Explorer owns it).
    /// </remarks>
    private void UpdateShortcuts()
    {
        if (_engaged)
        {
            _hook ??= new KeyboardHook(which =>
            {
                if (!_engaged)
                    return false;
                PostMessage(_window, WM_PRINTSCREEN, (IntPtr)(int)which, IntPtr.Zero);
                return true;
            });

            if (!_hotkeyPlain)
                _hotkeyPlain = RegisterHotKey(_window, HotkeyPrintScreen, MOD_NOREPEAT, VK_SNAPSHOT);
            if (!_hotkeyAlt)
                _hotkeyAlt = RegisterHotKey(_window, HotkeyAltPrintScreen, MOD_ALT | MOD_NOREPEAT, VK_SNAPSHOT);
            if ((!_hotkeyPlain || !_hotkeyAlt) && !_hotkeyFailureLogged)
            {
                _hotkeyFailureLogged = true;
                Program.Log($"hotkeys for admin windows: PrtScn {(_hotkeyPlain ? "ok" : "taken by another app")}, Alt+PrtScn {(_hotkeyAlt ? "ok" : "taken by another app")}");
            }
        }
        else
        {
            _hook?.Dispose();
            _hook = null;
            if (_hotkeyPlain)
                UnregisterHotKey(_window, HotkeyPrintScreen);
            if (_hotkeyAlt)
                UnregisterHotKey(_window, HotkeyAltPrintScreen);
            _hotkeyPlain = _hotkeyAlt = _hotkeyFailureLogged = false;
        }
    }

    private string ShortcutState => _engaged
        ? $"SnipHDR handles Win+Shift+S, PrtScn ({(_printScreenOpensSnip ? "snip overlay" : "whole screen")}), Win+PrtScn, Alt+PrtScn"
        : "Windows handles every shortcut";
    private string Tooltip => !_anyHdr ? "SnipHDR: HDR is off, so Windows takes screenshots as usual"
        : !_settings.Enabled ? "SnipHDR: off"
        : !_isDefault ? "SnipHDR: on, but Win+Shift+S isn't set to SnipHDR"
        : _settings.SaveHdrFiles != HdrFileFormats.None ? $"SnipHDR: on, fixing HDR screenshots and saving HDR {HdrSnipFile.Describe(_settings.SaveHdrFiles)}"
        : "SnipHDR: on, fixing HDR screenshots";

    private TrayState IconState => !_engaged ? TrayState.Off
        : _settings.SaveHdrFiles != HdrFileFormats.None ? TrayState.SavingHdr
        : TrayState.Fixing;

    /// <summary>
    /// SnipHDR's menu: the same from the tray icon, from a right-click in the Win+Shift+S overlay, and when SnipHDR is
    /// opened again from the Start menu (the ways in while the tray icon is hidden). The installed version is the
    /// last line.
    /// </summary>
    private IntPtr BuildMenu()
    {
        IntPtr menu = CreatePopupMenu();
        // With no display in HDR there is nothing to fix, so the switch is greyed out (and shown off); the choice
        // made while HDR was on comes back when HDR does.
        if (_anyHdr)
            Append(menu, Command.Enabled, "Apply SnipHDR Fix", isChecked: _settings.Enabled);
        else
            Append(menu, Command.Enabled, "Apply SnipHDR Fix (turn on HDR to use)", disabled: true);

        // "Save HDR File" > one tick per format; a file is saved for each format ticked.
        IntPtr formats = CreatePopupMenu();
        Append(formats, Command.HdrJxr, "JPEG XR\t.jxr", isChecked: _settings.SaveHdrFiles.HasFlag(HdrFileFormats.JpegXr));
        Append(formats, Command.HdrAvif, "AVIF\t.avif", isChecked: _settings.SaveHdrFiles.HasFlag(HdrFileFormats.Avif));
        Append(formats, Command.HdrPng, "PNG (HDR)\t HDR.png", isChecked: _settings.SaveHdrFiles.HasFlag(HdrFileFormats.Png));
        AppendMenu(menu, MF_POPUP | (_engaged ? 0 : MF_GRAYED), (UIntPtr)(nuint)formats, "Save HDR File");

        // With "Use the Print Screen key to open screen capture" on, PrtScn opens the overlay, which always saves.
        Append(menu, Command.PrintScreenSaves, _printScreenOpensSnip ? "PrtScn saves file (PrtScn opens the snip overlay)" : "PrtScn saves file",
            isChecked: _settings.PrintScreenSavesFile && !_printScreenOpensSnip, disabled: _printScreenOpensSnip);

        AppendMenu(menu, MF_SEPARATOR, 0, null);
        Append(menu, Command.Autostart, "Start with Windows", isChecked: Program.AutostartIsOn);
        Append(menu, Command.HideIcon, "Hide tray icon", isChecked: _settings.HideTrayIcon);
        Append(menu, Command.FixDefault, _isDefault ? "Set default screenshot tool..." : "Set default screenshot tool... (not SnipHDR)");
        AppendMenu(menu, MF_SEPARATOR, 0, null);

        if (_update is { } update)
            Append(menu, Command.DownloadUpdate, $"Download SnipHDR {update.Version}...");
        Append(menu, Command.CheckUpdatesNow, "Check for updates");
        Append(menu, Command.CheckUpdatesAtStartup, "Check for updates at startup", isChecked: _settings.CheckForUpdates);
        Append(menu, Command.Diagnostics, "Collect diagnostics...");
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        Append(menu, Command.Exit, "Exit");
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        Append(menu, Command.Version, $"SnipHDR {UpdateCheck.Current}", disabled: true);
        return menu;
    }

    /// <summary>The menu from the tray icon, or when SnipHDR is opened again (at the pointer).</summary>
    private void ShowMenu(int x, int y)
    {
        IntPtr menu = BuildMenu();
        SetForegroundWindow(_window);
        var command = (Command)TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, x, y, _window, IntPtr.Zero);
        PostMessage(_window, 0, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);
        RunCommand(command);
    }

    /// <summary>
    /// The menu over the Win+Shift+S overlay, on the overlay's thread and owned by its window. The choice runs on
    /// the tray app's thread, like a tray-menu choice; true (Exit) closes the overlay too.
    /// </summary>
    private bool ShowMenuOverOverlay(IntPtr owner, int x, int y)
    {
        IntPtr menu = BuildMenu();
        var command = (Command)TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, x, y, owner, IntPtr.Zero);
        DestroyMenu(menu);
        if (command != 0)
            PostMessage(_window, WM_MENU_COMMAND, (IntPtr)(int)command, IntPtr.Zero);
        return command == Command.Exit;
    }

    private void RunCommand(Command command)
    {
        switch (command)
        {
            case Command.Enabled when _anyHdr:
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
            case Command.PrintScreenSaves when !_printScreenOpensSnip:
                _settings.PrintScreenSavesFile = !_settings.PrintScreenSavesFile;
                _settings.Save();
                Program.Log($"PrtScn saves file: {(_settings.PrintScreenSavesFile ? "on" : "off")}");
                break;
            case Command.Autostart:
                Program.SetAutostart(!Program.AutostartIsOn);
                break;
            case Command.HideIcon:
                _settings.HideTrayIcon = !_settings.HideTrayIcon;
                _settings.Save();
                Program.Log($"tray icon {(_settings.HideTrayIcon ? "hidden" : "shown")}");
                if (_settings.HideTrayIcon)
                {
                    RemoveTrayIcon();
                    Dialogs.Show("SnipHDR keeps running without its tray icon.\n\n"
                        + "To open this menu again, right-click anywhere in the Win+Shift+S overlay, or open SnipHDR from the Start menu.");
                }
                else
                {
                    AddTrayIcon();
                }

                break;
            case Command.FixDefault:
                Process.Start(new ProcessStartInfo(ProtocolRegistration.DefaultAppsSettingsUri) { UseShellExecute = true });
                break;
            case Command.DownloadUpdate when _update is { } available:
                Process.Start(new ProcessStartInfo(available.Page) { UseShellExecute = true });
                break;
            case Command.CheckUpdatesNow:
                CheckForUpdates(manual: true);
                break;
            case Command.CheckUpdatesAtStartup:
                _settings.CheckForUpdates = !_settings.CheckForUpdates;
                _settings.Save();
                Program.Log($"update check at startup {(_settings.CheckForUpdates ? "on" : "off")}");
                break;
            case Command.Diagnostics:
                new Thread(CollectDiagnostics) { IsBackground = true, Name = "Diagnostics" }.Start();
                break;
            case Command.Exit:
                DestroyWindow(_window);
                break;
        }
    }

    /// <summary>Zips the logs, settings and a system report, shows the zip in Explorer, and says it's done.</summary>
    private static void CollectDiagnostics()
    {
        try
        {
            string zip = Diagnostics.Collect();
            Program.Log($"diagnostics saved: {zip}");
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{zip}\"") { UseShellExecute = true });
            Dialogs.Show($"Diagnostics collected.\n\nSaved {Path.GetFileName(zip)} in {Path.GetDirectoryName(zip)}.");
        }
        catch (Exception e)
        {
            Program.Log($"diagnostics failed: {e}");
            Dialogs.Show($"SnipHDR couldn't collect diagnostics.\n\n{e.Message}", warning: true);
        }
    }

    private static void Append(IntPtr menu, Command command, string text, bool isChecked = false, bool disabled = false)
        => AppendMenu(menu, (isChecked ? 0x8u : 0) | (disabled ? 0x3u : 0), (UIntPtr)(uint)command, text);

    // ----- tray icon -----

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;

    private void AddTrayIcon()
    {
        if (_settings.HideTrayIcon)
            return;
        UpdateTrayIcon(NIM_ADD);
        var data = NewIconData();
        data.uVersion = 4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    private void UpdateTrayIcon(uint action)
    {
        if (_settings.HideTrayIcon)
            return;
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
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint elapse, IntPtr callback);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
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
