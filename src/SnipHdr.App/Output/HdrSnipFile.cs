using System.Diagnostics;
using System.Runtime.InteropServices;
using SnipHdr.Core;
using SnipHdr.Platform.Capture;
using SnipHdr.Platform.Output;

namespace SnipHdr.App.Output;

/// <summary>The HDR files "Save HDR file" can write; any combination.</summary>
[Flags]
internal enum HdrFileFormats
{
    None = 0,
    /// <summary>.jxr: the screen's own FP16 pixels, lossless. Windows Photos.</summary>
    JpegXr = 1,
    /// <summary>.avif: 10-bit PQ / BT.2020, YUV 4:4:4 coded losslessly (within 1 of 1023). Photos, Chrome, Edge.</summary>
    Avif = 2,
    /// <summary>" HDR.png": 16-bit PQ / BT.2020 with a cICP tag, lossless.</summary>
    Png = 4,
}

/// <summary>
/// "Save HDR file": the snipped area as the screen showed it, brightness above SDR white included, saved next to the
/// PNG under the same name, once per format ticked. The PNG (SDR) stays the main result: clipboard, notification and
/// editor use it.
/// </summary>
internal static class HdrSnipFile
{
    public static string Describe(HdrFileFormats formats) => string.Join(", ", new[]
    {
        formats.HasFlag(HdrFileFormats.JpegXr) ? "JPEG XR" : null,
        formats.HasFlag(HdrFileFormats.Avif) ? "AVIF" : null,
        formats.HasFlag(HdrFileFormats.Png) ? "PNG" : null,
    }.OfType<string>());

    /// <summary>Writes one file per format (each on its own; one failing doesn't stop the others) and logs each.</summary>
    public static void Save(IReadOnlyList<MonitorCapture> captures, PixelRect area, string pngPath, HdrFileFormats formats)
    {
        if (formats == HdrFileFormats.None)
            return;

        ushort[]? frame;
        try
        {
            frame = Compose(captures, area);
        }
        catch (Exception e)
        {
            Program.Log($"HDR files not saved: {e.Message}");
            return;
        }

        if (frame is null)
            return;

        string stem = Path.Combine(Path.GetDirectoryName(pngPath)!, Path.GetFileNameWithoutExtension(pngPath));
        var whole = PixelRect.FromSize(0, 0, area.Width, area.Height);

        if (formats.HasFlag(HdrFileFormats.JpegXr))
            Write("JPEG XR", stem + ".jxr", path => HdrJxr.Write(path, frame, area.Width, area.Height));

        if (formats.HasFlag(HdrFileFormats.Avif))
        {
            Write("AVIF", stem + ".avif", path =>
            {
                if (!HdrAvif.IsAvailable)
                    throw new InvalidOperationException("sniphdr_avif.dll is missing");
                File.WriteAllBytes(path, HdrAvif.Encode(Hdr10Pixels.FromScRgb(frame, area.Width, whole, bits: 10)));
            });
        }

        if (formats.HasFlag(HdrFileFormats.Png))
            Write("PNG", stem + " HDR.png", path => File.WriteAllBytes(path, PngEncoder.EncodeHdr(Hdr10Pixels.FromScRgb(frame, area.Width, whole, bits: 16))));
    }

    private static void Write(string format, string path, Action<string> write)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            write(path);
            Program.Log($"HDR {format} saved {path}: {new FileInfo(path).Length / 1024:N0} KB in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
        }
        catch (Exception e)
        {
            Program.Log($"HDR {format} not saved: {e.Message}");
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The area's FP16 scRGB pixels (RGBA, opaque), from the HDR frames of the monitors it covers; gaps between
    /// monitors stay black. Null (logged) if part of it is on a monitor without HDR.
    /// </summary>
    private static ushort[]? Compose(IReadOnlyList<MonitorCapture> captures, PixelRect area)
    {
        ushort one = BitConverter.HalfToUInt16Bits((Half)1);
        var pixels = new ushort[area.Width * area.Height * 4];
        for (int i = 3; i < pixels.Length; i += 4)
            pixels[i] = one;

        bool any = false;
        foreach (MonitorCapture capture in captures)
        {
            var frame = PixelRect.FromSize(capture.Frame.Left, capture.Frame.Top, capture.Frame.Width, capture.Frame.Height);
            PixelRect part = frame.Intersect(area);
            if (part.IsEmpty)
                continue;
            if (!capture.IsHdr)
            {
                Program.Log("HDR files not saved: the snip covers a monitor without HDR");
                return null;
            }

            ReadOnlySpan<ushort> source = MemoryMarshal.Cast<byte, ushort>(capture.Frame.Pixels);
            for (int y = 0; y < part.Height; y++)
            {
                ReadOnlySpan<ushort> row = source.Slice(((part.Top - frame.Top + y) * frame.Width + part.Left - frame.Left) * 4, part.Width * 4);
                Span<ushort> target = pixels.AsSpan(((part.Top - area.Top + y) * area.Width + part.Left - area.Left) * 4, part.Width * 4);
                row.CopyTo(target);
                for (int x = 3; x < target.Length; x += 4)
                    target[x] = one; // opaque, whatever the capture's alpha was
            }

            any = true;
        }

        return any ? pixels : null;
    }
}
