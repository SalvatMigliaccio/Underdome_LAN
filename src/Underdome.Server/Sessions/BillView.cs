using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Sessions;

/// <summary>Vista del conto di una sessione sul server (piano 012, par. 5.4; PN-06, TR-02, TR-04).
/// Tutti gli importi sono in centesimi interi (<c>long</c>).</summary>
// Req: TR-01, TR-02, TR-04, PN-06, PN-07
public sealed record BillView(
    Guid SessionId,
    int StationNumber,
    DateTimeOffset OpenedAt,
    DateTimeOffset? TimeStartedAt,
    DateTimeOffset? ClosedAt,
    long EffectiveSeconds,
    long BilledSeconds,
    bool MinimumApplied,
    long PausedSeconds,
    long RateCentsPerHour,
    int MinimumMinutes,
    long AmountCents,
    PaymentStatus PaymentStatus,
    int UnresolvedGaps,
    bool IsOverridden);
