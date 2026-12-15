using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Domain.Stations;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Catalog;

/// <summary>Esito del caricamento di un file immagine (piano 019, par. 5.3).</summary>
public enum MediaUploadStatus
{
    Saved,
    Invalid,
    PayloadTooLarge,
}

/// <summary>Risultato di <see cref="IMediaStorageService.SaveAsync"/>.</summary>
public sealed record MediaUploadResult(
    MediaUploadStatus Status,
    MediaFile? File,
    string? Error,
    bool WasDeduplicated = false)
{
    public static MediaUploadResult Saved(MediaFile file, bool deduplicated)
        => new(MediaUploadStatus.Saved, file, null, deduplicated);

    public static MediaUploadResult Invalid(string error)
        => new(MediaUploadStatus.Invalid, null, error);

    public static MediaUploadResult TooLarge(long maxBytes)
        => new(MediaUploadStatus.PayloadTooLarge, null, $"Il file supera la dimensione massima consentita di {maxBytes} byte.");
}

/// <summary>Esito della ricerca di un file immagine in lettura.</summary>
public enum MediaReadStatus
{
    Found,
    InvalidHash,
    NotFound,
}

/// <summary>Risultato di apertura in lettura di un file immagine (il chiamante chiude <see cref="Stream"/>).</summary>
public sealed record MediaReadResult(
    MediaReadStatus Status,
    Stream? Stream,
    string? ContentType,
    string? Sha256,
    long SizeBytes)
{
    public static MediaReadResult InvalidHash() => new(MediaReadStatus.InvalidHash, null, null, null, 0);

    public static MediaReadResult NotFound() => new(MediaReadStatus.NotFound, null, null, null, 0);

    public static MediaReadResult Found(Stream stream, string contentType, string sha256, long sizeBytes)
        => new(MediaReadStatus.Found, stream, contentType, sha256, sizeBytes);
}

/// <summary>Storage sicuro content-addressed per copertine e loghi del catalogo (piano 019, par. 5.3; PN-10, FE-11, Q49).</summary>
// Req: PN-10, FE-11, SC-13, NF-06
public interface IMediaStorageService
{
    Task<MediaUploadResult> SaveAsync(Stream content, long? declaredLength, Guid operatorId, CancellationToken cancellationToken = default);

    /// <summary>Come il caricamento da file, ma con l'origine indicata (piano 048, par. 5.7): per
    /// <see cref="RemoteMediaSource"/> l'audit di un file nuovo e' <c>MediaFetchedFromUrl</c> con la provenienza.</summary>
    Task<MediaUploadResult> SaveAsync(Stream content, long? declaredLength, Guid operatorId, MediaSource source, CancellationToken cancellationToken = default);

    Task<MediaReadResult> TryOpenForPanelAsync(string sha256, CancellationToken cancellationToken = default);

    Task<MediaReadResult> TryOpenForAgentAsync(Guid stationId, string sha256, CancellationToken cancellationToken = default);
}

/// <summary>Implementazione su file system + SQLite di <see cref="IMediaStorageService"/>.</summary>
// Req: PN-10, FE-11, SC-13, NF-06
public sealed class MediaStorageService : IMediaStorageService
{
    private readonly UnderdomeDbContext _db;
    private readonly IAuditWriter _audit;
    private readonly DataPaths _paths;
    private readonly CatalogOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<MediaStorageService> _logger;

    public MediaStorageService(
        UnderdomeDbContext db,
        IAuditWriter audit,
        DataPaths paths,
        IOptions<CatalogOptions> options,
        TimeProvider time,
        ILogger<MediaStorageService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _db = db;
        _audit = audit;
        _paths = paths;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    /// <summary>Verifica rigorosamente che <paramref name="sha256"/> sia esattamente 64 caratteri hex lowercase (<c>[0-9a-f]{64}</c>).</summary>
    public static bool IsValidSha256(string? sha256)
    {
        if (string.IsNullOrEmpty(sha256) || sha256.Length != 64)
        {
            return false;
        }

        foreach (var ch in sha256)
        {
            if (ch is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    public Task<MediaUploadResult> SaveAsync(
        Stream content,
        long? declaredLength,
        Guid operatorId,
        CancellationToken cancellationToken = default)
        => SaveAsync(content, declaredLength, operatorId, MediaSource.Upload, cancellationToken);

    // Req: PN-10, FE-11, NF-06, D-35, NF-09
    public async Task<MediaUploadResult> SaveAsync(
        Stream content,
        long? declaredLength,
        Guid operatorId,
        MediaSource source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(source);

        if (declaredLength is > 0 && declaredLength.Value > _options.MaxMediaBytes)
        {
            CatalogLog.MediaRejected(_logger, "declared-length-exceeded");
            return MediaUploadResult.TooLarge(_options.MaxMediaBytes);
        }

        var maxRead = checked((int)_options.MaxMediaBytes + 1);
        using var buffer = new MemoryStream(declaredLength is > 0 && declaredLength.Value <= _options.MaxMediaBytes ? (int)declaredLength.Value : 0);
        var chunk = new byte[81920];
        var totalRead = 0;

        while (true)
        {
            var toRead = Math.Min(chunk.Length, maxRead - totalRead);
            var read = await content.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > _options.MaxMediaBytes)
            {
                CatalogLog.MediaRejected(_logger, "payload-too-large");
                return MediaUploadResult.TooLarge(_options.MaxMediaBytes);
            }

            buffer.Write(chunk, 0, read);
        }

        if (totalRead == 0)
        {
            CatalogLog.MediaRejected(_logger, "empty-file");
            return MediaUploadResult.Invalid("Il file immagine e' vuoto.");
        }

        var data = buffer.ToArray();
        var inspection = ImageInspector.Inspect(data, _options.MaxImageDimensionPx);
        if (!inspection.IsValid || inspection.Metadata is null)
        {
            var reason = inspection.Error ?? "File immagine non valido.";
            CatalogLog.MediaRejected(_logger, reason);
            return MediaUploadResult.Invalid(reason);
        }

        var metadata = inspection.Metadata;
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(data));
        var mediaDir = ResolveMediaDirectory();

        var existing = await _db.MediaFiles.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Sha256 == sha256, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            var existingPath = TryResolveSafeFilePath(mediaDir, existing.RelativePath);
            if (existingPath is not null && !File.Exists(existingPath))
            {
                await WriteFileAtomicallyAsync(mediaDir, existingPath, data, cancellationToken).ConfigureAwait(false);
            }

            CatalogLog.MediaDeduplicated(_logger, sha256);
            return MediaUploadResult.Saved(existing, deduplicated: true);
        }

        var relativePath = sha256 + metadata.Extension;
        var finalPath = TryResolveSafeFilePath(mediaDir, relativePath)
            ?? throw new InvalidOperationException("Percorso media generato non valido.");

        await WriteFileAtomicallyAsync(mediaDir, finalPath, data, cancellationToken).ConfigureAwait(false);

        var entity = new MediaFile
        {
            Id = Guid.NewGuid(),
            Sha256 = sha256,
            ContentType = metadata.ContentType,
            RelativePath = relativePath,
            SizeBytes = data.LongLength,
            Width = metadata.Width,
            Height = metadata.Height,
            UploadedAt = _time.GetUtcNow(),
            UploadedBy = operatorId,
        };

        _db.MediaFiles.Add(entity);
        try
        {
            if (source is RemoteMediaSource remote)
            {
                await _audit.WriteAsync(
                    Actor.Operator(operatorId),
                    AuditActions.MediaFetchedFromUrl,
                    "MediaFile",
                    entity.Id.ToString(),
                    BuildRemoteAuditDetails(entity, remote.Provenance, deduplicated: false),
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _audit.WriteAsync(
                    Actor.Operator(operatorId),
                    AuditActions.MediaUploaded,
                    "MediaFile",
                    entity.Id.ToString(),
                    new
                    {
                        sha256 = entity.Sha256,
                        contentType = entity.ContentType,
                        sizeBytes = entity.SizeBytes,
                        width = entity.Width,
                        height = entity.Height,
                    },
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (DbUpdateException)
        {
            // Upload concorrente dello stesso SHA-256: restituisce il record gia' inserito.
            // Si scarta anche la voce di audit rimasta in sospeso: il record e' di un altro salvataggio.
            _db.ChangeTracker.Clear();
            var concurrent = await _db.MediaFiles.AsNoTracking()
                .SingleOrDefaultAsync(m => m.Sha256 == sha256, cancellationToken)
                .ConfigureAwait(false);
            if (concurrent is not null)
            {
                CatalogLog.MediaDeduplicated(_logger, sha256);
                return MediaUploadResult.Saved(concurrent, deduplicated: true);
            }

            throw;
        }

        CatalogLog.MediaSaved(_logger, entity.Sha256, entity.ContentType, entity.SizeBytes, entity.Width, entity.Height);
        return MediaUploadResult.Saved(entity, deduplicated: false);
    }

    /// <summary>Dettagli dell'audit <c>MediaFetchedFromUrl</c> (piano 048, par. 5.7): mai query, frammento o corpo.</summary>
    internal static object BuildRemoteAuditDetails(MediaFile file, RemoteMediaProvenance provenance, bool deduplicated)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(provenance);
        return new
        {
            sha256 = file.Sha256,
            contentType = file.ContentType,
            sizeBytes = file.SizeBytes,
            width = file.Width,
            height = file.Height,
            sourceHost = provenance.SourceHost,
            sourcePath = provenance.SourcePath,
            finalHost = provenance.FinalHost,
            redirectCount = provenance.RedirectCount,
            remoteAddress = provenance.RemoteAddress,
            deduplicated,
        };
    }

    public async Task<MediaReadResult> TryOpenForPanelAsync(string sha256, CancellationToken cancellationToken = default)
    {
        if (!IsValidSha256(sha256))
        {
            return MediaReadResult.InvalidHash();
        }

        var media = await _db.MediaFiles.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Sha256 == sha256, cancellationToken)
            .ConfigureAwait(false);

        return OpenMediaRecord(media);
    }

    public async Task<MediaReadResult> TryOpenForAgentAsync(Guid stationId, string sha256, CancellationToken cancellationToken = default)
    {
        if (!IsValidSha256(sha256))
        {
            return MediaReadResult.InvalidHash();
        }

        var media = await _db.MediaFiles.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Sha256 == sha256, cancellationToken)
            .ConfigureAwait(false);
        if (media is null)
        {
            return MediaReadResult.NotFound();
        }

        // SC-13 / FE-11: l'agente puo' scaricare solo media referenziati da almeno una voce abilitata assegnata alla sua postazione.
        var isAssigned = await (
            from assignment in _db.CatalogAssignments.AsNoTracking()
            join item in _db.CatalogItems.AsNoTracking() on assignment.CatalogItemId equals item.Id
            where assignment.StationId == stationId
                && item.IsEnabled
                && (item.CoverMediaId == media.Id || item.LogoMediaId == media.Id)
            select item.Id)
            .AnyAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!isAssigned)
        {
            return MediaReadResult.NotFound();
        }

        return OpenMediaRecord(media);
    }

    private MediaReadResult OpenMediaRecord(MediaFile? media)
    {
        if (media is null)
        {
            return MediaReadResult.NotFound();
        }

        var mediaDir = ResolveMediaDirectory();
        var fullPath = TryResolveSafeFilePath(mediaDir, media.RelativePath);
        if (fullPath is null || !File.Exists(fullPath))
        {
            return MediaReadResult.NotFound();
        }

        if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
        {
            return MediaReadResult.NotFound();
        }

        var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 65536,
            useAsync: true);

        return MediaReadResult.Found(stream, media.ContentType, media.Sha256, media.SizeBytes);
    }

    private string ResolveMediaDirectory()
        => Path.GetFullPath(_paths.Resolve(_options.MediaDirectory));

    private static string? TryResolveSafeFilePath(string mediaDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || relativePath.Contains("..", StringComparison.Ordinal)
            || relativePath.Contains('/', StringComparison.Ordinal)
            || relativePath.Contains('\\', StringComparison.Ordinal)
            || Path.IsPathRooted(relativePath))
        {
            return null;
        }

        var normalizedDir = mediaDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(mediaDir, relativePath));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return fullPath.StartsWith(normalizedDir, comparison) ? fullPath : null;
    }

    private static async Task WriteFileAtomicallyAsync(
        string mediaDir,
        string finalPath,
        byte[] data,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(mediaDir);
        var tempPath = $"{finalPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                await fs.WriteAsync(data, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            try
            {
                File.Move(tempPath, finalPath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(finalPath))
            {
                // Piano 048: due salvataggi concorrenti dello stesso SHA-256 (per esempio due importazioni parallele).
                // Su Windows lo spostamento sopra un file appena sostituito puo' fallire; il nome e' l'hash del
                // contenuto, quindi il file gia' presente e' identico e basta scartare il temporaneo.
                File.Delete(tempPath);
            }
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup del file temporaneo.
            }

            throw;
        }
    }
}
