using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace SnipHdr.Core;

/// <summary>Minimal PNG writer: 8-bit RGB for opaque images, RGBA when any pixel is see-through; 16-bit HDR PNG.</summary>
public static class PngEncoder
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static void WriteBgra(string path, int width, int height, ReadOnlySpan<byte> bgra)
    {
        using FileStream file = File.Create(path);
        Encode(file, width, height, bgra);
    }

    public static byte[] EncodeBgra(int width, int height, ReadOnlySpan<byte> bgra)
    {
        using var memory = new MemoryStream();
        Encode(memory, width, height, bgra);
        return memory.ToArray();
    }

    public static void Encode(Stream output, int width, int height, ReadOnlySpan<byte> bgra)
    {
        if (bgra.Length < width * height * 4)
            throw new ArgumentException("Pixel buffer is smaller than width x height.", nameof(bgra));

        bool withAlpha = HasTransparency(bgra[..(width * height * 4)]);
        int channels = withAlpha ? 4 : 3;
        output.Write(Signature);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;                          // bits per channel
        header[9] = (byte)(withAlpha ? 6 : 2);  // RGBA or RGB
        WriteChunk(output, "IHDR", header);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[1 + width * channels]; // leading 0 = no filter
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> source = bgra.Slice(y * width * 4, width * 4);
                for (int x = 0, o = 1; x < width; x++, o += channels)
                {
                    row[o] = source[x * 4 + 2];
                    row[o + 1] = source[x * 4 + 1];
                    row[o + 2] = source[x * 4];
                    if (withAlpha)
                        row[o + 3] = source[x * 4 + 3];
                }

                zlib.Write(row);
            }
        }

        WriteChunk(output, "IDAT", compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(output, "IEND", []);
    }

    /// <summary>
    /// HDR PNG: 16-bit RGB holding PQ / BT.2020 code values, tagged with a cICP chunk (BT.2020 primaries, PQ, RGB,
    /// full range) so HDR-aware viewers show it as HDR, plus cLLi with the content light levels.
    /// </summary>
    public static byte[] EncodeHdr(Hdr10Pixels.Result image)
    {
        if (image.Bits != 16)
            throw new ArgumentException("HDR PNG needs 16-bit code values.", nameof(image));
        int width = image.Width, height = image.Height;
        using var output = new MemoryStream();
        output.Write(Signature);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 16; // bits per channel
        header[9] = 2;  // RGB
        WriteChunk(output, "IHDR", header);
        WriteChunk(output, "cICP", [9 /* BT.2020 */, 16 /* PQ */, 0 /* RGB */, 1 /* full range */]);
        var light = new byte[8]; // in 0.0001 nits
        BinaryPrimitives.WriteUInt32BigEndian(light, (uint)Math.Min(image.MaxCll * 10000L, uint.MaxValue));
        BinaryPrimitives.WriteUInt32BigEndian(light.AsSpan(4), (uint)Math.Min(image.MaxFall * 10000L, uint.MaxValue));
        WriteChunk(output, "cLLi", light);

        // Each row "Up"-filtered (minus the row above): screenshots repeat a lot vertically, so this compresses well.
        int stride = width * 6;
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var previous = new byte[stride];
            var current = new byte[stride];
            var row = new byte[1 + stride];
            row[0] = 2; // Up
            for (int y = 0; y < height; y++)
            {
                for (int i = 0; i < width * 3; i++)
                    BinaryPrimitives.WriteUInt16BigEndian(current.AsSpan(i * 2), image.Rgb[y * width * 3 + i]);
                for (int i = 0; i < stride; i++)
                    row[1 + i] = (byte)(current[i] - previous[i]);
                zlib.Write(row);
                (previous, current) = (current, previous);
            }
        }

        WriteChunk(output, "IDAT", compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static bool HasTransparency(ReadOnlySpan<byte> bgra)
    {
        for (int i = 3; i < bgra.Length; i += 4)
        {
            if (bgra[i] != 255)
                return true;
        }

        return false;
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
        stream.Write(buffer);

        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);

        uint crc = Update(0xFFFFFFFF, typeBytes);
        crc = Update(crc, data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(buffer, crc);
        stream.Write(buffer);
    }

    private static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }

        return table;
    }
}
