namespace Underdome.Server.Persistence.Entities;

/// <summary>File immagine (copertina o logo) salvato in <c>&lt;dati&gt;\media\</c> con deduplica SHA-256 (piano 019, par. 5.2; PN-10, FE-11).</summary>
// Req: PN-10, FE-11
public sealed class MediaFile
{
    public Guid Id { get; set; }

    /// <summary>Hash SHA-256 esadecimale lowercase (64 caratteri), unico.</summary>
    public required string Sha256 { get; set; }

    /// <summary>Tipo MIME verificato dai magic byte: <c>image/png</c>, <c>image/jpeg</c> o <c>image/webp</c>.</summary>
    public required string ContentType { get; set; }

    /// <summary>Nome file relativo nella cartella media (es. <c>&lt;sha256&gt;.png</c>): mai <c>..</c> o separatori.</summary>
    public required string RelativePath { get; set; }

    public long SizeBytes { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public DateTimeOffset UploadedAt { get; set; }

    public Guid? UploadedBy { get; set; }
}
