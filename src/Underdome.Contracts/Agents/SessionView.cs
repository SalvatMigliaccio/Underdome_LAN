namespace Underdome.Contracts.Agents;

/// <summary>Stato della sessione visto dall'agente.</summary>
public enum SessionStatusView
{
    Open = 0,
    Closed = 1,
}

/// <summary>Stato del pagamento visto dall'agente.</summary>
public enum PaymentStatusView
{
    Unpaid = 0,
    Paid = 1,
}

/// <summary>Sessione con l'importo calcolato dal server (TR-07: l'agente mostra, non calcola il conto).
/// Tariffa e minimo congelati all'apertura servono solo alla stima tra un aggiornamento e l'altro (TR-01, D-23, Q72).</summary>
// Req: TR-07, TR-02, TR-01
public sealed record SessionView(
    Guid SessionId,
    SessionStatusView Status,
    DateTimeOffset OpenedAt,
    DateTimeOffset? TimeStartedAt,
    bool IsPaused,
    long EffectiveSeconds,
    long AmountCents,
    PaymentStatusView PaymentStatus,
    DateTimeOffset ServerTime,
    long RateCentsPerHourSnapshot,
    int MinimumMinutesSnapshot);
