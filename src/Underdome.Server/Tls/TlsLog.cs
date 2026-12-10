namespace Underdome.Server.Tls;

/// <summary>Messaggi di log dei certificati con EventId fissi (piano 008). Solo valori pubblici:
/// impronte, scadenze, percorsi. Mai chiavi, password o byte dei PFX.</summary>
internal static partial class TlsLog
{
    // Req: D-24 - una nuova CA va installata su tablet e telefono e la sua impronta negli agenti.
    [LoggerMessage(EventId = 1030, EventName = "TlsRootGenerated", Level = LogLevel.Warning,
        Message = "Nuova CA generata in {Directory}: installare root.cer su tablet e telefono e aggiornare l'impronta negli agenti. Impronta SHA-256 della CA: {RootThumbprint}.")]
    public static partial void RootGenerated(ILogger logger, string directory, string rootThumbprint);

    [LoggerMessage(EventId = 1031, EventName = "TlsServerCertificateRenewed", Level = LogLevel.Information,
        Message = "Certificato del server rigenerato con la CA esistente (motivo: {Reason}). Impronta SHA-256: {ServerThumbprint}, scadenza {NotAfter:O}.")]
    public static partial void ServerCertificateRenewed(ILogger logger, string reason, string serverThumbprint, DateTimeOffset notAfter);

    [LoggerMessage(EventId = 1032, EventName = "TlsCertificatesReady", Level = LogLevel.Information,
        Message = "Certificati TLS pronti. CA SHA-256 {RootThumbprint}; server SHA-256 {ServerThumbprint}, scadenza {NotAfter:O}.")]
    public static partial void CertificatesReady(ILogger logger, string rootThumbprint, string serverThumbprint, DateTimeOffset notAfter);

    [LoggerMessage(EventId = 1033, EventName = "TlsPublicRootRewritten", Level = LogLevel.Warning,
        Message = "{File} mancava o non corrispondeva alla CA cifrata: riscritto dalla CA (impronta {RootThumbprint}).")]
    public static partial void PublicRootRewritten(ILogger logger, string file, string rootThumbprint);

    // Req: SC-13 - nessuna rigenerazione silenziosa: l'impronta negli agenti si romperebbe.
    [LoggerMessage(EventId = 1034, EventName = "TlsCertificatesUnusable", Level = LogLevel.Critical,
        Message = "Certificati TLS in {Directory} non utilizzabili: {Reason}. Il server non parte e non rigenera la CA; vedi la guida di installazione (cartella certs).")]
    public static partial void CertificatesUnusable(ILogger logger, string directory, string reason);

    [LoggerMessage(EventId = 1035, EventName = "TlsServerCertificateExpiring", Level = LogLevel.Warning,
        Message = "Il certificato del server scade il {NotAfter:O} (entro {RenewBeforeDays} giorni): riavviare il servizio per rinnovarlo.")]
    public static partial void ServerCertificateExpiring(ILogger logger, DateTimeOffset notAfter, int renewBeforeDays);

    [LoggerMessage(EventId = 1036, EventName = "TlsExpiryCheckFailed", Level = LogLevel.Error,
        Message = "Controllo della scadenza del certificato non riuscito.")]
    public static partial void ExpiryCheckFailed(ILogger logger, Exception exception);

    // Req: SC-13, D-31 - con DPAPI LocalMachine chi legge un .dpapi ha la chiave della CA.
    [LoggerMessage(EventId = 1037, EventName = "TlsCertificateAclRejected", Level = LogLevel.Critical,
        Message = "Cartella o file dei certificati leggibili da Users, Authenticated Users o Everyone: {Paths}. Il server non parte (D-31); restringi l'ACL (guida di installazione, passo 6).")]
    public static partial void CertificateAclRejected(ILogger logger, IEnumerable<string> paths);

    [LoggerMessage(EventId = 1038, EventName = "TlsCertificateAclTooOpen", Level = LogLevel.Warning,
        Message = "Cartella o file dei certificati leggibili da gruppi ampi: {Paths}. Ammesso solo in Development (D-31).")]
    public static partial void CertificateAclTooOpen(ILogger logger, IEnumerable<string> paths);

    // Req: SC-13, D-32 - nessuna rigenerazione silenziosa della CA per cambiare i vincoli.
    [LoggerMessage(EventId = 1039, EventName = "TlsRootConstraintsMismatch", Level = LogLevel.Critical,
        Message = "La CA in {Directory} non ha i vincoli di nome configurati: {Reason}. Il server non parte e non rigenera la CA: per cambiare i vincoli serve una nuova CA (guida di installazione, passo 11).")]
    public static partial void RootConstraintsMismatch(ILogger logger, string directory, string reason);

    [LoggerMessage(EventId = 1040, EventName = "TlsRootExpiring", Level = LogLevel.Warning,
        Message = "La CA locale scade il {NotAfter:O} (entro {WarningDays} giorni): pianificare una nuova CA (reinstallazione su tablet, telefono e agenti; guida di installazione, passo 11).")]
    public static partial void RootExpiring(ILogger logger, DateTimeOffset notAfter, int warningDays);
}
