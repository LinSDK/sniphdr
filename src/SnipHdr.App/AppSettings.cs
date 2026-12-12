using System.Text.Json;
using System.Text.Json.Serialization;
using SnipHdr.App.Output;
using SnipHdr.Core;

namespace SnipHdr.App;

/// <summary>SnipHDR's preferences, kept in %LOCALAPPDATA%\SnipHDR\settings.json.</summary>
internal sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static readonly object Gate = new();

    /// <summary>The snip shape last used; the overlay opens with it, like Snipping Tool's.</summary>
    public SnipMode LastMode { get; set; } = SnipMode.Rectangle;

    /// <summary>The colour picker's last format.</summary>
    public ColorFormat PickerFormat { get; set; } = ColorFormat.Hex;

    /// <summary>
    /// SnipHDR's only switch. On: while any display has HDR on, SnipHDR handles Win+Shift+S, PrtScn, Win+PrtScn and
    /// Alt+PrtScn, saving and notifying like Windows. Off, or with HDR off: every shortcut is Windows' own again.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// While SnipHDR is fixing HDR screenshots, also save each one as an HDR file next to the PNG, once per format
    /// ticked, keeping the brightness above SDR white that the PNG can't hold.
    /// </summary>
    public HdrFileFormats SaveHdrFiles { get; set; }

    /// <summary>
    /// PrtScn (when it takes the whole screen) also saves a file in Pictures\Screenshots, named and announced like a
    /// Win+Shift+S snip. Off by default: PrtScn copies to the clipboard only, as in Windows.
    /// </summary>
    public bool PrintScreenSavesFile { get; set; }

    /// <summary>
    /// No icon in the notification area. The menu is then reached by right-clicking in the Win+Shift+S overlay, or
    /// by opening SnipHDR again from the Start menu.
    /// </summary>
    public bool HideTrayIcon { get; set; }

    /// <summary>
    /// Check GitHub for a newer release each time SnipHDR starts (and daily while it runs), with a notification when
    /// one is out. Tray menu: "Check for updates at startup".
    /// </summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Settings from before "Save HDR file" had formats: "also save HDR AVIF" on becomes JPEG XR.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SaveHdrAvif
    {
        get => false;
        set
        {
            if (value)
                SaveHdrFiles |= HdrFileFormats.JpegXr;
        }
    }

    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnipHDR");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Program.Log($"settings unreadable, using defaults: {e.Message}");
            }

            return new AppSettings();
        }
    }

    public void Save()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string temporary = FilePath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
                File.Move(temporary, FilePath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Program.Log($"settings not saved: {e.Message}");
            }
        }
    }
}
