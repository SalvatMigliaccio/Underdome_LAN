using Underdome.Contracts.Agents;

namespace Underdome.Server.Persistence.Entities;

/// <summary>Comando verso l'agente, con id e scadenza (idempotente).</summary>
// Req: AG-03, NF-02, NF-06
public sealed class Command
{
    public Guid Id { get; set; }

    public Guid StationId { get; set; }

    public CommandType Type { get; set; }

    /// <summary>Payload JSON: mai PIN, token, codici o credenziali.</summary>
    public string? PayloadJson { get; set; }

    public DateTimeOffset IssuedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public Guid? IssuedBy { get; set; }

    public CommandStatus Status { get; set; }

    /// <summary>Ora del server della prima consegna riuscita all'agente (piano 056, Q95 = A); non cambia alle
    /// riconsegne successive e resta anche dopo la scadenza.</summary>
    // Req: NF-06, TR-04
    public DateTimeOffset? DeliveredAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public string? ErrorCode { get; set; }
}
