using SnipHdr.Core;
using SnipHdr.Platform.Capture;
using SnipHdr.Platform.Displays;

namespace SnipHdr.App.Tests;

/// <summary>What the overlay tests share: a black screen to open the overlay on, and a thread like the app's.</summary>
internal static class TestOverlay
{
    /// <summary>The test collection for everything that opens the overlay. The app never has two open, so tests take turns.</summary>
    public const string OneAtATime = "overlay";

    public const int Width = 1280, Height = 720;

    public static MonitorCapture Screen(bool hdr, int left = 0, int top = 0)
    {
        var output = new OutputColorInfo(hdr, 10, 0, 420, 420);
        CapturedFrame Frame(CapturePixelFormat format) => new()
        {
            GdiDeviceName = "TEST", Left = left, Top = top, Width = Width, Height = Height, Format = format, Output = output,
            Pixels = new byte[Width * Height * (format == CapturePixelFormat.RgbaHalf ? 8 : 4)],
        };
        var monitor = new MonitorInfo(IntPtr.Zero, "TEST", PixelRect.FromSize(left, top, Width, Height), 120, true);
        var display = new DisplayInfo("TEST", "", "", 4750, hdr ? DisplayColorMode.Hdr : DisplayColorMode.Sdr, hdr, 10);
        return new MonitorCapture(monitor, display, Frame(hdr ? CapturePixelFormat.RgbaHalf : CapturePixelFormat.Bgra8),
            CaptureMethod.GraphicsCapture, hdr ? Frame(CapturePixelFormat.Bgra8) : null);
    }

    public static void OnUiThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }
}
