using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Catalog.Remote;

/// <summary>Esito di <see cref="IRemoteMediaImporter.ImportAsync"/>.</summary>
/// <param name="File">Immagine salvata o gia' presente (deduplicata).</param>
/// <param name="Error">Codice di errore, nullo se riuscita.</param>
/// <param name="UpstreamStatus">Stato HTTP del sito remoto per <c>http-error</c>.</param>
/// <param name="Deduplicated">Vero se l'immagine c'era gia' (stesso SHA-256).</param>
// Req: D-35, PN-10
public sealed record RemoteImportResult(MediaFile? File, RemoteFetchError? Error, int? UpstreamStatus, bool Deduplicated)
{
    public bool Succeeded => Error is null && File is not null;

    public static RemoteImportResult Success(MediaFile file, bool deduplicated) => new(file, null, null, deduplicated);

    public static RemoteImportResult Failure(RemoteFetchError error, int? upstreamStatus = null) => new(null, error, upstreamStatus, false);
}

/// <summary>Importazione di una copertina o di un logo da un indirizzo https (piano 048, par. 5.6; D-35).</summary>
// Req: D-35, PN-10, FE-11, SC-13, NF-06
public interface IRemoteMediaImporter
{
    /// <summary>Scarica, verifica e salva l'immagine. Se <paramref name="requestAborted"/> viene annullato lancia
    /// <see cref="OperationCanceledException"/> senza scrivere audit di fallimento.</summary>
    Task<RemoteImportResult> ImportAsync(string? url, Guid operatorId, CancellationToken requestAborted);
}
