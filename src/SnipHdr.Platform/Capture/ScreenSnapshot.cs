using SnipHdr.Core;
using SnipHdr.Platform.Displays;

namespace SnipHdr.Platform.Capture;

public enum CaptureMethod
{
    DesktopDuplication,
    GraphicsCapture,
}

/// <summary>One monitor's frozen desktop plus what is needed to show it and convert it.</summary>
/// <param name="Frame">What the screen shows: FP16 scRGB on an HDR display, so the overlay can show it exactly.</param>
/// <param name="SdrFrame">
/// On an HDR display, Windows' own 8-bit rendering of the same moment (Graphics Capture asked for B8G8R8A8), which
/// matches what the screen looks like with HDR off, translucent system surfaces included. Null when there is none of
/// the same moment; snips are then made from <paramref name="Frame"/> alone. Never one of another moment: anything
/// that moved in between would show twice.
/// </param>
public sealed record MonitorCapture(MonitorInfo Monitor, DisplayInfo? Display, CapturedFrame Frame, CaptureMethod Method, CapturedFrame? SdrFrame = null)
{
    public bool IsHdr => Frame.Format == CapturePixelFormat.RgbaHalf;

    /// <summary>scRGB value of SDR white on this monitor; 1 when HDR is off or unknown.</summary>
    public double SdrWhiteScale => IsHdr && Display is { SdrWhiteLevel: > 0 } ? Display.SdrWhiteScale : 1.0;

    /// <summary>The display's peak brightness Windows reports, as a multiple of SDR white (for logs).</summary>
    public double? HdrPeak => IsHdr && Frame.Output.MaxLuminance > 0 ? Frame.Output.MaxLuminance / (SdrWhiteScale * 80) : null;

    /// <summary>
    /// Where the HDR regions put white, measured from their brightest content (multiple of SDR white); set once the
    /// output is made, null when there were none. Auto HDR is undone relative to this.
    /// </summary>
    public double? HdrWhite { get; private set; }

    /// <summary>Window title bars and borders on this monitor at capture time, in frame pixels (always SDR).</summary>
    public IReadOnlyList<PixelRect> FrameStrips { get; init; } = [];

    private static readonly Dictionary<(double, double?), ScRgbConverter> Converters = [];
    private byte[]? _output;

    /// <summary>Pixels of HDR surfaces (games, HDR video) rebuilt from the FP16 frame; set once the output is made.</summary>
    public int RepairedPixels { get; private set; }

    /// <summary>
    /// The pixels snips are made from. On an HDR display: Windows' 8-bit rendering, with HDR surfaces (which Windows
    /// leaves too bright) rebuilt from the FP16 frame, or the FP16 frame converted when there is no such rendering.
    /// </summary>
    public MonitorImage ToMonitorImage()
    {
        if (!IsHdr)
            return ToFrameImage();

        if (_output is null)
        {
            ReadOnlySpan<ushort> half = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(Frame.Pixels);
            ScRgbConverter exact = Converter(SdrWhiteScale, null);
            ScRgbConverter ForWhite(double white) => Converter(SdrWhiteScale, Math.Round(white, 2));
            byte[] pixels;
            double? measured;
            if (SdrFrame is { Format: CapturePixelFormat.Bgra8 } sdr && sdr.Width == Frame.Width && sdr.Height == Frame.Height)
            {
                pixels = (byte[])sdr.Pixels.Clone();
                RepairedPixels = HdrSurfaceRepair.Apply(half, pixels, Frame.Width, Frame.Height, exact, Converter(1.0, null), ForWhite, out measured, FrameStrips);
            }
            else
            {
                pixels = HdrSurfaceRepair.ConvertAlone(half, Frame.Width, Frame.Height, exact, ForWhite, out measured, out int rebuilt, FrameStrips);
                RepairedPixels = rebuilt;
            }

            HdrWhite = measured;
            _output = pixels;
        }

        return new(PixelRect.FromSize(Frame.Left, Frame.Top, Frame.Width, Frame.Height), false, _output, 1.0);
    }

    private static ScRgbConverter Converter(double scale, double? peak)
    {
        lock (Converters)
        {
            if (!Converters.TryGetValue((scale, peak), out ScRgbConverter? converter))
            {
                if (Converters.Count > 32)
                    Converters.Clear(); // white is measured per frame; keep the cache small
                Converters[(scale, peak)] = converter = new ScRgbConverter(scale, hdrWhite: peak);
            }
            return converter;
        }
    }

    /// <summary>The frame as shown on screen (FP16 on HDR).</summary>
    public MonitorImage ToFrameImage()
        => new(PixelRect.FromSize(Frame.Left, Frame.Top, Frame.Width, Frame.Height), IsHdr, Frame.Pixels, SdrWhiteScale);
}

/// <summary>Freezes every monitor at once, the moment a snip starts.</summary>
public static class ScreenSnapshot
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    /// <param name="sdrCopy">On HDR displays, also take Windows' own 8-bit rendering (see <see cref="MonitorCapture.SdrFrame"/>).</param>
    public static IReadOnlyList<MonitorCapture> CaptureAll(bool forceGraphicsCapture = false, Action<string>? log = null, bool sdrCopy = true)
    {
        IReadOnlyList<DisplayInfo> displays = DisplayConfig.GetActiveDisplays();
        IReadOnlyList<MonitorInfo> monitors = Monitors.GetAll();

        IReadOnlyList<PixelRect> strips = [];
        try { strips = SnipHdr.Platform.Windows.WindowList.VisibleFrameStrips(); }
        catch (Exception e) { log?.Invoke($"Could not list window frames: {e.Message}"); }

        var captures = new MonitorCapture[monitors.Count];
        Parallel.For(0, monitors.Count, i =>
        {
            MonitorInfo monitor = monitors[i];
            DisplayInfo? display = displays.FirstOrDefault(d => string.Equals(d.GdiDeviceName, monitor.GdiDeviceName, StringComparison.OrdinalIgnoreCase));
            MonitorCapture capture = CaptureOne(monitor, display, forceGraphicsCapture, sdrCopy, log);
            var frame = PixelRect.FromSize(capture.Frame.Left, capture.Frame.Top, capture.Frame.Width, capture.Frame.Height);
            PixelRect[] local = strips.Select(r => r.Intersect(frame)).Where(r => !r.IsEmpty)
                .Select(r => new PixelRect(r.Left - frame.Left, r.Top - frame.Top, r.Right - frame.Left, r.Bottom - frame.Top)).ToArray();
            captures[i] = capture with { FrameStrips = local };
        });
        return captures;
    }

    /// <summary>
    /// Graphics Capture first: like Snipping Tool's snapshot it leaves the mouse pointer out. (Under HDR, Windows draws
    /// the pointer into the desktop image, so Desktop Duplication's frame contains it.) Desktop Duplication is the
    /// fallback; forceGraphicsCapture skips it.
    /// </summary>
    private static MonitorCapture CaptureOne(MonitorInfo monitor, DisplayInfo? display, bool forceGraphicsCapture, bool sdrCopy, Action<string>? log)
    {
        bool hdr = display?.ColorMode is DisplayColorMode.Hdr or DisplayColorMode.Wcg;
        try
        {
            OutputColorInfo? output = null;
            try { output = DesktopDuplication.DescribeOutput(monitor.GdiDeviceName); }
            catch (Exception e) { log?.Invoke($"Could not read {monitor.GdiDeviceName}'s colour description: {e.Message}"); }

            if (hdr && sdrCopy)
            {
                try
                {
                    CapturedPair pair = GraphicsCapture.CapturePair(monitor.Handle, monitor.GdiDeviceName, monitor.Bounds.Left, monitor.Bounds.Top, Timeout, output);
                    if (pair.Sdr is null)
                        log?.Invoke($"{monitor.GdiDeviceName}: no 8-bit frame arrived. Converting the HDR frame instead.");
                    else if (!pair.SameMoment)
                        log?.Invoke($"{monitor.GdiDeviceName}: the 8-bit frame is from another moment ({pair.Apart.TotalMilliseconds:0.0} ms apart). Converting the HDR frame instead.");
                    return new MonitorCapture(monitor, display, pair.Hdr, CaptureMethod.GraphicsCapture, pair.SameMoment ? pair.Sdr : null);
                }
                catch (Exception e) when (e is not TimeoutException)
                {
                    log?.Invoke($"Capturing the HDR and 8-bit frames of {monitor.GdiDeviceName} together failed: {e.Message}. Capturing the HDR frame alone.");
                }
            }

            CapturedFrame frame = GraphicsCapture.Capture(monitor.Handle, monitor.GdiDeviceName, monitor.Bounds.Left, monitor.Bounds.Top, hdr, Timeout, output);
            return new MonitorCapture(monitor, display, frame, CaptureMethod.GraphicsCapture);
        }
        catch (Exception e) when (!forceGraphicsCapture)
        {
            log?.Invoke($"Graphics Capture failed on {monitor.GdiDeviceName}: {e.Message}. Using Desktop Duplication (the pointer may show).");
        }

        return new MonitorCapture(monitor, display, DesktopDuplication.Capture(monitor.GdiDeviceName, Timeout), CaptureMethod.DesktopDuplication);
    }
}
