using Underdome.Domain.Stations;

namespace Underdome.Domain.Tests.Stations;

// Req: TR-06, D-21, D-26 - scelta dello stato all'avvio; la sessione aperta vince sulla manutenzione (Q06).
public sealed class BootDecisionTests
{
    // Criterio 7: le 8 combinazioni di (manutenzione, sessione, tempo partito).
    // timeStarted = true senza sessione e' trattato come nessuna sessione.
    [Theory]
    [InlineData(false, false, false, StationTrigger.BootCompletedNoSession)]
    [InlineData(false, false, true, StationTrigger.BootCompletedNoSession)]
    [InlineData(false, true, false, StationTrigger.BootCompletedSessionOpen)]
    [InlineData(false, true, true, StationTrigger.BootCompletedInGame)]
    [InlineData(true, false, false, StationTrigger.BootCompletedMaintenance)]
    [InlineData(true, false, true, StationTrigger.BootCompletedMaintenance)]
    [InlineData(true, true, false, StationTrigger.BootCompletedSessionOpen)]
    [InlineData(true, true, true, StationTrigger.BootCompletedInGame)]
    [Trait("Req", "TR-06")]
    [Trait("Req", "D-21")]
    public void Decide_AllCombinations_FollowPrecedence(bool maintenanceRequested, bool hasOpenSession, bool timeStarted, StationTrigger expected)
    {
        var trigger = BootDecision.Decide(maintenanceRequested, hasOpenSession, timeStarted);

        Assert.Equal(expected, trigger);
    }
}
