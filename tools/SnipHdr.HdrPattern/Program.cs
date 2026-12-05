// SnipHdr.HdrPattern: a window whose pixels are known exactly, drawn through a real Direct3D swap chain, so
// HDR screenshots can be checked against ground truth instead of a game.
//
//   --mode sdr8      8-bit swap chain showing the lab's test pattern. Under Auto HDR (switched on for this exe
//                    in Windows' graphics settings) Windows expands it like a game; the truth is the 8-bit pattern.
//   --mode scrgb     FP16 scRGB swap chain (a native HDR app). The same pattern, encoded the way DWM encodes SDR
//                    content (linear x SDR white scale), except rows 256-319: greys from 1x to 8x SDR white.
//   --x --y          window position in pixels (default 200, 200); --scale S: SDR white scale (default 3.5);
//   --seconds N      how long to stay up (default 30).
using System.Runtime.InteropServices;
using SnipHdr.Lab;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

string Option(string name, string fallback)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}

string mode = Option("--mode", "sdr8");
int x = int.Parse(Option("--x", "200")), y = int.Parse(Option("--y", "200"));
double scale = double.Parse(Option("--scale", "3.5"), System.Globalization.CultureInfo.InvariantCulture);
int seconds = int.Parse(Option("--seconds", "30"));
// --fullscreen: a borderless window covering the primary monitor (like most games), pattern drawn at --x, --y.
bool fullscreen = args.Contains("--fullscreen");
System.Drawing.Rectangle screen = Screen.PrimaryScreen!.Bounds;
int W = fullscreen ? screen.Width : TestPattern.Width, H = fullscreen ? screen.Height : TestPattern.Height;
int ox = fullscreen ? x : 0, oy = fullscreen ? y : 0;

byte[] small = TestPattern.BuildBgra();
var pattern = new byte[W * H * 4];
for (int i = 3; i < pattern.Length; i += 4)
    pattern[i] = 255;
for (int row = 0; row < TestPattern.Height; row++)
    Buffer.BlockCopy(small, row * TestPattern.Width * 4, pattern, ((oy + row) * W + ox) * 4, TestPattern.Width * 4);
bool hdr = mode == "scrgb";
byte[] upload;
if (hdr)
{
    var half = new ushort[W * H * 4];
    for (int p = 0; p < W * H; p++)
    {
        int row = p / W - oy, column = p % W - ox;
        for (int c = 0; c < 3; c++)
        {
            double linear = row is >= 256 and < 320 && column is >= 0 and < TestPattern.Width
                ? 1 + 7.0 * column / (TestPattern.Width - 1)                               // above SDR white: 1x .. 8x
                : SrgbToLinear(pattern[p * 4 + 2 - c] / 255.0);          // R, G, B from the BGRA pattern
            half[p * 4 + c] = BitConverter.HalfToUInt16Bits((Half)(linear * scale));
        }

        half[p * 4 + 3] = BitConverter.HalfToUInt16Bits((Half)1);
    }

    upload = MemoryMarshal.AsBytes(half.AsSpan()).ToArray();
}
else
{
    upload = pattern;
}

Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
var form = new Form
{
    Text = $"SnipHDR test pattern ({mode})",
    FormBorderStyle = FormBorderStyle.None,
    StartPosition = FormStartPosition.Manual,
    AutoScaleMode = AutoScaleMode.None,
    ShowInTaskbar = true,
    TopMost = true,
    Bounds = fullscreen ? screen : new System.Drawing.Rectangle(x, y, W, H),
};

ID3D11Device? device = null;
ID3D11DeviceContext? context = null;
IDXGISwapChain1? swapChain = null;
void Draw()
{
    using ID3D11Texture2D buffer = swapChain!.GetBuffer<ID3D11Texture2D>(0);
    context!.UpdateSubresource(upload, buffer, 0, (uint)(W * (hdr ? 8 : 4)), 0);
    swapChain.Present(1, PresentFlags.None);
}

form.Shown += (_, _) =>
{
    D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
        [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out device, out context).CheckError();
    using IDXGIFactory2 factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
    swapChain = factory.CreateSwapChainForHwnd(device, form.Handle, new SwapChainDescription1
    {
        Width = (uint)W,
        Height = (uint)H,
        Format = hdr ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm,
        SampleDescription = new SampleDescription(1, 0),
        BufferUsage = Usage.RenderTargetOutput,
        BufferCount = 2,
        Scaling = Scaling.None,
        SwapEffect = SwapEffect.FlipDiscard,
        AlphaMode = AlphaMode.Ignore,
    });
    if (hdr)
    {
        using IDXGISwapChain3 swapChain3 = swapChain.QueryInterface<IDXGISwapChain3>();
        swapChain3.SetColorSpace1(ColorSpaceType.RgbFullG10NoneP709);
    }

    Draw();
    var timer = new System.Windows.Forms.Timer { Interval = 100 };
    timer.Tick += (_, _) => Draw(); // keep presenting, like a game
    timer.Start();
    var close = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
    close.Tick += (_, _) => form.Close();
    close.Start();
};

Application.Run(form);
swapChain?.Dispose();
context?.Dispose();
device?.Dispose();
return 0;

static double SrgbToLinear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
