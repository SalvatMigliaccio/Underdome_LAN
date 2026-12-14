using Underdome.Server.Agents;

namespace Underdome.Server.Commands;

/// <summary>Limite per postazione sulle righe di audit dei <c>CommandResult</c> con id estraneo (piano 030, par. 5.2):
/// un agente difettoso o ostile non deve gonfiare il registro. Singleton.</summary>
// Req: NF-04, NF-06
public sealed class ForeignCommandResultLimiter
{
    private readonly StationFixedWindowLimiter _limiter = new();

    public FixedWindowDecision TryAcquire(Guid stationId, DateTimeOffset now, int permitLimit, int windowSeconds)
        => _limiter.TryAcquire(stationId, now, permitLimit, windowSeconds);
}
