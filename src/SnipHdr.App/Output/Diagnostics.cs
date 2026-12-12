using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Microsoft.Win32;
using SnipHdr.Platform.Displays;
using SnipHdr.Platform.Setup;

namespace SnipHdr.App.Output;

/// <summary>
/// "Collect diagnostics...": one zip with what's needed to look into a problem report. SnipHDR's logs and settings,
/// plus a system.txt with Windows, display, GPU and Snipping Tool details, the shortcut settings, and which apps that
/// commonly use Print Screen are running. No screenshots or screen contents.
/// </summary>
internal static class Diagnostics
{
    // Apps that also take Print Screen or Win+Shift+T, or capture the screen.
    private static readonly string[] KnownConflicts =
    [
        "ShareX", "Greenshot", "Lightshot", "Snagit32", "SnagitEditor", "Flameshot", "PicPick", "Screenpresso", "Gyazo",
        "PowerToys", "PowerToys.PowerOCR", "PowerToys.KeyboardManagerEngine", "AutoHotkey", "AutoHotkey64", "AutoHotkey64_UIA",
        "AutoHotkeyU64", "GameBar", "XboxGameBar", "NVIDIA Share", "RadeonSoftware", "Steam", "obs64", "Discord",
    ];

    /// <summary>Writes the zip to %LOCALAPPDATA%\SnipHDR\Diagnostics and returns its path.</summary>
    public static string Collect()
    {
        string folder = Path.Combine(AppSettings.Folder, "Diagnostics");
        Directory.CreateDirectory(folder);
        string zipPath = Path.Combine(folder, $"SnipHDR-diagnostics-{DateTime.Now:yyyy-MM-dd-HHmmss}.zip");

        using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (string name in new[] { "app.log", "app.log.old", "handler.log", "settings.json" })
            {
                string path = Path.Combine(AppSettings.Folder, name);
                if (!File.Exists(path))
                    continue;

                // The logs are open for writing; read them shared.
                using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using Stream entry = zip.CreateEntry(name).Open();
                source.CopyTo(entry);
            }

            using var writer = new StreamWriter(zip.CreateEntry("system.txt").Open(), new UTF8Encoding(false));
            writer.Write(SystemReport());
        }

        return zipPath;
    }

    private static string SystemReport()
    {
        var report = new StringBuilder();
        void Line(string label, object? value) => report.AppendLine($"{label}: {value}");
        string Safe(Func<object?> read)
        {
            try
            {
                return read()?.ToString() ?? "(none)";
            }
            catch (Exception e)
            {
                return $"(couldn't read: {e.Message})";
            }
        }

        const string currentVersion = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        Line("Collected", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
        Line("SnipHDR", Resident.UpdateCheck.Current);
        Line("Windows", Safe(() => $"{Registry.GetValue(currentVersion, "DisplayVersion", "")} build {Registry.GetValue(currentVersion, "CurrentBuild", "")}.{Registry.GetValue(currentVersion, "UBR", "")} ({Environment.OSVersion.Version})"));
        Line("Snipping Tool", Safe(SnippingToolVersion));
        Line("Win+Shift+S default app", Safe(() => ProtocolRegistration.IsDefault ? "SnipHDR" : ProtocolRegistration.CurrentDefaultProgId() ?? "unset"));
        Line("Use the Print Screen key to open screen capture", Safe(() => Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Keyboard", "PrintScreenKeyForSnippingEnabled", 0) is int on && on != 0 ? "on" : "off"));
        Line("SnipHDR notifications", Safe(() => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\SnipHDR", "Enabled", 1) is 0 ? "turned off" : "on"));
        Line("Auto HDR and other DirectX settings", Safe(() => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings", null)));
        Line("Dark mode (apps)", Safe(() => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0 ? "on" : "off"));

        report.AppendLine().AppendLine("Displays:");
        report.AppendLine(Safe(() =>
        {
            IReadOnlyList<MonitorInfo> monitors = Monitors.GetAll();
            var lines = new StringBuilder();
            foreach (DisplayInfo display in DisplayConfig.GetActiveDisplays())
            {
                MonitorInfo? monitor = monitors.FirstOrDefault(m => m.GdiDeviceName == display.GdiDeviceName);
                lines.AppendLine($"  {display.FriendlyName} ({display.GdiDeviceName}){(monitor?.IsPrimary == true ? ", primary" : "")}: "
                    + $"{(monitor is null ? "?" : $"{monitor.Bounds.Width}x{monitor.Bounds.Height} at {monitor.Scale:P0}")}, "
                    + $"{display.ColorMode}, HDR supported {display.HdrSupported}, {display.BitsPerColorChannel} bpc, SDR white {display.SdrWhiteNits:0} nits");
            }

            return lines.ToString().TrimEnd();
        }));

        report.AppendLine().AppendLine("Graphics:");
        report.AppendLine(Safe(GraphicsAdapters));

        report.AppendLine().AppendLine("Running apps that also use Print Screen or capture the screen:");
        report.AppendLine(Safe(() =>
        {
            string[] running = KnownConflicts.Where(name => Process.GetProcessesByName(name).Length > 0).ToArray();
            return running.Length == 0 ? "  (none of the known ones)" : "  " + string.Join(", ", running);
        }));

        return report.ToString();
    }

    private static string? SnippingToolVersion()
    {
        var packages = new Windows.Management.Deployment.PackageManager().FindPackagesForUser("", "Microsoft.ScreenSketch_8wekyb3d8bbwe");
        Windows.ApplicationModel.Package? package = packages.FirstOrDefault();
        if (package is null)
            return "not installed";
        Windows.ApplicationModel.PackageVersion v = package.Id.Version;
        return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
    }

    private static string GraphicsAdapters()
    {
        const string displayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        using RegistryKey? root = Registry.LocalMachine.OpenSubKey(displayClass);
        if (root is null)
            return "  (unknown)";

        var lines = new StringBuilder();
        foreach (string name in root.GetSubKeyNames().Where(n => n.All(char.IsDigit)))
        {
            using RegistryKey? adapter = root.OpenSubKey(name);
            if (adapter?.GetValue("DriverDesc") is string description)
                lines.AppendLine($"  {description}, driver {adapter.GetValue("DriverVersion")} ({adapter.GetValue("DriverDate")})");
        }

        return lines.Length == 0 ? "  (unknown)" : lines.ToString().TrimEnd();
    }
}
