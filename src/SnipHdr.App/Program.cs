using System.Diagnostics;
using System.Runtime.InteropServices;
using SnipHdr.App.Overlay;
using SnipHdr.Core;
using SnipHdr.Platform.Capture;
using SnipHdr.Platform.Windows;
using SnipHdr.App.Resident;

namespace SnipHdr.App;

/// <summary>
/// SnipHDR.exe: the tray app by default (--resident, optionally --uri &lt;ms-screenclip link&gt;), or one job from the
/// command line: --snip [--mode Rectangle|Window|FullScreen|Freeform] [--wgc], --screenshot [--flash],
/// --preview &lt;folder&gt;, --verify-overlay. Setup: --install &lt;handler exe&gt; [--quiet: don't open Settings], --autostart on|off, --uninstall. Diagnostics: --check-update, --collect-diagnostics. Build: --write-icon &lt;path.ico&gt;.
/// </summary>
internal static class Program
{
    private static string DataFolder => AppSettings.Folder;
    private static readonly object LogGate = new();

    [STAThread]
    private static int Main(string[] args)
    {
        AttachConsole(-1); // print to the terminal when started from one
        bool graphicsCapture = args.Contains("--wgc");
        try
        {
            if (args.Contains("--verify-overlay"))
                return VerifyOverlay(graphicsCapture);
            if (OptionValue(args, "--preview") is { } previewFolder)
                return Preview(previewFolder);

            if (args.Contains("--snip"))
            {
                SnipMode? mode = Enum.TryParse(OptionValue(args, "--mode"), ignoreCase: true, out SnipMode parsed) ? parsed : null;
                return SnipJobs.Snip(AppSettings.Load(), mode, graphicsCapture);
            }

            if (OptionValue(args, "--install") is { } handlerPath)
                return Install(handlerPath, openSettings: !args.Contains("--quiet"));
            if (OptionValue(args, "--autostart") is { } autostart)
                return SetAutostart(autostart == "on");
            if (OptionValue(args, "--write-icon") is { } iconPath)
            {
                AppIcon.WriteIco(iconPath);
                return 0;
            }
            if (args.Contains("--uninstall"))
                return Uninstall();
            if (args.Contains("--collect-diagnostics"))
            {
                Log($"diagnostics saved: {Output.Diagnostics.Collect()}");
                return 0;
            }

            if (args.Contains("--check-update"))
            {
                AvailableUpdate? update = UpdateCheck.NewerReleaseAsync().GetAwaiter().GetResult();
                Log(update is null ? $"update check: {UpdateCheck.Current} is the latest" : $"update check: SnipHDR {update.Version} is available ({update.Page}); this is {UpdateCheck.Current}");
                return update is null ? 0 : 10;
            }

            // Opens Snipping Tool's own overlay (for side-by-side comparisons), whatever the default handler is.
            if (OptionValue(args, "--forward") is { } link)
                return SnipJobs.ForwardToSnippingTool(link) ? 0 : 3;

            if (args.Contains("--screenshot"))
                return SnipJobs.Screenshot(flash: args.Contains("--flash"), "command line");

            // Default: the tray app. --uri carries the link when the handler had to start it.
            return new ResidentApp().Run(OptionValue(args, "--uri"));
        }
        catch (Exception e)
        {
            Log($"failed: {e}");
            return 1;
        }
    }

    /// <summary>
    /// Shows the frozen frame with no dimming or toolbar, captures the screen again, and checks the
    /// overlay reproduced every captured value exactly.
    /// </summary>
    private static int VerifyOverlay(bool graphicsCapture)
    {
        IReadOnlyList<MonitorCapture> before = ScreenSnapshot.CaptureAll(graphicsCapture, Log);
        bool allExact = true;
        var options = new OverlayOptions
        {
            PlainFrame = true,
            WhenShown = () =>
            {
                foreach (MonitorCapture original in before)
                {
                    CapturedFrame shown = DesktopDuplication.Capture(original.Monitor.GdiDeviceName, TimeSpan.FromSeconds(2));
                    long same = CountEqualPixels(original.Frame, shown);
                    long total = (long)original.Frame.Width * original.Frame.Height;
                    allExact &= same == total;
                    Log($"{original.Monitor.GdiDeviceName} ({(original.IsHdr ? "HDR" : "SDR")}): overlay matches capture on {same:N0} of {total:N0} pixels ({(double)same / total:P4})");
                }
            },
        };

        using (var session = new SnipSession(before, [], SnipMode.Rectangle, options))
            session.Run();
        return allExact ? 0 : 4;
    }

    /// <summary>
    /// Saves what the overlay would show, in each toolbar state, as ordinary PNGs (converted the same way
    /// as snips), without putting anything on screen.
    /// </summary>
    private static int Preview(string folder)
    {
        Directory.CreateDirectory(folder);
        IReadOnlyList<MonitorCapture> captures = ScreenSnapshot.CaptureAll(false, Log);
        using var session = new SnipSession(captures, [], SnipMode.Rectangle);
        // Same drags as the reference captures of Snipping Tool (4K desktop coordinates).
        System.Numerics.Vector2[] rectangleDrag = [new(2600, 900), new(3300, 1500)];
        System.Numerics.Vector2[] freeformDrag = Enumerable.Range(0, 61)
            .Select(s => s / 60.0 * 2 * Math.PI * 0.9)
            .Select(a => new System.Numerics.Vector2((int)(2900 + 350 * Math.Cos(a)), (int)(1200 + 250 * Math.Sin(a))))
            .ToArray();
        foreach ((string name, SnipMode mode, bool menu, System.Numerics.Vector2[]? drag) in new (string, SnipMode, bool, System.Numerics.Vector2[]?)[]
        {
            ("preview", SnipMode.Rectangle, false, null),
            ("preview_menu", SnipMode.Rectangle, true, null),
            ("preview_window", SnipMode.Window, false, null),
            ("preview_drag", SnipMode.Rectangle, false, rectangleDrag),
            ("preview_freeform", SnipMode.Freeform, false, freeformDrag),
        })
        {
            (MonitorCapture capture, byte[] pixels) = session.RenderPreview(mode, menu, drag: drag);
            SavePreview(folder, name, capture, pixels);
        }

        // Colour picker, with the pointer where the reference captures of Snipping Tool had it.
        foreach ((string name, int zoom, bool formatMenu) in new[] { ("preview_picker", 0, false), ("preview_picker_zoom", 1, false), ("preview_picker_menu", 0, true) })
        {
            (MonitorCapture capture, byte[] pixels) = session.RenderPreview(SnipMode.Rectangle, false, picker: new System.Numerics.Vector2(3300, 1700), zoomSteps: zoom, formatMenu: formatMenu);
            SavePreview(folder, name, capture, pixels);
        }

        PngEncoder.WriteBgra(Path.Combine(folder, "preview_source.png"), captures[0].Frame.Width, captures[0].Frame.Height,
            SnipComposer.Compose([captures[0].ToMonitorImage()], captures[0].ToMonitorImage().Bounds));
        return 0;
    }

    private static void SavePreview(string folder, string name, MonitorCapture capture, byte[] pixels)
    {
        {
            MonitorImage shown = capture.ToFrameImage() with { Pixels = pixels };
            byte[] bgra = SnipComposer.Compose([shown], shown.Bounds);
            string path = Path.Combine(folder, name + ".png");
            PngEncoder.WriteBgra(path, shown.Bounds.Width, shown.Bounds.Height, bgra);
            Log($"preview saved: {path}");
        }
    }

    /// <summary>
    /// Makes SnipHDR selectable for Win+Shift+S (per user) and opens Settings, where the user picks it as the default:
    /// Windows doesn't let apps set that choice themselves.
    /// </summary>
    private static int Install(string handlerPath, bool openSettings)
    {
        handlerPath = Path.GetFullPath(handlerPath);
        if (!File.Exists(handlerPath))
        {
            Log($"install: handler not found at {handlerPath}");
            return 1;
        }

        SnipHdr.Platform.Setup.ProtocolRegistration.Register(handlerPath);
        using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\SnipHDR"))
            key.SetValue("AppPath", Environment.ProcessPath!);
        Log($"install: handler {handlerPath} registered; choose SnipHDR in Settings to make Win+Shift+S use it");
        if (openSettings)
            Process.Start(new ProcessStartInfo(SnipHdr.Platform.Setup.ProtocolRegistration.DefaultAppsSettingsUri) { UseShellExecute = true });
        return 0;
    }

    /// <summary>Whether the tray app starts at sign-in for this user (the Run key names SnipHDR).</summary>
    internal static bool AutostartIsOn
    {
        get
        {
            using Microsoft.Win32.RegistryKey? run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            return run?.GetValue("SnipHDR") is string;
        }
    }

    /// <summary>
    /// Start (or stop starting) the tray app at sign-in, for this user: the installer's "Start SnipHDR when I sign
    /// in" (run as the user) and the tray menu's "Start with Windows".
    /// </summary>
    internal static int SetAutostart(bool on)
    {
        using Microsoft.Win32.RegistryKey run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (on)
            run.SetValue("SnipHDR", $"\"{Environment.ProcessPath}\" --resident");
        else
            run.DeleteValue("SnipHDR", throwOnMissingValue: false);
        Log($"autostart {(on ? "on" : "off")}");
        return 0;
    }

    /// <summary>
    /// Back to stock: stops the tray app, removes every per-user key SnipHDR made (link handler, notification
    /// identity, autostart, app path), so Win+Shift+S goes to Snipping Tool again. Settings and logs stay in
    /// %LOCALAPPDATA%\SnipHDR for the user to delete.
    /// </summary>
    private static int Uninstall()
    {
        foreach (Process other in Process.GetProcessesByName("SnipHDR").Concat(Process.GetProcessesByName("SnipHdr.Keys")).Where(p => p.Id != Environment.ProcessId))
        {
            try { other.Kill(); other.WaitForExit(3000); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }

        string choice = SnipHdr.Platform.Setup.ProtocolRegistration.Unregister(); // also removes Software\SnipHDR (app path)
        SnipHdr.App.Output.Notifications.Unregister();
        using (Microsoft.Win32.RegistryKey? run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true))
            run?.DeleteValue("SnipHDR", throwOnMissingValue: false);
        Log($"uninstall: done; {choice}; ms-screenclip default is now {SnipHdr.Platform.Setup.ProtocolRegistration.CurrentDefaultProgId() ?? "(Windows default: Snipping Tool)"}");
        return 0;
    }

    private static long CountEqualPixels(CapturedFrame a, CapturedFrame b)
    {
        if (a.Format != b.Format || a.Width != b.Width || a.Height != b.Height)
            return 0;

        int bpp = a.BytesPerPixel;
        long same = 0;
        for (int i = 0; i < a.Pixels.Length; i += bpp)
        {
            // Compare colour only; DWM's alpha channel carries nothing visible.
            if (a.Pixels.AsSpan(i, bpp - bpp / 4).SequenceEqual(b.Pixels.AsSpan(i, bpp - bpp / 4)))
                same++;
        }

        return same;
    }

    internal static void Log(string line)
    {
        string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}";
        Console.Error.WriteLine(text);
        lock (LogGate)
        {
            try
            {
                Directory.CreateDirectory(DataFolder);
                string path = Path.Combine(DataFolder, "app.log");
                if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
                    File.Move(path, path + ".old", overwrite: true); // keep the log from growing forever
                File.AppendAllText(path, text + Environment.NewLine);
            }
            catch (IOException)
            {
            }
        }
    }

    private static string? OptionValue(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
