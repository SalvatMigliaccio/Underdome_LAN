using System.Text.Json.Serialization;

namespace Underdome.Contracts.Agents;

/// <summary>Tipi di evento dell'agente (par. 4). Valori numerici stabili: aggiungere solo in fondo.</summary>
// Req: AG-04, TR-04
public enum AgentEventType
{
    StateChanged = 0,
    AccessRequested = 1,
    AccessCancelled = 2,
    FirstGameStarted = 3,
    GameStarted = 4,
    GameStopped = 5,
    CloseRequested = 6,
    CleanupStarted = 7,
    CleanupSucceeded = 8,
    CleanupFailed = 9,
    GapDetected = 10,
    MaintenanceCompleted = 11,
}

/// <summary>Trigger di stato che l'agente puo' dichiarare in <c>StateChanged</c> (D-26).</summary>
// Req: AG-02, TR-06, CV-02
public enum AgentStateTrigger
{
    AgentStarted = 0,
    AgentRestarted = 1,
    BootCompletedNoSession = 2,
    BootCompletedSessionOpen = 3,
    BootCompletedInGame = 4,
    BootCompletedMaintenance = 5,
}

/// <summary>Motivo del rifiuto di un evento.</summary>
// Req: TR-04, TR-06
public enum EventRejectionReason
{
    Malformed = 0,
    ClockSkew = 1,
    TriggerNotAllowed = 2,
    TransitionNotAllowed = 3,
    UnknownSession = 4,
    SessionClosed = 5,
    Duplicate = 6,
}

/// <summary>Evento dell'agente con id, sequenza crescente del journal e ora locale.</summary>
// Req: TR-04, NF-04
public sealed record AgentEvent(
    Guid EventId,
    long Sequence,
    AgentEventType Type,
    DateTimeOffset OccurredAt,
    AgentEventPayload? Payload);

/// <summary>Base dei payload degli eventi: elenco chiuso, discriminatore <c>kind</c>.</summary>
// Req: AG-04
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(StateChangedPayload), "StateChanged")]
[JsonDerivedType(typeof(SessionRefPayload), "SessionRef")]
[JsonDerivedType(typeof(GamePayload), "Game")]
[JsonDerivedType(typeof(GapPayload), "Gap")]
[JsonDerivedType(typeof(CleanupFailedPayload), "CleanupFailed")]
public abstract record AgentEventPayload;

/// <summary>Payload di <c>StateChanged</c>.</summary>
public sealed record StateChangedPayload(AgentStateTrigger Trigger) : AgentEventPayload;

/// <summary>Riferimento a una sessione.</summary>
public sealed record SessionRefPayload(Guid SessionId) : AgentEventPayload;

/// <summary>Payload di <c>FirstGameStarted</c>, <c>GameStarted</c>, <c>GameStopped</c>.</summary>
public sealed record GamePayload(Guid SessionId, Guid? CatalogItemId, string ProcessName) : AgentEventPayload;

/// <summary>Payload di <c>GapDetected</c> (TR-06).</summary>
public sealed record GapPayload(Guid SessionId, DateTimeOffset From, DateTimeOffset To) : AgentEventPayload;

/// <summary>Payload di <c>CleanupFailed</c>.</summary>
public sealed record CleanupFailedPayload(string ErrorCode) : AgentEventPayload;

/// <summary>Lotto di eventi (metodo <c>ReportEvents</c>).</summary>
public sealed record EventBatch(IReadOnlyList<AgentEvent> Events);

/// <summary>Conferma: ultima sequenza applicata ed eventi rifiutati con il motivo.</summary>
public sealed record EventAck(long LastSequence, IReadOnlyList<RejectedEvent> Rejected);

/// <summary>Evento rifiutato.</summary>
public sealed record RejectedEvent(Guid EventId, long Sequence, EventRejectionReason Reason);
