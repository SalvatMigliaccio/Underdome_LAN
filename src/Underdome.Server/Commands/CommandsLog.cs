using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Server.Commands;

/// <summary>Messaggi di log per transizioni di stato e comandi verso gli agenti (EventId 1200-1220).
/// Mai payload con dati sensibili, token, codici o credenziali (regola 5 di CLAUDE.md).</summary>
internal static partial class CommandsLog
{
    [LoggerMessage(EventId = 1200, EventName = "StateTransitionApplied", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: stato {FromState} -> {ToState} tramite {Trigger} (autore {ActorType}) (CV-01).")]
    public static partial void StateTransitionApplied(
        ILogger logger,
        int stationNumber,
        StationState fromState,
        StationState toState,
        StationTrigger trigger,
        ActorType actorType);

    [LoggerMessage(EventId = 1201, EventName = "StateTransitionRejected", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: transizione {Trigger} rifiutata dallo stato {State} per fonte {ActorType} ({Error}) (CV-01).")]
    public static partial void StateTransitionRejected(
        ILogger logger,
        int stationNumber,
        StationState state,
        StationTrigger trigger,
        ActorType actorType,
        TransitionError error);

    [LoggerMessage(EventId = 1202, EventName = "StateTransitionConcurrencyConflict", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: conflitto di concorrenza persistente applicando {Trigger} (autore {ActorType}) (CV-01).")]
    public static partial void StateTransitionConcurrencyConflict(
        ILogger logger,
        int stationNumber,
        StationTrigger trigger,
        ActorType actorType);

    [LoggerMessage(EventId = 1203, EventName = "StateTransitionStationNotFound", Level = LogLevel.Warning,
        Message = "Transizione {Trigger} rifiutata: postazione {StationId} inesistente.")]
    public static partial void StateTransitionStationNotFound(
        ILogger logger,
        Guid stationId,
        StationTrigger trigger);

    [LoggerMessage(EventId = 1210, EventName = "CommandIssued", Level = LogLevel.Information,
        Message = "Comando {CommandId} ({CommandType}) emesso per postazione {StationNumber}, scadenza {ExpiresAt} (AG-03).")]
    public static partial void CommandIssued(
        ILogger logger,
        int stationNumber,
        Guid commandId,
        CommandType commandType,
        DateTimeOffset expiresAt);

    [LoggerMessage(EventId = 1211, EventName = "CommandDelivered", Level = LogLevel.Debug,
        Message = "Comando {CommandId} ({CommandType}) consegnato alla postazione {StationId} (NF-02).")]
    public static partial void CommandDelivered(
        ILogger logger,
        Guid stationId,
        Guid commandId,
        CommandType commandType);

    [LoggerMessage(EventId = 1212, EventName = "CommandDispatchFailed", Level = LogLevel.Warning,
        Message = "Invio del comando {CommandId} ({CommandType}) alla postazione {StationId} non riuscito; restera' in attesa.")]
    public static partial void CommandDispatchFailed(
        ILogger logger,
        Guid stationId,
        Guid commandId,
        CommandType commandType,
        Exception exception);

    [LoggerMessage(EventId = 1213, EventName = "CommandCompleted", Level = LogLevel.Information,
        Message = "Comando {CommandId} ({CommandType}) della postazione {StationId} completato con esito {Outcome} (codice: {ErrorCode}) (AG-03).")]
    public static partial void CommandCompleted(
        ILogger logger,
        Guid stationId,
        Guid commandId,
        CommandType commandType,
        CommandOutcome outcome,
        string? errorCode);

    [LoggerMessage(EventId = 1214, EventName = "CommandResultForeign", Level = LogLevel.Warning,
        Message = "Postazione {ReportingStationId} ha dichiarato un esito per il comando {CommandId} non suo (proprietario: {OwnerStationId}) (SC-13).")]
    public static partial void CommandResultForeign(
        ILogger logger,
        Guid reportingStationId,
        Guid commandId,
        Guid? ownerStationId);

    [LoggerMessage(EventId = 1217, EventName = "CommandResultForeignSuppressed", Level = LogLevel.Warning,
        Message = "Postazione {ReportingStationId}: superato il limite di {PermitLimit} esiti di comando estranei ogni {WindowSeconds} s; altre righe di audit soppresse fino alla finestra successiva (NF-04).")]
    public static partial void CommandResultForeignSuppressed(
        ILogger logger,
        Guid reportingStationId,
        int permitLimit,
        int windowSeconds);

    [LoggerMessage(EventId = 1215, EventName = "CommandsExpired", Level = LogLevel.Information,
        Message = "{Count} comandi scaduti contrassegnati come Expired.")]
    public static partial void CommandsExpired(ILogger logger, int count);

    [LoggerMessage(EventId = 1216, EventName = "ExpirySweepFailed", Level = LogLevel.Error,
        Message = "Errore durante la verifica della scadenza dei comandi.")]
    public static partial void ExpirySweepFailed(ILogger logger, Exception exception);
}
