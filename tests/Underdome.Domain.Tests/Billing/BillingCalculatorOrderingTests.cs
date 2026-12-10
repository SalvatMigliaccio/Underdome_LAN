using Underdome.Domain.Billing;
using Underdome.Domain.Sessions;
using static Underdome.Domain.Tests.Billing.SessionEventsBuilder;

namespace Underdome.Domain.Tests.Billing;

// Req: TR-04, TR-06 - test aggiunti da qa-engineer (piano 005, criterio 5 e par. 5.2 punto 1):
// duplicati con effetto osservabile e ordine a parità di istante con Id fissati, così l'esito
// non dipende dall'ordine casuale di Guid.CreateVersion7 nello stesso millisecondo.
public sealed class BillingCalculatorOrderingTests
{
    private static readonly BillingPolicy Standard = new(300, 30);

    private static readonly DateTimeOffset FarFuture = T0.AddDays(3);

    private static readonly Guid LowId = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid HighId = new("ffffffff-ffff-ffff-ffff-fffffffffffe");

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "TR-06")]
    public void Calculate_DuplicatedGapDetected_IsCountedOnce()
    {
        var gapId = Guid.CreateVersion7();
        var gap = new SessionEvent(gapId, SessionEventType.GapDetected, At(40), Data: new GapDetectedData(At(20), At(40)));
        var events = StartedAtT0().Add(gap).Add(gap).Add(gap).Closed(At(60)).Build();

        var result = BillingCalculator.Calculate(events, Standard, FarFuture);

        Assert.Equal(1, result.UnresolvedGaps);
        Assert.Equal(300, result.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public void Calculate_SameTimestamp_SequenceWinsOverId()
    {
        // Paused ha sequenza minore ma Id maggiore: deve venire prima di Resumed, pausa di 0 secondi.
        var events = StartedAtT0()
            .Add(new SessionEvent(LowId, SessionEventType.Resumed, At(20), Sequence: 2))
            .Add(new SessionEvent(HighId, SessionEventType.Paused, At(20), Sequence: 1))
            .Closed(At(60))
            .Build();

        var result = BillingCalculator.Calculate(events, Standard, FarFuture);

        Assert.Equal(0, result.PausedSeconds);
        Assert.Equal(3600, result.EffectiveSeconds);
        Assert.Equal(300, result.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public void Calculate_SameTimestamp_EventsWithoutSequenceComeAfter()
    {
        // Resumed con sequenza viene prima di Paused senza sequenza (anche se Paused ha l'Id minore):
        // Resumed senza pausa si ignora, la pausa resta aperta fino alla chiusura (T0+20m -> T0+60m).
        var events = StartedAtT0()
            .Add(new SessionEvent(LowId, SessionEventType.Paused, At(20)))
            .Add(new SessionEvent(HighId, SessionEventType.Resumed, At(20), Sequence: 5))
            .Closed(At(60))
            .Build();

        var result = BillingCalculator.Calculate(events, Standard, FarFuture);

        Assert.Equal(2400, result.PausedSeconds);
        Assert.Equal(1200, result.EffectiveSeconds);
        Assert.True(result.MinimumApplied);
        Assert.Equal(150, result.AmountCents);
    }
}
