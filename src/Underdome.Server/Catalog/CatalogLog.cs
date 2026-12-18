namespace Underdome.Server.Catalog;

/// <summary>Eventi di log strutturati del modulo catalogo e media (EventId 1500..1519; piani 019 e 048).</summary>
// Req: PN-10, FE-09, FE-10, FE-11, NF-06
internal static partial class CatalogLog
{
    [LoggerMessage(EventId = 1500, Level = LogLevel.Warning,
        Message = "Notifica CatalogChanged({CatalogVersion}) agli agenti fallita")]
    public static partial void AgentCatalogNotificationFailed(ILogger logger, long catalogVersion, Exception exception);

    [LoggerMessage(EventId = 1501, Level = LogLevel.Information,
        Message = "Media salvato: sha256={Sha256}, contentType={ContentType}, bytes={SizeBytes}, {Width}x{Height}")]
    public static partial void MediaSaved(ILogger logger, string sha256, string contentType, long sizeBytes, int width, int height);

    [LoggerMessage(EventId = 1502, Level = LogLevel.Debug,
        Message = "Media deduplicato (gia' presente): sha256={Sha256}")]
    public static partial void MediaDeduplicated(ILogger logger, string sha256);

    [LoggerMessage(EventId = 1503, Level = LogLevel.Warning,
        Message = "Upload media rifiutato: {Reason}")]
    public static partial void MediaRejected(ILogger logger, string reason);

    [LoggerMessage(EventId = 1504, EventName = "CatalogInvalidMatchersAtStartup", Level = LogLevel.Warning,
        Message = "Catalogo: {Count} voci abilitate hanno executableMatchers non validi; l'agente li ignora finche' non vengono corretti dal pannello (AG-09, Q65)")]
    public static partial void InvalidMatchersAtStartup(ILogger logger, int count);

    [LoggerMessage(EventId = 1505, EventName = "RemoteMediaFetched", Level = LogLevel.Information,
        Message = "Immagine importata da internet: host={Host}, sha256={Sha256}, bytes={SizeBytes}, redirect={RedirectCount} (D-35)")]
    public static partial void RemoteMediaFetched(ILogger logger, string host, string sha256, long sizeBytes, int redirectCount);

    [LoggerMessage(EventId = 1506, EventName = "RemoteMediaRejected", Level = LogLevel.Warning,
        Message = "Importazione immagine rifiutata: host={Host}, codice={Code} (D-35)")]
    public static partial void RemoteMediaRejected(ILogger logger, string host, string code);

    [LoggerMessage(EventId = 1507, EventName = "RemoteMediaBlockedAddress", Level = LogLevel.Warning,
        Message = "Importazione immagine bloccata: host={Host} porta a un indirizzo vietato {Address} (salto {Hop}; D-35, SC-13)")]
    public static partial void RemoteMediaBlockedAddress(ILogger logger, string host, string address, int hop);

    [LoggerMessage(EventId = 1508, EventName = "RemoteMediaUpstreamError", Level = LogLevel.Warning,
        Message = "Importazione immagine fallita: host={Host}, codice={Code}, stato HTTP={HttpStatus} (D-35)")]
    public static partial void RemoteMediaUpstreamError(ILogger logger, string host, string code, int? httpStatus);

    [LoggerMessage(EventId = 1509, EventName = "RemoteFetchBusy", Level = LogLevel.Information,
        Message = "Importazione immagine rifiutata: troppe importazioni contemporanee (D-35)")]
    public static partial void RemoteFetchBusy(ILogger logger);

    [LoggerMessage(EventId = 1510, EventName = "RemoteFetchRateLimitAuditSuppressed", Level = LogLevel.Debug,
        Message = "Importazione immagine: rifiuto per troppi scaricamenti gia' registrato in questa finestra per l'operatore {OperatorId} (NF-06, D-35)")]
    public static partial void RemoteFetchRateLimitAuditSuppressed(ILogger logger, Guid operatorId);

    [LoggerMessage(EventId = 1511, EventName = "RemoteFetchRateLimitAuditFailed", Level = LogLevel.Warning,
        Message = "Importazione immagine: scrittura nel registro del rifiuto per troppi scaricamenti non riuscita (NF-06)")]
    public static partial void RemoteFetchRateLimitAuditFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1512, EventName = "RemoteFetchRateLimitNoOperator", Level = LogLevel.Debug,
        Message = "Importazione immagine: rifiuto per troppi scaricamenti senza operatore autenticato; nessuna voce nel registro")]
    public static partial void RemoteFetchRateLimitNoOperator(ILogger logger);
}
