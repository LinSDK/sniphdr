using System.Runtime.InteropServices;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace SnipHdr.App.Overlay;

/// <summary>One Direct3D/Direct2D device shared by every overlay window.</summary>
internal sealed class GraphicsDevice : IDisposable
{
    public GraphicsDevice()
    {
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [Vortice.Direct3D.FeatureLevel.Level_11_1, Vortice.Direct3D.FeatureLevel.Level_11_0], out ID3D11Device? device, out ID3D11DeviceContext? immediate).CheckError();
        immediate?.Dispose();
        Device = device!;
        DxgiDevice = Device.QueryInterface<IDXGIDevice>();
        using IDXGIAdapter adapter = DxgiDevice.GetAdapter();
        DxgiFactory = adapter.GetParent<IDXGIFactory2>();

        D2DFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(FactoryType.SingleThreaded);
        D2DDevice = D2DFactory.CreateDevice(DxgiDevice);
        Context = D2DDevice.CreateDeviceContext(DeviceContextOptions.None);
        Context.UnitMode = UnitMode.Pixels; // draw in physical pixels whatever the DPI
        // Effects (the toolbar's sRGB -> scRGB conversion) work in float, so dark tones don't band.
        RoundStroke = D2DFactory.CreateStrokeStyle(
            new StrokeStyleProperties { StartCap = CapStyle.Round, EndCap = CapStyle.Round, LineJoin = LineJoin.Round, MiterLimit = 10 });
        Context.RenderingControls = new RenderingControls { BufferPrecision = BufferPrecision.PerChannel32Float, TileSize = new Vortice.Mathematics.SizeI(1024, 1024) };
    }

    /// <summary>Round caps and joins, for the freeform line.</summary>
    public ID2D1StrokeStyle RoundStroke { get; }

    public ID3D11Device Device { get; }

    public IDXGIDevice DxgiDevice { get; }

    public IDXGIFactory2 DxgiFactory { get; }

    public ID2D1Factory1 D2DFactory { get; }

    public ID2D1Device D2DDevice { get; }

    public ID2D1DeviceContext Context { get; }

    /// <summary>
    /// References to the device still held after <see cref="Dispose"/>; must be 0. Anything drawn with it and not
    /// released keeps the device, its driver threads and every texture in memory until SnipHDR exits.
    /// </summary>
    public int LeftoverReferences { get; private set; }

    public void Dispose()
    {
        IntPtr device = Device.NativePointer;
        Marshal.AddRef(device);
        RoundStroke.Dispose();
        Context.Dispose();
        D2DDevice.Dispose();
        D2DFactory.Dispose();
        DxgiFactory.Dispose();
        DxgiDevice.Dispose();
        Device.Dispose();
        LeftoverReferences = Marshal.Release(device);
    }
}
