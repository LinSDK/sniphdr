namespace SnipHdr.Core;

/// <summary>What SnipHDR does with an ms-screenclip link Windows hands it.</summary>
public enum ScreenClipRoute
{
    /// <summary>
    /// Open SnipHDR's snip overlay: Win+Shift+S, similar plain launches, and the Print Screen key when Windows'
    /// "Use the Print Screen key to open screen capture" is on (Windows then sends <c>source=PrintScreen</c>).
    /// </summary>
    Snip,

    /// <summary>Pass the link to Snipping Tool unchanged: recording, Text Extractor, delays, apps that want the snip back.</summary>
    Forward,
}

/// <summary>A parsed ms-screenclip link and where it should go.</summary>
/// <param name="Mode">The snip shape the link asks for, when it names one.</param>
/// <param name="Source">The link's source parameter (HotKey, PrintScreen, an app name), or empty.</param>
public sealed record ScreenClipRequest(ScreenClipRoute Route, SnipMode? Mode, string Source)
{
    public const string Scheme = "ms-screenclip";

    // Parameters a plain snip may carry; anything else is a feature SnipHDR doesn't do itself.
    private static readonly HashSet<string> SnipParameters = new(StringComparer.OrdinalIgnoreCase) { "source", "clippingMode", "user-agent" };

    /// <summary>
    /// Sources of Windows' other Snipping Tool shortcuts (Text Extractor, screen recording). They're Snipping Tool
    /// features, so they always go to Snipping Tool.
    /// </summary>
    public const string TextExtractorSource = "TextExtractorHotKey", ScreenRecorderSource = "ScreenRecorderHotKey";

    /// <summary>Opens Snipping Tool's overlay in screen-recording mode (checked on Snipping Tool 11.2608).</summary>
    public const string ScreenRecorderLink = Scheme + ":?type=recording";

    /// <summary>
    /// Routes a link. Windows sends <c>ms-screenclip:?source=HotKey</c> or <c>ms-screenclip:///?source=HotKey</c> for
    /// Win+Shift+S and <c>source=PrintScreen</c> for the Print Screen key. Links with a path (capture/video,
    /// capture/image with a redirect, edit, ...) or unknown parameters go to Snipping Tool.
    /// </summary>
    public static ScreenClipRequest Parse(string link)
    {
        var forward = new ScreenClipRequest(ScreenClipRoute.Forward, null, "");
        if (!link.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase))
            return forward;

        string rest = link[(Scheme.Length + 1)..];
        int question = rest.IndexOf('?');
        string path = (question >= 0 ? rest[..question] : rest).Trim('/');
        Dictionary<string, string> query = ParseQuery(question >= 0 ? rest[(question + 1)..] : "");
        string source = query.GetValueOrDefault("source", "");
        forward = forward with { Source = source };

        if (path.Length > 0 || query.Keys.Any(k => !SnipParameters.Contains(k))
            || source.Equals(TextExtractorSource, StringComparison.OrdinalIgnoreCase) || source.Equals(ScreenRecorderSource, StringComparison.OrdinalIgnoreCase))
            return forward;

        SnipMode? mode = null;
        if (query.TryGetValue("clippingMode", out string? clippingMode))
        {
            mode = clippingMode.ToLowerInvariant() switch
            {
                "rectangle" => SnipMode.Rectangle,
                "freeform" => SnipMode.Freeform,
                "window" => SnipMode.Window,
                "fullscreen" => SnipMode.FullScreen,
                _ => null,
            };
            if (mode is null)
                return forward;
        }

        return new ScreenClipRequest(ScreenClipRoute.Snip, mode, source);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=');
            string key = Uri.UnescapeDataString(equals >= 0 ? pair[..equals] : pair);
            string value = equals >= 0 ? Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' ')) : "";
            values[key] = value;
        }

        return values;
    }
}
