using System.Buffers.Binary;

namespace Underdome.Server.Tests.Panel;

/// <summary>Generatore di immagini minimali valide (PNG, JPEG, WebP) per i test del catalogo (piano 019, Q36, Q49).</summary>
internal static class TestImageFactory
{
    /// <summary>Crea un header PNG minimo valido con chunk IHDR e dimensioni esatte.</summary>
    public static byte[] CreatePng(int width, int height, byte extraByte = 0)
    {
        var data = new byte[33];
        // PNG signature
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(data, 0);
        // IHDR length = 13
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8, 4), 13);
        // "IHDR"
        "IHDR"u8.CopyTo(data.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20, 4), (uint)height);
        data[24] = 8; // bit depth
        data[25] = 6; // RGBA
        data[26] = 0; // compression
        data[27] = 0; // filter
        data[28] = extraByte; // interlace / salt per variare SHA-256 nei test
        return data;
    }

    /// <summary>Crea un JPEG minimo valido con APP0 + SOF0 (o SOF2 progressivo) e dimensioni esatte.</summary>
    public static byte[] CreateJpeg(int width, int height, byte sofMarker = 0xC0)
    {
        using var ms = new MemoryStream();
        // SOI
        ms.Write([0xFF, 0xD8]);
        // APP0 segment (length = 16)
        ms.Write([0xFF, 0xE0, 0x00, 0x10]);
        ms.Write("JFIF\0"u8);
        ms.Write([0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00]);
        // SOF segment (length = 11: 2 len + 1 precision + 2 height + 2 width + 1 components + 3 comp)
        ms.Write([0xFF, sofMarker, 0x00, 0x0B, 0x08]);
        Span<byte> dims = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(dims[..2], (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(dims[2..4], (ushort)width);
        ms.Write(dims);
        ms.Write([0x01, 0x01, 0x11, 0x00]);
        // EOI
        ms.Write([0xFF, 0xD9]);
        return ms.ToArray();
    }

    /// <summary>Crea un WebP lossy (VP8) minimo valido con dimensioni esatte.</summary>
    public static byte[] CreateWebpVp8(int width, int height)
    {
        var data = new byte[30];
        "RIFF"u8.CopyTo(data.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), 22);
        "WEBP"u8.CopyTo(data.AsSpan(8, 4));
        "VP8 "u8.CopyTo(data.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16, 4), 10);
        // Frame tag (keyframe = bit 0 == 0)
        data[20] = 0x10;
        data[21] = 0x00;
        data[22] = 0x00;
        // Start code
        data[23] = 0x9D;
        data[24] = 0x01;
        data[25] = 0x2A;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26, 2), (ushort)(width & 0x3FFF));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28, 2), (ushort)(height & 0x3FFF));
        return data;
    }

    /// <summary>Crea un WebP lossless (VP8L) minimo valido con dimensioni esatte.</summary>
    public static byte[] CreateWebpVp8L(int width, int height)
    {
        var data = new byte[25];
        "RIFF"u8.CopyTo(data.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), 17);
        "WEBP"u8.CopyTo(data.AsSpan(8, 4));
        "VP8L"u8.CopyTo(data.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16, 4), 5);
        data[20] = 0x2F; // VP8L signature
        var bits = (uint)((width - 1) & 0x3FFF) | ((uint)((height - 1) & 0x3FFF) << 14);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(21, 4), bits);
        return data;
    }

    /// <summary>Crea un WebP extended (VP8X) minimo valido con dimensioni esatte.</summary>
    public static byte[] CreateWebpVp8X(int width, int height)
    {
        var data = new byte[30];
        "RIFF"u8.CopyTo(data.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), 22);
        "WEBP"u8.CopyTo(data.AsSpan(8, 4));
        "VP8X"u8.CopyTo(data.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16, 4), 10);
        // Flags + reserved (bytes 20..23 = 0)
        var wMinus1 = width - 1;
        var hMinus1 = height - 1;
        data[24] = (byte)(wMinus1 & 0xFF);
        data[25] = (byte)((wMinus1 >> 8) & 0xFF);
        data[26] = (byte)((wMinus1 >> 16) & 0xFF);
        data[27] = (byte)(hMinus1 & 0xFF);
        data[28] = (byte)((hMinus1 >> 8) & 0xFF);
        data[29] = (byte)((hMinus1 >> 16) & 0xFF);
        return data;
    }
}
