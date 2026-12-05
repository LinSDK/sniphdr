using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace SnipHdr.Platform.Capture;

/// <summary>
/// Fallback capture through Windows.Graphics.Capture, for when Desktop Duplication is refused
/// (some GPU overlays and protected content do that). Same scRGB pixels, different route.
/// </summary>
public static class GraphicsCapture
{
    private static readonly Guid GraphicsCaptureItemInteropId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid GraphicsCaptureItemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid DxgiInterfaceAccessId = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    public static bool IsSupported => GraphicsCaptureSession.IsSupported();

    /// <summary>Windows' answer to the request to capture without the yellow border (e.g. "Allowed"), once asked.</summary>
    public static string? BorderlessAccess { get; private set; }

    /// <param name="output">The display's colour description to attach (Graphics Capture doesn't report one).</param>
    public static CapturedFrame Capture(IntPtr monitor, string gdiDeviceName, int left, int top, bool hdr, TimeSpan timeout, OutputColorInfo? output = null)
        => Capture(() => CreateItem(monitor, forWindow: false), gdiDeviceName, left, top, hdr, timeout, output);

    /// <summary>One top-level window's own content (even when covered), as Windows hands it to capture apps.</summary>
    public static CapturedFrame CaptureWindow(IntPtr window, bool hdr, TimeSpan timeout)
        => Capture(() => CreateItem(window, forWindow: true), $"window 0x{window:X}", 0, 0, hdr, timeout, null);

    private static CapturedFrame Capture(Func<GraphicsCaptureItem> createItem, string gdiDeviceName, int left, int top, bool hdr, TimeSpan timeout, OutputColorInfo? output)
    {
        // Without this, Windows draws a yellow border around the monitor while capturing.
        if (BorderlessAccess is null)
        {
            try
            {
                var request = GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless).AsTask();
                BorderlessAccess = request.Wait(timeout) ? request.Result.ToString() : "no answer";
            }
            catch (Exception e)
            {
                BorderlessAccess = $"unavailable ({e.GetType().Name})"; // border stays on; the capture still works
            }
        }

        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
        using (device)
        using (context)
        using (IDXGIDevice dxgiDevice = device!.QueryInterface<IDXGIDevice>())
        {
            IDirect3DDevice winrtDevice = CreateWinRtDevice(dxgiDevice);
            GraphicsCaptureItem item = createItem();
            DirectXPixelFormat format = hdr ? DirectXPixelFormat.R16G16B16A16Float : DirectXPixelFormat.B8G8R8A8UIntNormalized;

            using Direct3D11CaptureFramePool pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice, format, 1, item.Size);
            using GraphicsCaptureSession session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            try { session.IsBorderRequired = false; } catch { /* Older builds always draw the border. */ }

            using var arrived = new ManualResetEventSlim();
            pool.FrameArrived += (_, _) => arrived.Set();
            session.StartCapture();
            if (!arrived.Wait(timeout))
                throw new TimeoutException($"{gdiDeviceName} produced no Graphics Capture frame within {timeout.TotalMilliseconds} ms.");

            using Direct3D11CaptureFrame frame = pool.TryGetNextFrame();
            using ID3D11Texture2D texture = GetTexture(frame.Surface);
            OutputColorInfo colorInfo = output ?? new OutputColorInfo(hdr, 0, 0, 0, 0);
            return DesktopDuplication.CopyToCpu(device, context!, texture, gdiDeviceName, left, top, colorInfo);
        }
    }

    private static IDirect3DDevice CreateWinRtDevice(IDXGIDevice dxgiDevice)
    {
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out IntPtr inspectable));
        try { return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
        finally { Marshal.Release(inspectable); }
    }

    private static unsafe GraphicsCaptureItem CreateItem(IntPtr handle, bool forWindow)
    {
        IObjectReference factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem", GraphicsCaptureItemInteropId);
        IntPtr itemPointer;
        Guid itemId = GraphicsCaptureItemId;
        // IGraphicsCaptureItemInterop: IUnknown (3 slots), CreateForWindow, CreateForMonitor.
        var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(*(void***)factory.ThisPtr + (forWindow ? 3 : 4)));
        Marshal.ThrowExceptionForHR(create(factory.ThisPtr, handle, &itemId, &itemPointer));
        try { return GraphicsCaptureItem.FromAbi(itemPointer); }
        finally { Marshal.Release(itemPointer); }
    }

    private static unsafe ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        IntPtr surfacePointer = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        try
        {
            Guid accessId = DxgiInterfaceAccessId;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfacePointer, in accessId, out IntPtr access));
            try
            {
                Guid textureId = typeof(ID3D11Texture2D).GUID;
                IntPtr texture;
                // IDirect3DDxgiInterfaceAccess: IUnknown (3 slots), GetInterface.
                var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(*(void***)access + 3));
                Marshal.ThrowExceptionForHR(getInterface(access, &textureId, &texture));
                return new ID3D11Texture2D(texture);
            }
            finally { Marshal.Release(access); }
        }
        finally { Marshal.Release(surfacePointer); }
    }

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}
