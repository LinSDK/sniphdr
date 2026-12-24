using System.Diagnostics;
using System.Runtime.InteropServices;
using SnipHdr.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace SnipHdr.Platform.Capture;

/// <summary>An HDR monitor's (or window's) FP16 frame with Windows' own 8-bit rendering of it.</summary>
/// <param name="Sdr">Null when Windows delivered no 8-bit frame in time.</param>
/// <param name="SameMoment">Both show the same picture. If not, something that moved is in two places.</param>
/// <param name="Apart">How far apart Windows composed the two frames.</param>
public sealed record CapturedPair(CapturedFrame Hdr, CapturedFrame? Sdr, bool SameMoment, TimeSpan Apart);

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

    /// <summary>
    /// A monitor's FP16 frame and Windows' own 8-bit rendering, showing the same moment (see <see cref="FramePairing"/>).
    /// </summary>
    /// <param name="output">The display's colour description to attach to the FP16 frame.</param>
    public static CapturedPair CapturePair(IntPtr monitor, string gdiDeviceName, int left, int top, TimeSpan timeout, OutputColorInfo? output = null)
        => CapturePair(() => CreateItem(monitor, forWindow: false), gdiDeviceName, left, top, timeout, output);

    /// <summary><see cref="CapturePair(IntPtr, string, int, int, TimeSpan, OutputColorInfo?)"/> for one top-level window's own content.</summary>
    public static CapturedPair CaptureWindowPair(IntPtr window, TimeSpan timeout)
        => CapturePair(() => CreateItem(window, forWindow: true), $"window 0x{window:X}", 0, 0, timeout, null);

    private static CapturedPair CapturePair(Func<GraphicsCaptureItem> createItem, string gdiDeviceName, int left, int top, TimeSpan timeout, OutputColorInfo? output)
    {
        RequestBorderless(timeout);
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
        using (device)
        using (context)
        using (IDXGIDevice dxgiDevice = device!.QueryInterface<IDXGIDevice>())
        using (IDirect3DDevice winrtDevice = CreateWinRtDevice(dxgiDevice))
        {
            // Two capture sessions share this device, and both frames are read back at once.
            using (ID3D11Multithread threads = device.QueryInterface<ID3D11Multithread>())
                threads.SetMultithreadProtected(true);

            // Two buffers each: the latest frame is held while the next one arrives.
            GraphicsCaptureItem item = createItem();
            using Direct3D11CaptureFramePool hdrPool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice, DirectXPixelFormat.R16G16B16A16Float, 2, item.Size);
            using Direct3D11CaptureFramePool sdrPool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            using GraphicsCaptureSession hdrSession = CreateSession(hdrPool, item);
            using GraphicsCaptureSession sdrSession = CreateSession(sdrPool, item);

            var gate = new object();
            var clock = Stopwatch.StartNew();
            var pairing = new FramePairing();
            var latest = new Direct3D11CaptureFrame?[2];
            bool chosen = false, sameMoment;

            void Arrived(int session, Direct3D11CaptureFramePool pool)
            {
                lock (gate)
                {
                    while (!chosen && pool.TryGetNextFrame() is { } frame)
                    {
                        latest[session]?.Dispose();
                        latest[session] = frame;
                        pairing.Add(session, frame.SystemRelativeTime, clock.Elapsed);
                        chosen = pairing.State(clock.Elapsed) == FramePairState.SameMoment; // keep this pair, not a later frame
                    }

                    Monitor.Pulse(gate);
                }
            }

            hdrPool.FrameArrived += (pool, _) => Arrived(0, pool);
            sdrPool.FrameArrived += (pool, _) => Arrived(1, pool);
            hdrSession.StartCapture();
            sdrSession.StartCapture();
            try
            {
                lock (gate)
                {
                    while (!chosen && pairing.State(clock.Elapsed) == FramePairState.Waiting && (pairing.HasBoth || clock.Elapsed < timeout))
                        Monitor.Wait(gate, pairing.NextCheck(clock.Elapsed) + TimeSpan.FromMilliseconds(1));
                    sameMoment = pairing.State(clock.Elapsed) == FramePairState.SameMoment;
                    chosen = true;
                }

                if (latest[0] is null)
                    throw new TimeoutException($"{gdiDeviceName} produced no Graphics Capture frame within {timeout.TotalMilliseconds} ms.");

                CapturedFrame? hdr = null, sdr = null;
                Parallel.Invoke(
                    () => hdr = Read(latest[0]!, output ?? new OutputColorInfo(true, 0, 0, 0, 0)),
                    () => sdr = latest[1] is { } frame ? Read(frame, new OutputColorInfo(false, 0, 0, 0, 0)) : null);
                return new CapturedPair(hdr!, sdr, sameMoment, pairing.Apart ?? TimeSpan.Zero);
            }
            finally
            {
                latest[0]?.Dispose();
                latest[1]?.Dispose();
            }

            CapturedFrame Read(Direct3D11CaptureFrame frame, OutputColorInfo colorInfo)
            {
                using IDirect3DSurface surface = frame.Surface;
                using ID3D11Texture2D texture = GetTexture(surface);
                return DesktopDuplication.CopyToCpu(device, context!, texture, gdiDeviceName, left, top, colorInfo);
            }
        }
    }

    private static GraphicsCaptureSession CreateSession(Direct3D11CaptureFramePool pool, GraphicsCaptureItem item)
    {
        GraphicsCaptureSession session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        try { session.IsBorderRequired = false; } catch { /* Older builds always draw the border. */ }
        return session;
    }

    /// <summary>Without this, Windows draws a yellow border around the monitor while capturing.</summary>
    private static void RequestBorderless(TimeSpan timeout)
    {
        if (BorderlessAccess is not null)
            return;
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

    private static CapturedFrame Capture(Func<GraphicsCaptureItem> createItem, string gdiDeviceName, int left, int top, bool hdr, TimeSpan timeout, OutputColorInfo? output)
    {
        RequestBorderless(timeout);
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
        using (device)
        using (context)
        using (IDXGIDevice dxgiDevice = device!.QueryInterface<IDXGIDevice>())
        using (IDirect3DDevice winrtDevice = CreateWinRtDevice(dxgiDevice))
        {
            GraphicsCaptureItem item = createItem();
            DirectXPixelFormat format = hdr ? DirectXPixelFormat.R16G16B16A16Float : DirectXPixelFormat.B8G8R8A8UIntNormalized;

            using Direct3D11CaptureFramePool pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice, format, 1, item.Size);
            using GraphicsCaptureSession session = CreateSession(pool, item);

            using var arrived = new ManualResetEventSlim();
            pool.FrameArrived += (_, _) => arrived.Set();
            session.StartCapture();
            if (!arrived.Wait(timeout))
                throw new TimeoutException($"{gdiDeviceName} produced no Graphics Capture frame within {timeout.TotalMilliseconds} ms.");

            using Direct3D11CaptureFrame frame = pool.TryGetNextFrame();
            using IDirect3DSurface surface = frame.Surface;
            using ID3D11Texture2D texture = GetTexture(surface);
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
