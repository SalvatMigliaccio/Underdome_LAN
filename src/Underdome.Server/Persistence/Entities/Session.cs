namespace Underdome.Server.Persistence.Entities;

/// <summary>Sessione di gioco. Tariffa e minimo si congelano all'apertura (TR-01, D-23).
/// <c>AmountCents</c> e' solo la cache del calcolo alla chiusura: la fonte di verita' sono gli eventi (TR-04).</summary>
// Req: TR-01, TR-02, PN-06, PN-07, D-23
public sealed class Session
{
    public Guid Id { get; set; }

    public Guid StationId { get; set; }

    public DateTimeOffset OpenedAt { get; set; }

    public SessionOpenedVia OpenedVia { get; set; }

    public Guid? OpenedBy { get; set; }

    public long RateCentsPerHourSnapshot { get; set; }

    public int MinimumMinutesSnapshot { get; set; }

    public SessionStatus Status { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    public long? AmountCents { get; set; }

    public PaymentStatus PaymentStatus { get; set; }

    public DateTimeOffset? PaidAt { get; set; }

    public Guid? PaidBy { get; set; }
}
