namespace Underdome.Server.Persistence.Entities;

/// <summary>Avviso per il pannello.</summary>
// Req: PN-05, SC-10, TR-06, WL-03
public sealed class Alert
{
    public Guid Id { get; set; }

    public Guid? StationId { get; set; }

    public Guid? SessionId { get; set; }

    /// <summary>Identificatore idempotente dell'avviso dichiarato dall'agente in <c>ReportAlert</c> (unico per postazione).</summary>
    public Guid? AgentAlertId { get; set; }

    public AlertType Type { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? AcknowledgedBy { get; set; }

    public DateTimeOffset? AcknowledgedAt { get; set; }

    /// <summary>Dettagli JSON: mai PIN, token, codici o credenziali.</summary>
    public string? DetailsJson { get; set; }
}
