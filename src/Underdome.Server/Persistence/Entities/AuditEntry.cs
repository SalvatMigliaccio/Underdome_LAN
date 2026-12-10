using Underdome.Domain.Stations;

namespace Underdome.Server.Persistence.Entities;

/// <summary>Voce del registro delle azioni. Sola aggiunta, conservata almeno 12 mesi (NF-06).</summary>
// Req: NF-06, CV-01
public sealed class AuditEntry : IAppendOnlyEntity
{
    public Guid Id { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public ActorType ActorType { get; set; }

    public Guid? ActorId { get; set; }

    public required string Action { get; set; }

    public string? TargetType { get; set; }

    public string? TargetId { get; set; }

    /// <summary>Dettagli JSON: mai PIN, token, codici o credenziali.</summary>
    public string? DetailsJson { get; set; }
}
