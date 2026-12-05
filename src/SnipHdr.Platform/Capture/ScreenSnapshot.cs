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
/// matches what the screen looks like with HDR off, translucent system surfaces included. Null when unavailable;
/// snips then fall back to converting <paramref name="Frame"/>.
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
    /// The pixels snips are made from: Windows' 8-bit rendering when there is one, with HDR surfaces (which Windows
    /// leaves too bright) rebuilt from the FP16 frame; otherwise the frame to convert.
    /// </summary>
    public MonitorImage ToMonitorImage()
    {
        if (SdrFrame is not { } sdr || sdr.Width != Frame.Width || sdr.Height != Frame.Height || sdr.Format != CapturePixelFormat.Bgra8)
            return ToFrameImage();

        if (_output is null)
        {
            byte[] pixels = (byte[])sdr.Pixels.Clone();
            if (IsHdr)
            {
                RepairedPixels = HdrSurfaceRepair.Apply(
                    System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(Frame.Pixels), pixels, Frame.Width, Frame.Height,
                    Converter(SdrWhiteScale, null), Converter(1.0, null),
                    white => Converter(SdrWhiteScale, Math.Round(white, 2)), out double? measured, FrameStrips);
                HdrWhite = measured;
            }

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
            bool hdr = display?.ColorMode is DisplayColorMode.Hdr or DisplayColorMode.Wcg;
            // Both captures start together so they show the same moment.
            Task<CapturedFrame?> sdr = sdrCopy && hdr ? Task.Run(() => SdrCopy(monitor, log)) : Task.FromResult<CapturedFrame?>(null);
            MonitorCapture capture = CaptureOne(monitor, display, forceGraphicsCapture, log);
            CapturedFrame? sdrFrame = sdr.GetAwaiter().GetResult();
            var frame = PixelRect.FromSize(capture.Frame.Left, capture.Frame.Top, capture.Frame.Width, capture.Frame.Height);
            PixelRect[] local = strips.Select(r => r.Intersect(frame)).Where(r => !r.IsEmpty)
                .Select(r => new PixelRect(r.Left - frame.Left, r.Top - frame.Top, r.Right - frame.Left, r.Bottom - frame.Top)).ToArray();
            captures[i] = capture.IsHdr && sdrFrame is { Format: CapturePixelFormat.Bgra8 } f && f.Width == capture.Frame.Width && f.Height == capture.Frame.Height
                ? capture with { SdrFrame = sdrFrame, FrameStrips = local }
                : capture with { FrameStrips = local };
        });
        return captures;
    }

    private static CapturedFrame? SdrCopy(MonitorInfo monitor, Action<string>? log)
    {
        try
        {
            return GraphicsCapture.Capture(monitor.Handle, monitor.GdiDeviceName, monitor.Bounds.Left, monitor.Bounds.Top, false, Timeout);
        }
        catch (Exception e)
        {
            log?.Invoke($"8-bit Graphics Capture failed on {monitor.GdiDeviceName}: {e.Message}. Converting the HDR frame instead.");
            return null;
        }
    }

    /// <summary>
    /// Graphics Capture first: like Snipping Tool's snapshot it leaves the mouse pointer out. (Under HDR, Windows draws
    /// the pointer into the desktop image, so Desktop Duplication's frame contains it.) Desktop Duplication is the
    /// fallback; forceGraphicsCapture skips it.
    /// </summary>
    private static MonitorCapture CaptureOne(MonitorInfo monitor, DisplayInfo? display, bool forceGraphicsCapture, Action<string>? log)
    {
        bool hdr = display?.ColorMode is DisplayColorMode.Hdr or DisplayColorMode.Wcg;
        try
        {
            OutputColorInfo? output = null;
            try { output = DesktopDuplication.DescribeOutput(monitor.GdiDeviceName); }
            catch (Exception e) { log?.Invoke($"Could not read {monitor.GdiDeviceName}'s colour description: {e.Message}"); }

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
