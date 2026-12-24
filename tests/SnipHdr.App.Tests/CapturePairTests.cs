using System.Diagnostics;
using System.Runtime.InteropServices;
using SnipHdr.Platform.Capture;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace SnipHdr.App.Tests;

/// <summary>Needs a graphics card and a signed-in desktop. The test window sits far outside every screen.</summary>
public class CapturePairTests
{
    private const int Bits = 16, Width = 640, Height = 64;

    [Fact]
    public void BothFramesOfACaptureShowTheSamePicture()
    {
        // A window that shows a new number (as 16 black or white bars) 60 times a second. SnipHDR 0.0.6 and earlier took the
        // first HDR frame and the first 8-bit frame; they showed different numbers in 19 of 25 captures. In a game, that
        // is a character in two places: ghosting.
        if (!GraphicsCapture.IsSupported)
            return;

        using var window = new CountingWindow();
        int paired = 0;
        const int captures = 12;
        for (int i = 0; i < captures; i++)
        {
            CapturedPair pair = GraphicsCapture.CaptureWindowPair(window.Handle, TimeSpan.FromSeconds(3));
            Assert.NotNull(pair.Sdr);
            Assert.Equal(CapturePixelFormat.RgbaHalf, pair.Hdr.Format);
            Assert.Equal(CapturePixelFormat.Bgra8, pair.Sdr.Format);
            if (pair.SameMoment)
            {
                Assert.Equal(Number(pair.Hdr), Number(pair.Sdr));
                paired++;
            }

            Thread.Sleep(3 + 7 * (i % 4)); // start at different points between two screen updates
        }

        Assert.True(paired >= captures * 3 / 4, $"only {paired} of {captures} captures found a matching pair");
    }

    private static unsafe int Number(CapturedFrame frame)
    {
        int number = 0, bar = frame.Width / Bits;
        fixed (byte* pixels = frame.Pixels)
        {
            for (int i = 0; i < Bits; i++)
            {
                byte* pixel = pixels + (long)(frame.Height / 2) * frame.Stride + (i * bar + bar / 2) * frame.BytesPerPixel;
                if (frame.Format == CapturePixelFormat.RgbaHalf ? (float)*(Half*)pixel > 0.4f : *pixel > 127)
                    number |= 1 << i;
            }
        }

        return number;
    }

    private sealed class CountingWindow : IDisposable
    {
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new();
        private volatile bool _stop;
        private Exception? _failure;

        public CountingWindow()
        {
            _thread = new Thread(Run) { IsBackground = true };
            _thread.Start();
            _ready.Wait();
            if (_failure is not null)
                throw _failure;
            Thread.Sleep(200);
        }

        public IntPtr Handle { get; private set; }

        private void Run()
        {
            const uint noActivate = 0x08000000, toolWindow = 0x80, popup = 0x80000000;
            const int showWithoutActivating = 4;
            try
            {
                Handle = CreateWindowEx(noActivate | toolWindow, "STATIC", "SnipHDR capture test", popup, 30000, 30000, Width, Height, 0, 0, 0, 0);
                ShowWindow(Handle, showWithoutActivating);
                D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, [FeatureLevel.Level_11_1],
                    out ID3D11Device? device, out ID3D11DeviceContext? immediate).CheckError();
                using (device)
                using (immediate)
                using (IDXGIDevice dxgiDevice = device!.QueryInterface<IDXGIDevice>())
                using (IDXGIAdapter adapter = dxgiDevice.GetAdapter())
                using (IDXGIFactory2 factory = adapter.GetParent<IDXGIFactory2>())
                using (ID3D11DeviceContext1 context = immediate!.QueryInterface<ID3D11DeviceContext1>())
                using (IDXGISwapChain1 swapChain = factory.CreateSwapChainForHwnd(device, Handle, new SwapChainDescription1
                {
                    Width = Width, Height = Height, Format = Format.B8G8R8A8_UNorm, BufferCount = 3, BufferUsage = Usage.RenderTargetOutput,
                    SampleDescription = new(1, 0), SwapEffect = SwapEffect.FlipDiscard, AlphaMode = AlphaMode.Ignore,
                }))
                {
                    var clock = Stopwatch.StartNew();
                    for (int number = 1; !_stop; number++)
                    {
                        using (ID3D11Texture2D buffer = swapChain.GetBuffer<ID3D11Texture2D>(0))
                        using (ID3D11RenderTargetView view = device.CreateRenderTargetView(buffer))
                        {
                            context.ClearRenderTargetView(view, new Color4(0, 0, 0, 1));
                            int bar = Width / Bits;
                            for (int i = 0; i < Bits; i++)
                                if ((number >> i & 1) != 0)
                                    context.ClearView(view, new Color4(1, 1, 1, 1), [new RawRect(i * bar, 0, (i + 1) * bar, Height)]);
                        }

                        swapChain.Present(0, PresentFlags.None);
                        _ready.Set();
                        while (clock.Elapsed.TotalMilliseconds < number * 1000.0 / 60)
                        {
                            while (PeekMessage(out MSG message, 0, 0, 0, 1))
                                DispatchMessage(ref message);
                            Thread.Sleep(1);
                        }
                    }
                }

                DestroyWindow(Handle);
            }
            catch (Exception e)
            {
                _failure = e;
                _ready.Set();
            }
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join();
            _ready.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr Window; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string name, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG message, IntPtr window, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG message);
}
