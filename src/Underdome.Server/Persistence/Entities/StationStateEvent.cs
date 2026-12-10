using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Server.Persistence.Entities;

/// <summary>Cambio di stato di una postazione. Sola aggiunta.</summary>
// Req: CV-01, NF-06
public sealed class StationStateEvent : IAppendOnlyEntity
{
    public Guid Id { get; set; }

    public Guid StationId { get; set; }

    public StationState FromState { get; set; }

    public StationState ToState { get; set; }

    public StationTrigger Trigger { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public ActorType ActorType { get; set; }

    public Guid? ActorId { get; set; }

    public string? Reason { get; set; }
}
