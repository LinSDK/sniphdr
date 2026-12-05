using System.Runtime.InteropServices;
using Microsoft.Win32;
using SnipHdr.Core;

namespace SnipHdr.App.Output;

/// <summary>Pictures\Screenshots, and Explorer's numbering for Win+PrtScn files there.</summary>
internal static class ScreenshotFolder
{
    private static readonly Guid FolderIdScreenshots = new("b7bede81-df94-4682-a7d8-57a52620b86f");
    private const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    private static readonly object NumberGate = new();

    /// <summary>The user's Screenshots folder (it can be moved, so ask the shell), created if missing.</summary>
    public static string Path
    {
        get
        {
            string folder;
            if (SHGetKnownFolderPath(FolderIdScreenshots, 0x8000 /* KF_FLAG_CREATE */, IntPtr.Zero, out IntPtr text) == 0)
            {
                folder = Marshal.PtrToStringUni(text)!;
                Marshal.FreeCoTaskMem(text);
            }
            else
            {
                folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            }

            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    /// <summary>Saves a snip under Snipping Tool's name, e.g. "Screenshot 2026-12-05 013528.png".</summary>
    public static string SaveSnip(byte[] png, DateTime time)
    {
        string folder = Path;
        string file = System.IO.Path.Combine(folder, ScreenshotNames.ForSnip(time, name => File.Exists(System.IO.Path.Combine(folder, name))));
        File.WriteAllBytes(file, png);
        return file;
    }

    /// <summary>Saves a Win+PrtScn screenshot as "Screenshot (N).png", continuing Explorer's own count.</summary>
    public static string SaveNumbered(byte[] png)
    {
        lock (NumberGate)
        {
            string folder = Path;
            using RegistryKey explorer = Registry.CurrentUser.CreateSubKey(ExplorerKey);
            int index = explorer.GetValue("ScreenshotIndex") is int stored ? stored : 1;
            (string name, int next) = ScreenshotNames.Numbered(index, n => File.Exists(System.IO.Path.Combine(folder, n)));
            string file = System.IO.Path.Combine(folder, name);
            File.WriteAllBytes(file, png);
            explorer.SetValue("ScreenshotIndex", next, RegistryValueKind.DWord);
            return file;
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}
