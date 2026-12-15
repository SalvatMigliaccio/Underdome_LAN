namespace Underdome.Server.Catalog;

/// <summary>Origine di un'immagine salvata da <see cref="IMediaStorageService"/> (piano 048, par. 5.7).</summary>
// Req: PN-10, D-35, NF-06
public abstract record MediaSource
{
    private protected MediaSource()
    {
    }

    /// <summary>Caricamento da file dal pannello: audit <c>MediaUploaded</c> (comportamento del piano 019).</summary>
    public static MediaSource Upload { get; } = new UploadMediaSource();

    /// <summary>Importazione da indirizzo internet (D-35): audit <c>MediaFetchedFromUrl</c> con la provenienza.</summary>
    public static MediaSource Remote(RemoteMediaProvenance provenance)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        return new RemoteMediaSource(provenance);
    }
}

/// <summary>Immagine caricata da file.</summary>
public sealed record UploadMediaSource : MediaSource;

/// <summary>Immagine scaricata dal server da un indirizzo https.</summary>
public sealed record RemoteMediaSource(RemoteMediaProvenance Provenance) : MediaSource;

/// <summary>Provenienza di un'immagine importata: mai query, frammento o credenziali.</summary>
/// <param name="SourceHost">Host dell'indirizzo incollato.</param>
/// <param name="SourcePath">Solo il percorso, troncato a 256 caratteri.</param>
/// <param name="FinalHost">Host dell'ultimo salto.</param>
/// <param name="RedirectCount">Redirect seguiti.</param>
/// <param name="RemoteAddress">IP validato a cui ci si e' connessi.</param>
// Req: D-35, NF-06
public sealed record RemoteMediaProvenance(
    string SourceHost,
    string SourcePath,
    string FinalHost,
    int RedirectCount,
    string? RemoteAddress);
