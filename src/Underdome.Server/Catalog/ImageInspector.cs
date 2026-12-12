using System.Buffers.Binary;

namespace Underdome.Server.Catalog;

/// <summary>Metadati verificati di un'immagine decodificata dai magic byte (piano 019, par. 5.3; Q36, Q49).</summary>
public sealed record ImageMetadata(string ContentType, string Extension, int Width, int Height);

/// <summary>Esito dell'ispezione pura di un flusso immagine.</summary>
public readonly record struct ImageInspectionResult(bool IsValid, ImageMetadata? Metadata, string? Error)
{
    public static ImageInspectionResult Ok(ImageMetadata metadata) => new(true, metadata, null);

    public static ImageInspectionResult Fail(string error) => new(false, null, error);
}

/// <summary>
/// Parser puro (zero librerie esterne/native, Q36) dei magic byte e delle dimensioni reali per
/// <b>PNG</b>, <b>JPEG</b> e <b>WebP</b> (piano 019, par. 5.3; PN-10, FE-11, Q49).
/// Rifiuta SVG, HTML, GIF, BMP, PDF, eseguibili, file troncati o malformati e immagini fuori dimensione.
/// </summary>
// Req: PN-10, FE-11
public static class ImageInspector
{
    private const int MaxJpegMarkers = 4096;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> IhdrChunkType => "IHDR"u8;

    private static ReadOnlySpan<byte> RiffSignature => "RIFF"u8;

    private static ReadOnlySpan<byte> WebpSignature => "WEBP"u8;

    private static ReadOnlySpan<byte> Vp8Chunk => "VP8 "u8;

    private static ReadOnlySpan<byte> Vp8LChunk => "VP8L"u8;

    private static ReadOnlySpan<byte> Vp8XChunk => "VP8X"u8;

    /// <summary>Verifica formato (magic byte) e dimensioni reali dell'immagine.</summary>
    public static ImageInspectionResult Inspect(ReadOnlySpan<byte> data, int maxDimensionPx)
    {
        if (data.IsEmpty)
        {
            return ImageInspectionResult.Fail("Il file immagine e' vuoto.");
        }

        ImageInspectionResult result;
        if (data.Length >= 8 && data[..8].SequenceEqual(PngSignature))
        {
            result = InspectPng(data);
        }
        else if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            result = InspectJpeg(data);
        }
        else if (data.Length >= 12 && data[..4].SequenceEqual(RiffSignature) && data[8..12].SequenceEqual(WebpSignature))
        {
            result = InspectWebp(data);
        }
        else
        {
            return ImageInspectionResult.Fail("Formato immagine non supportato. Sono ammessi solo PNG, JPEG e WebP.");
        }

        if (!result.IsValid || result.Metadata is null)
        {
            return result;
        }

        if (result.Metadata.Width <= 0 || result.Metadata.Height <= 0)
        {
            return ImageInspectionResult.Fail("Dimensioni immagine non valide.");
        }

        if (result.Metadata.Width > maxDimensionPx || result.Metadata.Height > maxDimensionPx)
        {
            return ImageInspectionResult.Fail($"Immagine troppo grande ({result.Metadata.Width}x{result.Metadata.Height}): massimo consentito {maxDimensionPx}x{maxDimensionPx} px.");
        }

        return result;
    }

    private static ImageInspectionResult InspectPng(ReadOnlySpan<byte> data)
    {
        // Signature (8) + chunk length (4) + "IHDR" (4) + IHDR payload (13) + CRC (4) = 33 bytes min
        if (data.Length < 33)
        {
            return ImageInspectionResult.Fail("File PNG troncato o malformato.");
        }

        var chunkLength = BinaryPrimitives.ReadUInt32BigEndian(data[8..12]);
        if (chunkLength != 13 || !data[12..16].SequenceEqual(IhdrChunkType))
        {
            return ImageInspectionResult.Fail("Header PNG IHDR mancante o non valido.");
        }

        var rawWidth = BinaryPrimitives.ReadUInt32BigEndian(data[16..20]);
        var rawHeight = BinaryPrimitives.ReadUInt32BigEndian(data[20..24]);
        if (rawWidth == 0 || rawHeight == 0 || rawWidth > int.MaxValue || rawHeight > int.MaxValue)
        {
            return ImageInspectionResult.Fail("Dimensioni PNG non valide.");
        }

        return ImageInspectionResult.Ok(new ImageMetadata("image/png", ".png", (int)rawWidth, (int)rawHeight));
    }

    private static ImageInspectionResult InspectJpeg(ReadOnlySpan<byte> data)
    {
        var offset = 2; // Dopo SOI (FF D8)
        var markers = 0;

        while (offset < data.Length && markers < MaxJpegMarkers)
        {
            markers++;

            // Cerca il prefisso marker 0xFF (con eventuali byte di riempimento 0xFF)
            if (data[offset] != 0xFF)
            {
                return ImageInspectionResult.Fail("File JPEG malformato.");
            }

            while (offset < data.Length && data[offset] == 0xFF)
            {
                offset++;
            }

            if (offset >= data.Length)
            {
                return ImageInspectionResult.Fail("File JPEG troncato.");
            }

            var marker = data[offset++];

            // Marker senza lunghezza: byte stuffing (0x00), TEM (0x01), RST0..RST7 (0xD0..0xD7), SOI (0xD8)
            if (marker == 0x00 || marker == 0x01 || marker == 0xD8 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue;
            }

            // EOI (0xD9) o SOS (0xDA): il SOF deve precedere i dati di scansione
            if (marker == 0xD9 || marker == 0xDA)
            {
                return ImageInspectionResult.Fail("Header dimensioni JPEG (SOF) non trovato.");
            }

            if (offset + 2 > data.Length)
            {
                return ImageInspectionResult.Fail("Segmento JPEG troncato.");
            }

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(data[offset..(offset + 2)]);
            if (segmentLength < 2 || offset + segmentLength > data.Length)
            {
                return ImageInspectionResult.Fail("Lunghezza segmento JPEG non valida.");
            }

            if (IsSofMarker(marker))
            {
                // segmentLength (2) + precision (1) + height (2) + width (2) = 7 byte minimi
                if (segmentLength < 7)
                {
                    return ImageInspectionResult.Fail("Segmento SOF JPEG troncato.");
                }

                var height = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 3)..(offset + 5)]);
                var width = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 5)..(offset + 7)]);
                if (width == 0 || height == 0)
                {
                    return ImageInspectionResult.Fail("Dimensioni JPEG non valide.");
                }

                return ImageInspectionResult.Ok(new ImageMetadata("image/jpeg", ".jpg", width, height));
            }

            offset += segmentLength;
        }

        return ImageInspectionResult.Fail("Header dimensioni JPEG non trovato o file corrotto.");
    }

    private static bool IsSofMarker(byte marker)
        => marker is 0xC0 or 0xC1 or 0xC2 or 0xC3
            or 0xC5 or 0xC6 or 0xC7
            or 0xC9 or 0xCA or 0xCB
            or 0xCD or 0xCE or 0xCF;

    private static ImageInspectionResult InspectWebp(ReadOnlySpan<byte> data)
    {
        // RIFF (4) + fileSize (4) + WEBP (4) + FourCC (4) + chunkSize (4) = 20 bytes
        if (data.Length < 20)
        {
            return ImageInspectionResult.Fail("File WebP troncato.");
        }

        var fourCc = data[12..16];

        if (fourCc.SequenceEqual(Vp8Chunk))
        {
            // Lossy VP8: 20 header + 3 frame tag + 3 start code (9D 01 2A) + 2 width + 2 height = 30 bytes
            if (data.Length < 30)
            {
                return ImageInspectionResult.Fail("Header WebP VP8 troncato.");
            }

            // Bit 0 di frame tag == 0 indica keyframe; start code 9D 01 2A ai byte 23..25
            if ((data[20] & 0x01) != 0 || data[23] != 0x9D || data[24] != 0x01 || data[25] != 0x2A)
            {
                return ImageInspectionResult.Fail("Header WebP VP8 non valido.");
            }

            var width = BinaryPrimitives.ReadUInt16LittleEndian(data[26..28]) & 0x3FFF;
            var height = BinaryPrimitives.ReadUInt16LittleEndian(data[28..30]) & 0x3FFF;
            if (width == 0 || height == 0)
            {
                return ImageInspectionResult.Fail("Dimensioni WebP VP8 non valide.");
            }

            return ImageInspectionResult.Ok(new ImageMetadata("image/webp", ".webp", width, height));
        }

        if (fourCc.SequenceEqual(Vp8LChunk))
        {
            // Lossless VP8L: 20 header + 1 signature (0x2F) + 4 bits (14-bit width-1, 14-bit height-1) = 25 bytes
            if (data.Length < 25 || data[20] != 0x2F)
            {
                return ImageInspectionResult.Fail("Header WebP VP8L non valido.");
            }

            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..25]);
            var width = (int)(bits & 0x3FFF) + 1;
            var height = (int)((bits >> 14) & 0x3FFF) + 1;
            return ImageInspectionResult.Ok(new ImageMetadata("image/webp", ".webp", width, height));
        }

        if (fourCc.SequenceEqual(Vp8XChunk))
        {
            // Extended VP8X: 20 header + 4 flags/reserved + 3 width-1 + 3 height-1 = 30 bytes
            if (data.Length < 30)
            {
                return ImageInspectionResult.Fail("Header WebP VP8X troncato.");
            }

            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(data[16..20]);
            if (chunkSize < 10)
            {
                return ImageInspectionResult.Fail("Header WebP VP8X non valido.");
            }

            var width = (data[24] | (data[25] << 8) | (data[26] << 16)) + 1;
            var height = (data[27] | (data[28] << 8) | (data[29] << 16)) + 1;
            return ImageInspectionResult.Ok(new ImageMetadata("image/webp", ".webp", width, height));
        }

        return ImageInspectionResult.Fail("Chunk WebP non supportato o malformato.");
    }
}
