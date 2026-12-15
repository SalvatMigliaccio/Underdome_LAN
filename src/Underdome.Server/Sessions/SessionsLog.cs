using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Sessions;

/// <summary>Messaggi di log per richieste di accesso, sessioni e conto (EventId 1250-1270).
/// Mai segreti, PIN, token o credenziali nei log (regola 5 di CLAUDE.md).</summary>
internal static partial class SessionsLog
{
    [LoggerMessage(EventId = 1250, EventName = "AccessRequestCreated", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: richiesta di accesso {RequestId} creata, scadenza {ExpiresAt} (CV-03).")]
    public static partial void AccessRequestCreated(
        ILogger logger,
        int stationNumber,
        Guid requestId,
        DateTimeOffset expiresAt);

    [LoggerMessage(EventId = 1251, EventName = "AccessRequestCancelled", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: richiesta di accesso {RequestId} annullata dal cliente (CV-03).")]
    public static partial void AccessRequestCancelled(
        ILogger logger,
        int stationNumber,
        Guid requestId);

    [LoggerMessage(EventId = 1252, EventName = "AccessRequestAccepted", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: richiesta {RequestId} accettata, sessione {SessionId} aperta a {RateCentsPerHour} c/h (minimo {MinimumMinutes} min) (TR-01, D-08).")]
    public static partial void AccessRequestAccepted(
        ILogger logger,
        int stationNumber,
        Guid requestId,
        Guid sessionId,
        long rateCentsPerHour,
        int minimumMinutes);

    [LoggerMessage(EventId = 1253, EventName = "AccessRequestRejected", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: richiesta di accesso {RequestId} rifiutata dal gestore (D-08).")]
    public static partial void AccessRequestRejected(
        ILogger logger,
        int stationNumber,
        Guid requestId);

    [LoggerMessage(EventId = 1254, EventName = "AccessRequestsExpired", Level = LogLevel.Information,
        Message = "{Count} richieste di accesso scadute contrassegnate come Expired (CV-03).")]
    public static partial void AccessRequestsExpired(ILogger logger, int count);

    [LoggerMessage(EventId = 1255, EventName = "AccessRequestExpirySweepFailed", Level = LogLevel.Error,
        Message = "Errore durante la verifica della scadenza delle richieste di accesso.")]
    public static partial void AccessRequestExpirySweepFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1256, EventName = "SessionOpened", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: sessione {SessionId} aperta dal pannello a {RateCentsPerHour} c/h (minimo {MinimumMinutes} min) (TR-01).")]
    public static partial void SessionOpened(
        ILogger logger,
        int stationNumber,
        Guid sessionId,
        long rateCentsPerHour,
        int minimumMinutes);

    [LoggerMessage(EventId = 1257, EventName = "SessionFirstGameStarted", Level = LogLevel.Information,
        Message = "Sessione {SessionId} (postazione {StationId}): primo gioco avviato alle {OccurredAt} (TR-03).")]
    public static partial void SessionFirstGameStarted(
        ILogger logger,
        Guid sessionId,
        Guid stationId,
        DateTimeOffset occurredAt);

    [LoggerMessage(EventId = 1258, EventName = "SessionPaused", Level = LogLevel.Information,
        Message = "Sessione {SessionId} (postazione {StationNumber}) messa in pausa dal gestore (TR-05).")]
    public static partial void SessionPaused(
        ILogger logger,
        Guid sessionId,
        int stationNumber);

    [LoggerMessage(EventId = 1259, EventName = "SessionResumed", Level = LogLevel.Information,
        Message = "Sessione {SessionId} (postazione {StationNumber}) ripresa dal gestore (TR-05).")]
    public static partial void SessionResumed(
        ILogger logger,
        Guid sessionId,
        int stationNumber);

    [LoggerMessage(EventId = 1260, EventName = "SessionEnded", Level = LogLevel.Information,
        Message = "Sessione {SessionId} (postazione {StationNumber}) chiusa alle {ClosedAt}: {AmountCents} c ({EffectiveSeconds} s effettivi, {BilledSeconds} s fatturati) (TR-02, TR-04).")]
    public static partial void SessionEnded(
        ILogger logger,
        Guid sessionId,
        int stationNumber,
        DateTimeOffset closedAt,
        long amountCents,
        long effectiveSeconds,
        long billedSeconds);

    [LoggerMessage(EventId = 1261, EventName = "BillSettled", Level = LogLevel.Information,
        Message = "Sessione {SessionId} (postazione {StationNumber}): conto chiuso con stato {PaymentStatus}, avviata pulizia (D-19, Q28).")]
    public static partial void BillSettled(
        ILogger logger,
        Guid sessionId,
        int stationNumber,
        PaymentStatus paymentStatus);

    [LoggerMessage(EventId = 1262, EventName = "SessionMarkedPaid", Level = LogLevel.Information,
        Message = "Sessione {SessionId} (postazione {StationNumber}) contrassegnata come pagata (PN-07).")]
    public static partial void SessionMarkedPaid(
        ILogger logger,
        Guid sessionId,
        int stationNumber);

    [LoggerMessage(EventId = 1263, EventName = "BillRecalculated", Level = LogLevel.Warning,
        Message = "Sessione {SessionId} (postazione {StationNumber}): conto ricalcolato dagli eventi ({RecalculatedAmountCents} c) diverso dalla cache ({CachedAmountCents} c) (TR-04).")]
    public static partial void BillRecalculated(
        ILogger logger,
        Guid sessionId,
        int stationNumber,
        long cachedAmountCents,
        long recalculatedAmountCents);

    [LoggerMessage(EventId = 1264, EventName = "SessionNotificationFailed", Level = LogLevel.Warning,
        Message = "Invio di SessionUpdated per la sessione {SessionId} alla postazione {StationId} non riuscito.")]
    public static partial void SessionNotificationFailed(
        ILogger logger,
        Guid stationId,
        Guid sessionId,
        Exception exception);

    [LoggerMessage(EventId = 1265, EventName = "SessionConcurrencyConflict", Level = LogLevel.Warning,
        Message = "Conflitto di concorrenza durante l'operazione di sessione sulla postazione {StationId}.")]
    public static partial void SessionConcurrencyConflict(
        ILogger logger,
        Guid stationId,
        Exception exception);

    [LoggerMessage(EventId = 1266, EventName = "SessionAdjusted", Level = LogLevel.Information,
        Message = "Sessione {SessionId} (postazione {StationNumber}) rettificata: importo {OldAmountCents} c -> {NewAmountCents} c (PN-09).")]
    public static partial void SessionAdjusted(
        ILogger logger,
        Guid sessionId,
        int stationNumber,
        long oldAmountCents,
        long newAmountCents);

    [LoggerMessage(EventId = 1267, EventName = "SessionGapResolved", Level = LogLevel.Information,
        Message = "Sessione {SessionId} (postazione {StationNumber}): buco {GapEventId} risolto (billable={Billable}), buchi residui {UnresolvedGaps} (TR-06).")]
    public static partial void SessionGapResolved(
        ILogger logger,
        Guid sessionId,
        int stationNumber,
        Guid gapEventId,
        bool billable,
        int unresolvedGaps);

    [LoggerMessage(EventId = 1268, EventName = "SessionGameStartedNotBillable", Level = LogLevel.Warning,
        Message = "Sessione {SessionId} (postazione {StationId}): avvio di {ProcessName} (voce {CatalogItemId}) non fatturabile, motivo {Reason}: il tempo non parte (TR-03).")]
    public static partial void SessionGameStartedNotBillable(
        ILogger logger,
        Guid sessionId,
        Guid stationId,
        string processName,
        Guid? catalogItemId,
        string reason);
}
