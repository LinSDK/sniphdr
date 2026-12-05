using System.Runtime.InteropServices;
using SnipHdr.Core;

namespace SnipHdr.Platform.Output;

/// <summary>
/// HDR AVIF files through libavif (with the libaom AV1 encoder), via sniphdr_avif.dll. Files are 10-bit 4:4:4,
/// tagged BT.2020 primaries, PQ transfer and the content light levels, so HDR-aware viewers (Windows Photos,
/// Chrome, Edge) show them with their full brightness.
/// </summary>
public static class HdrAvif
{
    private const string Library = "sniphdr_avif";

    /// <summary>
    /// Quality 0-100 (libavif scale); 100 codes the YUV losslessly, so the only loss is RGB to YUV rounding (at most
    /// 1 of 1023). Read back by Windows' decoder (as Photos does), 4K: 99.8% of values within 4%, about 2.1 MB.
    /// Lossy for comparison: 98 = 0.9 MB, worst 100 nits off on text edges.
    /// </summary>
    public const int DefaultQuality = 100;

    /// <summary>
    /// YUV 4:4:4: full-resolution colour (sharp text), and read correctly by Windows' decoder. Truly lossless RGB
    /// (identity matrix) is not: Windows ignores the tag and Photos shows the picture red.
    /// </summary>
    public const Layout DefaultLayout = Layout.Yuv444;

    /// <summary>libaom speed 0-10; 8 encodes a 4K screenshot in about half a second.</summary>
    public const int DefaultSpeed = 8;

    public static bool IsAvailable
    {
        get
        {
            try { return Version.Length > 0; }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
        }
    }

    /// <summary>libavif's version and codecs.</summary>
    public static string Version => Marshal.PtrToStringAnsi(NativeVersion()) ?? "";

    /// <summary>How the pixels are stored. Windows' AV1 decoder (Photos) ignores <see cref="Rgb"/>'s tag and shows it red.</summary>
    public enum Layout { Yuv444 = 0, Rgb = 1, Yuv420 = 2 }

    public static byte[] Encode(Hdr10Pixels.Result image, int quality = DefaultQuality, Layout layout = DefaultLayout, int speed = DefaultSpeed)
    {
        int code = NativeEncode(image.Rgb, (uint)image.Width, (uint)image.Height,
            (ushort)Math.Clamp(image.MaxCll, 0, ushort.MaxValue), (ushort)Math.Clamp(image.MaxFall, 0, ushort.MaxValue),
            quality, (int)layout, speed, Environment.ProcessorCount, out IntPtr data, out nuint size);
        try
        {
            if (code != 0)
                throw new InvalidOperationException($"libavif could not encode the image (code {code}).");
            var bytes = new byte[(int)size];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            if (data != IntPtr.Zero)
                NativeFree(data);
        }
    }

    /// <summary>A decoded file and its tags (for checks).</summary>
    public sealed record Decoded(ushort[] Rgb, int Width, int Height, int Depth, int Primaries, int Transfer, int Matrix,
        bool FullRange, int MaxCll, int MaxFall, int YuvFormat);

    public static Decoded Decode(byte[] file)
    {
        int code = NativeDecode(file, (nuint)file.Length, out IntPtr rgb, out uint width, out uint height, out int depth,
            out int primaries, out int transfer, out int matrix, out int fullRange, out int maxCll, out int maxFall, out int yuvFormat);
        try
        {
            if (code != 0)
                throw new InvalidOperationException($"libavif could not decode the file (code {code}).");
            var pixels = new ushort[(int)(width * height * 3)];
            unsafe { new ReadOnlySpan<ushort>((void*)rgb, pixels.Length).CopyTo(pixels); }
            return new Decoded(pixels, (int)width, (int)height, depth, primaries, transfer, matrix, fullRange != 0, maxCll, maxFall, yuvFormat);
        }
        finally
        {
            if (rgb != IntPtr.Zero)
                NativeFree(rgb);
        }
    }

    [DllImport(Library, EntryPoint = "sniphdr_avif_encode", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeEncode(ushort[] rgb10, uint width, uint height, ushort maxCll, ushort maxFall,
        int quality, int layout, int speed, int threads, out IntPtr data, out nuint size);

    [DllImport(Library, EntryPoint = "sniphdr_avif_decode", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeDecode(byte[] file, nuint fileSize, out IntPtr rgb10, out uint width, out uint height,
        out int depth, out int primaries, out int transfer, out int matrix, out int fullRange, out int maxCll, out int maxFall, out int yuvFormat);

    [DllImport(Library, EntryPoint = "sniphdr_avif_free", CallingConvention = CallingConvention.Cdecl)]
    private static extern void NativeFree(IntPtr data);

    [DllImport(Library, EntryPoint = "sniphdr_avif_version", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr NativeVersion();
}
