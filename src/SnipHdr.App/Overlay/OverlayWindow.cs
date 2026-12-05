using System.Runtime.InteropServices;
using SnipHdr.Core;
using SnipHdr.Platform.Capture;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace SnipHdr.App.Overlay;

/// <summary>
/// A borderless topmost window covering one monitor, showing that monitor's frozen desktop.
/// HDR monitors get an FP16 scRGB swap chain so the frozen image is the captured values, unchanged.
/// </summary>
internal sealed class OverlayWindow : IDisposable
{
    public const string ClassName = "SnipHdrOverlay";

    private readonly IDXGISwapChain1 _swapChain;

    public OverlayWindow(GraphicsDevice graphics, MonitorCapture capture, IntPtr instance)
    {
        Capture = capture;
        Bounds = PixelRect.FromSize(capture.Frame.Left, capture.Frame.Top, capture.Frame.Width, capture.Frame.Height);
        Palette = new Palette(capture.IsHdr, capture.SdrWhiteScale);

        Handle = Native.CreateWindowEx(
            Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOREDIRECTIONBITMAP,
            ClassName, "SnipHDR", Native.WS_POPUP,
            Bounds.Left, Bounds.Top, Bounds.Width, Bounds.Height,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (Handle == IntPtr.Zero)
            throw new InvalidOperationException($"Could not create the overlay window (error {Marshal.GetLastWin32Error()}).");

        int disabled = 1; // appear instantly, no fade
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref disabled, sizeof(int));

        Format format = capture.IsHdr ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm;
        _swapChain = graphics.DxgiFactory.CreateSwapChainForHwnd(graphics.Device, Handle, new SwapChainDescription1
        {
            Width = (uint)Bounds.Width,
            Height = (uint)Bounds.Height,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.None,
            SwapEffect = SwapEffect.FlipDiscard,
            AlphaMode = Vortice.DXGI.AlphaMode.Ignore,
        });
        graphics.DxgiFactory.MakeWindowAssociation(Handle, WindowAssociationFlags.IgnoreAll);

        if (capture.IsHdr)
        {
            using IDXGISwapChain3 swapChain3 = _swapChain.QueryInterface<IDXGISwapChain3>();
            swapChain3.SetColorSpace1(ColorSpaceType.RgbFullG10NoneP709); // linear scRGB, like DWM's own composition
        }

        using (IDXGISurface backBuffer = _swapChain.GetBuffer<IDXGISurface>(0))
        {
            Target = graphics.Context.CreateBitmapFromDxgiSurface(backBuffer,
                new BitmapProperties1(new PixelFormat(format, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96,
                    BitmapOptions.Target | BitmapOptions.CannotDraw));
        }

        GCHandle pixels = GCHandle.Alloc(capture.Frame.Pixels, GCHandleType.Pinned);
        try
        {
            Frozen = graphics.Context.CreateBitmap(
                new SizeI(Bounds.Width, Bounds.Height),
                pixels.AddrOfPinnedObject(),
                (uint)capture.Frame.Stride,
                new BitmapProperties1(new PixelFormat(format, Vortice.DCommon.AlphaMode.Ignore), 96, 96, BitmapOptions.None));
        }
        finally
        {
            pixels.Free();
        }

        DimBrush = graphics.Context.CreateSolidColorBrush(Palette.Dim);
        BorderBrush = graphics.Context.CreateSolidColorBrush(Palette.FromSrgb(255, 255, 255));
        EdgeBrush = graphics.Context.CreateSolidColorBrush(new Vortice.Mathematics.Color4(0, 0, 0, 1));
    }

    public IntPtr Handle { get; }

    public MonitorCapture Capture { get; }

    public PixelRect Bounds { get; }

    public Palette Palette { get; }

    public ID2D1Bitmap1 Target { get; }

    public ID2D1Bitmap1 Frozen { get; }

    public ID2D1SolidColorBrush DimBrush { get; }

    public ID2D1SolidColorBrush BorderBrush { get; }

    /// <summary>Black edge around the freeform line.</summary>
    public ID2D1SolidColorBrush EdgeBrush { get; }

    public void Present() => _swapChain.Present(0, PresentFlags.None);

    public void Dispose()
    {
        DimBrush.Dispose();
        BorderBrush.Dispose();
        EdgeBrush.Dispose();
        Frozen.Dispose();
        Target.Dispose();
        _swapChain.Dispose();
        Native.DestroyWindow(Handle);
    }
}
