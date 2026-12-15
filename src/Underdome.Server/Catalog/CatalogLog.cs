namespace Underdome.Server.Catalog;

/// <summary>Eventi di log strutturati del modulo catalogo e media (EventId 1500..1519; piano 019).</summary>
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
}
