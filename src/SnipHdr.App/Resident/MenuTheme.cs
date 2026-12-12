using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SnipHdr.App.Resident;

/// <summary>
/// Makes SnipHDR's menus follow Windows' app colour mode, dark or light, like the context menus of Windows' own apps.
/// Windows 11 already draws them with rounded corners and its current styling; what classic menus lack is dark mode.
/// </summary>
/// <remarks>
/// Uses uxtheme's SetPreferredAppMode and FlushMenuThemes (exported by ordinal only, 135 and 136, since Windows 10
/// 1903), as File Explorer, Notepad and other desktop apps do. If they're missing, menus simply stay light.
/// </remarks>
internal static class MenuTheme
{
    private const int ForceDark = 2, ForceLight = 3;

    /// <summary>Applies the current mode. Call at startup and whenever Windows' settings change.</summary>
    public static void Apply()
    {
        bool light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is not 0;
        try
        {
            SetPreferredAppMode(light ? ForceLight : ForceDark);
            FlushMenuThemes();
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
        }
    }

    [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] private static extern void FlushMenuThemes();
}
