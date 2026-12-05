using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SnipHdr.Platform.Setup;

/// <summary>
/// Per-user registration that lets SnipHDR be chosen as the handler for ms-screenclip links,
/// which is how Windows launches Win+Shift+S (and PrtScn, when that setting is on).
/// </summary>
/// <remarks>
/// This only makes SnipHDR selectable. Windows protects the actual default choice, so the user
/// picks it in Settings; removing these keys hands ms-screenclip back to Snipping Tool.
/// </remarks>
public static class ProtocolRegistration
{
    public const string Protocol = "ms-screenclip";
    public const string AppName = "SnipHDR";
    private const string ProgId = "SnipHdr.ScreenClip";
    private const string CapabilitiesPath = @"Software\SnipHDR\Capabilities";

    /// <summary>Settings page listing SnipHDR's link types, where the user makes it the default.</summary>
    public const string DefaultAppsSettingsUri = "ms-settings:defaultapps?registeredAppUser=" + AppName;

    public static void Register(string handlerPath)
    {
        // The name and icon Windows shows when choosing the app for Win+Shift+S come from the ProgId's Application
        // key (and otherwise from the handler exe's description), so both say SnipHDR.
        string icon = $"\"{handlerPath}\",0";
        using (RegistryKey progId = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            progId.SetValue("", AppName);
            using (RegistryKey application = progId.CreateSubKey("Application"))
            {
                application.SetValue("ApplicationName", AppName);
                application.SetValue("ApplicationDescription", Description);
                application.SetValue("ApplicationIcon", icon);
                application.SetValue("ApplicationCompany", AppName);
            }

            using (RegistryKey defaultIcon = progId.CreateSubKey("DefaultIcon"))
                defaultIcon.SetValue("", icon);
            using RegistryKey command = progId.CreateSubKey(@"shell\open\command");
            command.SetValue("", $"\"{handlerPath}\" \"%1\"");
        }

        using (RegistryKey capabilities = Registry.CurrentUser.CreateSubKey(CapabilitiesPath))
        {
            capabilities.SetValue("ApplicationName", AppName);
            capabilities.SetValue("ApplicationDescription", Description);
            capabilities.SetValue("ApplicationIcon", icon);
            using RegistryKey urls = capabilities.CreateSubKey("URLAssociations");
            urls.SetValue(Protocol, ProgId);
        }

        using (RegistryKey registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue(AppName, CapabilitiesPath);

        NotifyAssociationsChanged();
    }

    private const string Description = "Fixes Snipping Tool's HDR screenshots: same shortcuts, correct colours";

    /// <summary>
    /// Removes SnipHDR's registration. If SnipHDR is still the chosen app for Win+Shift+S, Windows' record of that
    /// choice is removed too, so Windows falls back to the choice before it (Snipping Tool) instead of pointing at
    /// an app that is gone. Returns a note on what happened to the choice, for the log.
    /// </summary>
    public static string Unregister()
    {
        string choice = ReleaseChoice();
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProgId}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\SnipHDR", throwOnMissingSubKey: false);
        using (RegistryKey? registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue(AppName, throwOnMissingValue: false);

        NotifyAssociationsChanged();
        return choice;
    }

    private static string ReleaseChoice()
    {
        string root = $@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{Protocol}";
        var released = new List<string>();
        foreach (string key in new[] { "UserChoiceLatest", "UserChoice" })
        {
            using (RegistryKey? choice = Registry.CurrentUser.OpenSubKey($@"{root}\{key}"))
            {
                string? progId = choice?.GetValue("ProgId") as string
                    ?? (choice?.OpenSubKey("ProgId")?.GetValue("ProgId") as string);
                if (progId != ProgId)
                    continue;
            }

            try
            {
                Registry.CurrentUser.DeleteSubKeyTree($@"{root}\{key}", throwOnMissingSubKey: false);
                released.Add(key);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                released.Add($"{key} (could not remove: {e.Message})");
            }
        }

        return released.Count == 0 ? "SnipHDR was not the chosen app" : "removed SnipHDR as the chosen app: " + string.Join(", ", released);
    }

    /// <summary>The ProgId Windows currently uses for ms-screenclip, e.g. SnipHDR's or Snipping Tool's AppX id.</summary>
    public static string? CurrentDefaultProgId()
    {
        // Newer builds record the choice in UserChoiceLatest\ProgId and leave the old UserChoice stale.
        string root = $@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{Protocol}";
        using RegistryKey? latest = Registry.CurrentUser.OpenSubKey($@"{root}\UserChoiceLatest\ProgId");
        if (latest?.GetValue("ProgId") is string current)
            return current;
        using RegistryKey? choice = Registry.CurrentUser.OpenSubKey($@"{root}\UserChoice");
        return choice?.GetValue("ProgId") as string;
    }

    public static bool IsDefault => CurrentDefaultProgId() == ProgId;

    private static void NotifyAssociationsChanged() => SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);

    private const int SHCNE_ASSOCCHANGED = 0x08000000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
