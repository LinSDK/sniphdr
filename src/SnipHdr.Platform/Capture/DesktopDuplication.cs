using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace SnipHdr.Platform.Capture;

public enum CapturePixelFormat
{
    /// <summary>B8G8R8A8_UNORM: what SDR desktops deliver.</summary>
    Bgra8,

    /// <summary>R16G16B16A16_FLOAT scRGB: what HDR (and WCG) desktops deliver.</summary>
    RgbaHalf,
}

/// <summary>Color capabilities DXGI reports for the captured output.</summary>
public sealed record OutputColorInfo(
    bool IsHdr10Signal,
    uint BitsPerColor,
    float MinLuminance,
    float MaxLuminance,
    float MaxFullFrameLuminance);

/// <summary>One monitor's desktop image in CPU memory, rows packed with no padding.</summary>
public sealed class CapturedFrame
{
    public required string GdiDeviceName { get; init; }
    public required int Left { get; init; }
    public required int Top { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required CapturePixelFormat Format { get; init; }
    public required byte[] Pixels { get; init; }
    public required OutputColorInfo Output { get; init; }

    public int BytesPerPixel => Format == CapturePixelFormat.RgbaHalf ? 8 : 4;

    public int Stride => Width * BytesPerPixel;
}

/// <summary>
/// Single-shot capture through DXGI Desktop Duplication. Asking for FP16 first makes HDR
/// outputs hand over their scRGB composition untouched; SDR outputs fall back to BGRA8.
/// </summary>
/// <remarks>The calling process must be per-monitor DPI aware, or DuplicateOutput1 fails.</remarks>
public static class DesktopDuplication
{
    private static readonly Format[] PreferredFormats = [Format.R16G16B16A16_Float, Format.B8G8R8A8_UNorm];
    private static readonly FeatureLevel[] FeatureLevels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];

    /// <param name="eightBitOnly">Ask only for B8G8R8A8; on an HDR display Windows then converts the desktop itself.</param>
    public static CapturedFrame Capture(string gdiDeviceName, TimeSpan timeout, bool eightBitOnly = false)
    {
        using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1? adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter!.EnumOutputs(o, out IDXGIOutput? output).Success; o++)
                {
                    using (output)
                    {
                        if (string.Equals(output!.Description.DeviceName, gdiDeviceName, StringComparison.OrdinalIgnoreCase))
                            return CaptureOutput(adapter, output, gdiDeviceName, timeout, eightBitOnly);
                    }
                }
            }
        }

        throw new InvalidOperationException($"No DXGI output is attached as {gdiDeviceName}.");
    }

    /// <summary>The display's colour description (HDR state, peak brightness), without capturing it. Null if not found.</summary>
    public static OutputColorInfo? DescribeOutput(string gdiDeviceName)
    {
        using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1? adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter!.EnumOutputs(o, out IDXGIOutput? output).Success; o++)
                {
                    using (output)
                    {
                        if (!string.Equals(output!.Description.DeviceName, gdiDeviceName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        using IDXGIOutput6 output6 = output.QueryInterface<IDXGIOutput6>();
                        return Describe(output6.Description1);
                    }
                }
            }
        }

        return null;
    }

    private static OutputColorInfo Describe(OutputDescription1 description) => new(
        description.ColorSpace == ColorSpaceType.RgbFullG2084NoneP2020,
        description.BitsPerColor,
        description.MinLuminance,
        description.MaxLuminance,
        description.MaxFullFrameLuminance);

    private static CapturedFrame CaptureOutput(IDXGIAdapter1 adapter, IDXGIOutput output, string gdiDeviceName, TimeSpan timeout, bool eightBitOnly)
    {
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, FeatureLevels,
            out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
        using (device)
        using (context)
        using (IDXGIOutput5 output5 = output.QueryInterface<IDXGIOutput5>())
        using (IDXGIOutput6 output6 = output.QueryInterface<IDXGIOutput6>())
        using (IDXGIOutputDuplication duplication = output5.DuplicateOutput1(device!, eightBitOnly ? [Format.B8G8R8A8_UNorm] : PreferredFormats))
        {
            OutputDescription1 description = output6.Description1;
            OutputColorInfo colorInfo = Describe(description);

            long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            while (true)
            {
                Result acquired = duplication.AcquireNextFrame(100, out _, out IDXGIResource? resource);
                if (acquired == Vortice.DXGI.ResultCode.WaitTimeout)
                {
                    if (Environment.TickCount64 > deadline)
                        throw new TimeoutException($"{gdiDeviceName} produced no frame within {timeout.TotalMilliseconds} ms.");
                    continue;
                }

                acquired.CheckError();
                try
                {
                    using (resource)
                    using (ID3D11Texture2D texture = resource!.QueryInterface<ID3D11Texture2D>())
                    {
                        CapturedFrame frame = CopyToCpu(device!, context!, texture, gdiDeviceName, description, colorInfo);

                        // A duplication created moments ago can hand back a blank first surface; try again until the deadline.
                        if (!IsAllZero(frame.Pixels) || Environment.TickCount64 > deadline)
                            return frame;
                    }
                }
                finally
                {
                    duplication.ReleaseFrame();
                }
            }
        }
    }

    private static CapturedFrame CopyToCpu(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ID3D11Texture2D texture,
        string gdiDeviceName,
        OutputDescription1 description,
        OutputColorInfo colorInfo)
        => CopyToCpu(device, context, texture, gdiDeviceName,
            description.DesktopCoordinates.Left, description.DesktopCoordinates.Top, colorInfo);

    /// <summary>Copies a desktop-sized GPU texture into a <see cref="CapturedFrame"/>.</summary>
    internal static unsafe CapturedFrame CopyToCpu(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ID3D11Texture2D texture,
        string gdiDeviceName,
        int left,
        int top,
        OutputColorInfo colorInfo)
    {
        Texture2DDescription source = texture.Description;
        CapturePixelFormat format = source.Format switch
        {
            Format.R16G16B16A16_Float => CapturePixelFormat.RgbaHalf,
            Format.B8G8R8A8_UNorm => CapturePixelFormat.Bgra8,
            _ => throw new NotSupportedException($"Unexpected desktop format {source.Format}."),
        };

        var stagingDescription = new Texture2DDescription
        {
            Width = source.Width,
            Height = source.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = source.Format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };

        using ID3D11Texture2D staging = device.CreateTexture2D(stagingDescription);
        context.CopyResource(staging, texture);

        int width = (int)source.Width;
        int height = (int)source.Height;
        int bytesPerPixel = format == CapturePixelFormat.RgbaHalf ? 8 : 4;
        int stride = width * bytesPerPixel;
        var pixels = new byte[stride * height];

        MappedSubresource mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            fixed (byte* destination = pixels)
            {
                for (int y = 0; y < height; y++)
                {
                    Buffer.MemoryCopy(
                        (byte*)mapped.DataPointer + (long)y * mapped.RowPitch,
                        destination + (long)y * stride,
                        stride,
                        stride);
                }
            }
        }
        finally
        {
            context.Unmap(staging, 0);
        }

        return new CapturedFrame
        {
            GdiDeviceName = gdiDeviceName,
            Left = left,
            Top = top,
            Width = width,
            Height = height,
            Format = format,
            Pixels = pixels,
            Output = colorInfo,
        };
    }

    internal static bool IsAllZero(byte[] pixels)
        => !MemoryMarshal.Cast<byte, ulong>(pixels.AsSpan()).ContainsAnyExcept(0UL);
}
