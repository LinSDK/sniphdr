using System.Buffers.Binary;

namespace SnipHdr.Core;

/// <summary>
/// Builds the CF_DIBV5 clipboard format: a BITMAPV5HEADER followed by bottom-up 32-bit BGRA rows, tagged sRGB.
/// Windows makes CF_DIB and CF_BITMAP from it for older apps.
/// </summary>
public static class DibV5
{
    public const int HeaderSize = 124;

    public static byte[] FromBgra(int width, int height, ReadOnlySpan<byte> bgra)
    {
        int rowBytes = width * 4;
        if (bgra.Length < rowBytes * height)
            throw new ArgumentException("Pixel buffer is smaller than width x height.", nameof(bgra));

        var dib = new byte[HeaderSize + rowBytes * height];
        Span<byte> h = dib;
        BinaryPrimitives.WriteInt32LittleEndian(h[0..], HeaderSize);      // bV5Size
        BinaryPrimitives.WriteInt32LittleEndian(h[4..], width);
        BinaryPrimitives.WriteInt32LittleEndian(h[8..], height);          // positive: bottom-up
        BinaryPrimitives.WriteUInt16LittleEndian(h[12..], 1);             // planes
        BinaryPrimitives.WriteUInt16LittleEndian(h[14..], 32);            // bits per pixel
        BinaryPrimitives.WriteInt32LittleEndian(h[16..], 3);              // BI_BITFIELDS
        BinaryPrimitives.WriteInt32LittleEndian(h[20..], rowBytes * height);
        BinaryPrimitives.WriteInt32LittleEndian(h[24..], 3780);           // 96 dpi, in pixels per metre
        BinaryPrimitives.WriteInt32LittleEndian(h[28..], 3780);
        BinaryPrimitives.WriteUInt32LittleEndian(h[40..], 0x00FF0000);    // red mask
        BinaryPrimitives.WriteUInt32LittleEndian(h[44..], 0x0000FF00);    // green mask
        BinaryPrimitives.WriteUInt32LittleEndian(h[48..], 0x000000FF);    // blue mask
        BinaryPrimitives.WriteUInt32LittleEndian(h[52..], 0xFF000000);    // alpha mask
        BinaryPrimitives.WriteUInt32LittleEndian(h[56..], 0x73524742);    // LCS_sRGB ('sRGB')
        BinaryPrimitives.WriteInt32LittleEndian(h[108..], 4);             // LCS_GM_IMAGES

        for (int y = 0; y < height; y++)
            bgra.Slice(y * rowBytes, rowBytes).CopyTo(dib.AsSpan(HeaderSize + (height - 1 - y) * rowBytes));
        return dib;
    }
}
