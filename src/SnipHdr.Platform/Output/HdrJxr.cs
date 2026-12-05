using SharpGen.Runtime.Win32;
using Vortice.WIC;

namespace SnipHdr.Platform.Output;

/// <summary>
/// HDR JPEG XR files through Windows' own encoder (WIC). The pixels go in exactly as Windows composed the screen:
/// FP16 scRGB (linear, BT.709 primaries, 1.0 = 80 nits), lossless. This is the format Windows itself uses for HDR
/// screenshots (Xbox Game Bar), and Windows Photos shows it as HDR.
/// </summary>
public static class HdrJxr
{
    /// <summary>Writes FP16 RGBA pixels (rows packed) to <paramref name="path"/>, lossless.</summary>
    public static void Write(string path, ReadOnlySpan<ushort> rgbaHalf, int width, int height)
    {
        if (rgbaHalf.Length < width * height * 4)
            throw new ArgumentException("Pixel buffer is smaller than width x height.", nameof(rgbaHalf));

        using var wic = new IWICImagingFactory();
        using IWICStream stream = wic.CreateStream(path, FileAccess.Write);
        using IWICBitmapEncoder encoder = wic.CreateEncoder(ContainerFormat.Wmp, stream, BitmapEncoderCacheOption.NoCache);
        using IWICBitmapFrameEncode frame = encoder.CreateNewFrame(out IPropertyBag2 options);
        options.Set("ImageQuality", 1.0f); // 1.0 = lossless (Vortice can't pass the boolean "Lossless" option)
        frame.Initialize(options);
        frame.SetSize((uint)width, (uint)height);
        Guid format = PixelFormat.Format64bppRGBAHalf;
        frame.SetPixelFormat(ref format);
        if (format != PixelFormat.Format64bppRGBAHalf)
            throw new InvalidOperationException("The JPEG XR encoder would not take FP16 pixels.");

        unsafe
        {
            fixed (ushort* pixels = rgbaHalf)
                frame.WritePixels((uint)height, (uint)(width * 8), (uint)(width * height * 8), pixels);
        }

        frame.Commit();
        encoder.Commit();
    }

    /// <summary>For checks: reads a JPEG XR file back as FP16 RGBA.</summary>
    public static (ushort[] RgbaHalf, int Width, int Height, Guid StoredFormat) Read(string path)
    {
        using var wic = new IWICImagingFactory();
        using IWICBitmapDecoder decoder = wic.CreateDecoderFromFileName(path);
        using IWICBitmapFrameDecode frame = decoder.GetFrame(0);
        Guid stored = frame.PixelFormat;
        int width = frame.Size.Width, height = frame.Size.Height;
        var pixels = new ushort[width * height * 4];
        using IWICFormatConverter converter = wic.CreateFormatConverter();
        converter.Initialize(frame, PixelFormat.Format64bppRGBAHalf, BitmapDitherType.None, null, 0, BitmapPaletteType.Custom);
        unsafe
        {
            fixed (ushort* p = pixels)
                converter.CopyPixels((uint)(width * 8), (uint)(pixels.Length * 2), (nint)p);
        }

        return (pixels, width, height, stored);
    }
}
