using System.Diagnostics;
using SnipHdr.App.Output;
using SnipHdr.App.Overlay;
using SnipHdr.Core;
using SnipHdr.Platform.Capture;
using SnipHdr.Platform.Windows;
using Windows.System;

namespace SnipHdr.App;

/// <summary>The things a shortcut can ask for: a snip, a silent screenshot of every screen, or the active window.</summary>
internal static class SnipJobs
{
    public const string SnippingToolFamily = "Microsoft.ScreenSketch_8wekyb3d8bbwe";

    private static int _textExtractorWarned;

    /// <summary>Shows the snip overlay; the result goes to the clipboard, Pictures\Screenshots and a notification.</summary>
    /// <returns>0 snipped or picked, 2 cancelled, 3+ failures (for the command line).</returns>
    /// <param name="contextMenu">Right-click in the overlay: shows the tray menu there (see <see cref="OverlayOptions.ContextMenu"/>).</param>
    public static int Snip(AppSettings settings, SnipMode? mode = null, bool graphicsCapture = false, Func<IntPtr, int, int, bool>? contextMenu = null)
    {
        long started = Stopwatch.GetTimestamp();
        IReadOnlyList<MonitorCapture> captures = ScreenSnapshot.CaptureAll(graphicsCapture, Program.Log);
        IReadOnlyList<SnipWindow> windows = WindowList.GetVisibleWindows();
        LogCaptures(captures, $"captured {captures.Count} monitor(s) and {windows.Count} windows", started);

        SnipOutcome outcome;
        double built = 0, shown = 0;
        var options = new OverlayOptions
        {
            PickerFormat = settings.PickerFormat,
            Shown = () => shown = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            ContextMenu = contextMenu,
        };
        using (var session = new SnipSession(captures, windows, mode ?? settings.LastMode, options))
        {
            built = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            outcome = session.Run();
            Program.Log($"overlay: built at {built:0} ms, on screen at {shown:0} ms after the request");
            if (session.Mode != settings.LastMode || session.PickerFormat != settings.PickerFormat)
            {
                settings.LastMode = session.Mode;
                settings.PickerFormat = session.PickerFormat;
                settings.Save();
            }
        }

        switch (outcome.Kind)
        {
            case SnipOutcomeKind.Cancelled:
                Program.Log("cancelled");
                return 2;

            case SnipOutcomeKind.ColorPicked:
                bool copied = ClipboardWriter.SetText(outcome.Text!);
                Program.Log($"picked {outcome.Text} at {outcome.Area.Left},{outcome.Area.Top}; copied to clipboard: {copied}");
                return copied ? 0 : 5;

            case SnipOutcomeKind.HandOff:
                // Recording opens Snipping Tool's overlay straight in recording mode. Text Extractor has no link of its
                // own, so Snipping Tool's overlay opens and SnipHDR presses its Text Extractor button (see
                // SnippingToolButtons). Drawing: Snipping Tool's overlay opens.
                string link = outcome.Tool == HandOffTool.Record ? ScreenClipRequest.ScreenRecorderLink : "ms-screenclip:?source=SnipHDR";
                bool launched = ForwardToSnippingTool(link);
                Program.Log($"handed {outcome.Tool} to Snipping Tool ({link}): {launched}");
                if (launched && outcome.Tool == HandOffTool.TextExtractor)
                {
                    string result = SnippingToolButtons.OpenTextExtractor();
                    Program.Log($"Snipping Tool's Text Extractor: {result}");
                    if (!result.StartsWith("on", StringComparison.Ordinal) && Interlocked.Exchange(ref _textExtractorWarned, 1) == 0)
                    {
                        // Once per run: most likely a Snipping Tool update changed its overlay.
                        Dialogs.Show("SnipHDR couldn't switch Snipping Tool to Text Extractor. Snipping Tool may have changed in an update.\n\n"
                            + "For now, click the Text extractor button in Snipping Tool's toolbar. A newer SnipHDR may fix this: "
                            + "right-click the SnipHDR icon and choose Check for updates.", warning: true);
                    }
                }
                return launched ? 0 : 3;
        }

        long composing = Stopwatch.GetTimestamp();
        byte[] pixels = SnipComposer.Compose(captures.Select(c => c.ToMonitorImage()).ToList(), outcome.Area, outcome.Outline);
        byte[] png = PngEncoder.EncodeBgra(outcome.Area.Width, outcome.Area.Height, pixels);
        bool onClipboard = ClipboardWriter.SetImage(outcome.Area.Width, outcome.Area.Height, pixels, png);

        string path = ScreenshotFolder.SaveSnip(png, DateTime.Now);
        Notifications.SnipCopied(path, saved: true);
        Program.Log($"{outcome.Mode} snip {outcome.Area}: clipboard {onClipboard}, saved {path} in {Stopwatch.GetElapsedTime(composing).TotalMilliseconds:0} ms{Repaired(captures)}");
        if (settings.SaveHdrFiles != HdrFileFormats.None)
            HdrSnipFile.Save(captures, outcome.Area, path, settings.SaveHdrFiles); // after the PNG, so the snip is never slower
        return onClipboard ? 0 : 5;
    }

    /// <summary>
    /// Every screen to the clipboard, and a file as <paramref name="save"/> says: "Screenshot (N).png" like Win+PrtScn,
    /// a dated file with the "Snip copied" notification like Win+Shift+S, or none (PrtScn's default, as in Windows).
    /// <paramref name="flash"/> dims the screen briefly afterwards, as Windows does for Win+PrtScn. HDR files are saved
    /// only along with a file.
    /// </summary>
    public static int Screenshot(bool flash, string trigger, HdrFileFormats hdrFiles = HdrFileFormats.None, ScreenshotSave save = ScreenshotSave.Numbered)
    {
        long started = Stopwatch.GetTimestamp();
        IReadOnlyList<MonitorCapture> captures = ScreenSnapshot.CaptureAll(false, Program.Log);
        LogCaptures(captures, $"{trigger}: captured {captures.Count} monitor(s)", started);
        if (flash)
            ScreenFlash.Show(captures.Select(c => c.Monitor.Bounds));

        PixelRect desktop = captures.Aggregate(default(PixelRect), (all, c) => all.Union(c.Monitor.Bounds));
        byte[] pixels = SnipComposer.Compose(captures.Select(c => c.ToMonitorImage()).ToList(), desktop);
        FillUncovered(pixels);
        byte[] png = PngEncoder.EncodeBgra(desktop.Width, desktop.Height, pixels);
        bool onClipboard = ClipboardWriter.SetImage(desktop.Width, desktop.Height, pixels, png);
        string? path = save switch
        {
            ScreenshotSave.Numbered => ScreenshotFolder.SaveNumbered(png),
            ScreenshotSave.LikeSnip => ScreenshotFolder.SaveSnip(png, DateTime.Now),
            _ => null,
        };
        if (save == ScreenshotSave.LikeSnip)
            Notifications.SnipCopied(path!, saved: true);
        Program.Log($"{trigger}: {desktop}: clipboard {onClipboard}, {(path is null ? "no file" : $"saved {path}")} after {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms{Repaired(captures)}");
        if (path is not null && hdrFiles != HdrFileFormats.None)
            HdrSnipFile.Save(captures, desktop, path, hdrFiles);
        return onClipboard ? 0 : 5;
    }

    /// <summary>The active window's visible part, to the clipboard only, like Alt+PrtScn.</summary>
    public static int ActiveWindow(IntPtr window)
    {
        long started = Stopwatch.GetTimestamp();
        IReadOnlyList<MonitorCapture> captures = ScreenSnapshot.CaptureAll(false, Program.Log);
        PixelRect desktop = captures.Aggregate(default(PixelRect), (all, c) => all.Union(c.Monitor.Bounds));
        string className = window == IntPtr.Zero ? "" : WindowList.ClassOf(window);
        bool desktopWindow = className is "" or "Progman" or "WorkerW";
        PixelRect area = desktopWindow ? desktop : (WindowList.FrameBounds(window) ?? desktop).Intersect(desktop);
        if (area.IsEmpty)
            area = desktop;

        byte[] pixels = SnipComposer.Compose(captures.Select(c => c.ToMonitorImage()).ToList(), area);
        FillUncovered(pixels);
        bool onClipboard = ClipboardWriter.SetImage(area.Width, area.Height, pixels);
        Program.Log($"Alt+PrtScn: {(desktopWindow ? "desktop" : className)} {area}: clipboard {onClipboard} after {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms{Repaired(captures)}");
        return onClipboard ? 0 : 5;
    }

    /// <summary>
    /// Runs the snip path once without showing anything (capture, overlay windows, fonts, colour names), so the
    /// first real Win+Shift+S after the tray app starts is as quick as later ones.
    /// </summary>
    public static int WarmUp(AppSettings settings)
    {
        long started = Stopwatch.GetTimestamp();
        IReadOnlyList<MonitorCapture> captures = ScreenSnapshot.CaptureAll(false, Program.Log);
        IReadOnlyList<SnipWindow> windows = WindowList.GetVisibleWindows();
        LogCaptures(captures, $"warm-up: captured {captures.Count} monitor(s) and {windows.Count} windows", started);
        using (new SnipSession(captures, windows, settings.LastMode, new OverlayOptions { PickerFormat = settings.PickerFormat }))
        {
        }

        _ = SnipComposer.Compose(captures.Select(c => c.ToMonitorImage()).ToList(), PixelRect.FromSize(captures[0].Frame.Left, captures[0].Frame.Top, 64, 64));
        _ = PngEncoder.EncodeBgra(1, 1, new byte[4]);
        Program.Log($"warm-up done in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
        return 0;
    }

    /// <summary>Passes a link to Snipping Tool itself; naming its package skips the default handler, so it can't loop back.</summary>
    public static bool ForwardToSnippingTool(string link)
    {
        try
        {
            return Launcher.LaunchUriAsync(new Uri(link), new LauncherOptions { TargetApplicationPackageFamilyName = SnippingToolFamily })
                .AsTask().GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            Program.Log($"forwarding {link} to Snipping Tool failed: {e.Message}");
            return false;
        }
    }

    /// <summary>Gaps between monitors come out black, as in Windows' screenshots, not see-through.</summary>
    private static void FillUncovered(byte[] bgra)
    {
        for (int i = 3; i < bgra.Length; i += 4)
            bgra[i] = 255;
    }

    /// <summary>Notes HDR surfaces (games, HDR video) that Windows rendered too bright and SnipHDR rebuilt.</summary>
    private static string Repaired(IReadOnlyList<MonitorCapture> captures)
        => captures.Sum(c => (long)c.RepairedPixels) is > 0 and long n
            ? $"; rebuilt {n:N0} pixels of HDR content from the HDR frame{White(captures)}"
            : "";

    private static string White(IReadOnlyList<MonitorCapture> captures)
    {
        string[] whites = captures.Where(c => c.HdrWhite is not null).Select(c => $"{c.HdrWhite:0.##}x").ToArray();
        return whites.Length == 0 ? "" : $" (white at {string.Join(", ", whites)} SDR white)";
    }

    private static void LogCaptures(IReadOnlyList<MonitorCapture> captures, string summary, long started)
    {
        foreach (MonitorCapture c in captures)
            Program.Log($"{c.Monitor.GdiDeviceName}: {c.Frame.Width}x{c.Frame.Height} {(c.IsHdr ? $"HDR, SDR white {c.SdrWhiteScale * 80:0} nits" : "SDR")}, via {c.Method}"
                + (c.IsHdr ? c.SdrFrame is null ? "; output made from the HDR frame alone" : "; output from Windows' 8-bit rendering of the same moment" : ""));
        Program.Log($"{summary} in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"
            + (GraphicsCapture.BorderlessAccess is { } border ? $" (borderless capture: {border})" : ""));
    }
}

/// <summary>Whether a full-screen shortcut also saves a file, and how it's named.</summary>
internal enum ScreenshotSave
{
    /// <summary>Clipboard only (PrtScn, as in Windows).</summary>
    None,
    /// <summary>"Screenshot (N).png", continuing Windows' count (Win+PrtScn).</summary>
    Numbered,
    /// <summary>"Screenshot yyyy-MM-dd HHmmss.png" and the "Snip copied" notification, like Win+Shift+S.</summary>
    LikeSnip,
}
