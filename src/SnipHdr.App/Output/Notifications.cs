using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace SnipHdr.App.Output;

/// <summary>
/// Windows notifications sent as "SnipHDR" (never posing as Snipping Tool). Clicking one opens a link, so no
/// COM activator is needed: a snip's notification opens it in Snipping Tool's editor.
/// </summary>
internal static class Notifications
{
    public const string AppId = "SnipHDR";
    private static bool _registered;

    /// <summary>Per-user registration that gives notifications SnipHDR's name and logo. Removed with the rest of SnipHDR's keys.</summary>
    private static void EnsureRegistered()
    {
        if (_registered)
            return;
        using RegistryKey key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}");
        key.SetValue("DisplayName", "SnipHDR");
        key.SetValue("IconUri", AppIcon.WriteLogo());
        _registered = true;
    }

    public static void Unregister() => Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\AppUserModelId\{AppId}", throwOnMissingSubKey: false);

    /// <summary>Snipping Tool's "Snip copied to clipboard" notification, with the snip as its picture.</summary>
    public static void SnipCopied(string imagePath, bool saved)
    {
        string editor = "ms-screensketch:edit?source=SnipHDR&isTemporary=" + (saved ? "false" : "true")
            + "&filePath=" + Uri.EscapeDataString(imagePath);
        string xml = $"""
            <toast launch="{Escape(editor)}" activationType="protocol">
              <visual>
                <binding template="ToastGeneric">
                  <text>Snip copied to clipboard</text>
                  <text>Select here to mark up and share.</text>
                  <image src="{Escape(new Uri(imagePath).AbsoluteUri)}"/>
                </binding>
              </visual>
              <audio silent="true"/>
            </toast>
            """;
        Show(xml, "snip");
    }

    /// <summary>A plain notification whose click opens <paramref name="link"/>, if given.</summary>
    public static void Message(string title, string body, string? link = null, string tag = "message")
    {
        string launch = link is null ? "" : $" launch=\"{Escape(link)}\" activationType=\"protocol\"";
        Show($"""
            <toast{launch}>
              <visual><binding template="ToastGeneric"><text>{Escape(title)}</text><text>{Escape(body)}</text></binding></visual>
            </toast>
            """, tag);
    }

    private static void Show(string xml, string tag)
    {
        try
        {
            EnsureRegistered();
            var document = new XmlDocument();
            document.LoadXml(xml);
            ToastNotificationManager.CreateToastNotifier(AppId).Show(new ToastNotification(document) { Tag = tag + Environment.TickCount64 });
        }
        catch (Exception e)
        {
            Program.Log($"notification failed: {e.Message}");
        }
    }

    private static string Escape(string text) => SecurityElement.Escape(text);
}
