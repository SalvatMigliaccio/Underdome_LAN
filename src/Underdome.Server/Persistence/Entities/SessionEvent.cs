using Underdome.Domain.Sessions;

namespace Underdome.Server.Persistence.Entities;

/// <summary>Evento di sessione salvato: fonte di verita' del tempo e del conto. Sola aggiunta;
/// <c>Id</c> lo genera chi crea l'evento (idempotenza, TR-04).</summary>
// Req: TR-03, TR-04, TR-05, TR-06, PN-09, CV-01, NF-06
public sealed class SessionEvent : IAppendOnlyEntity
{
    public Guid Id { get; set; }

    public Guid SessionId { get; set; }

    public Guid StationId { get; set; }

    public SessionEventType Type { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public SessionEventSource Source { get; set; }

    /// <summary>Epoca di registrazione della postazione al momento dell'evento (isola le sequenze dopo re-enrollment).</summary>
    public int EnrollmentEpoch { get; set; }

    /// <summary>Numero di sequenza dell'agente; unico per (postazione, epoca) (riconsegna senza duplicati).</summary>
    public long? AgentSequence { get; set; }

    public Guid? ActorId { get; set; }

    public string? PayloadJson { get; set; }

    public DateTimeOffset RecordedAt { get; set; }
}
