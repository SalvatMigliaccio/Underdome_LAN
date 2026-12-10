namespace Underdome.Domain.Stations;

/// <summary>Scelta del trigger di fine avvio (D-21, TR-06).</summary>
public static class BootDecision
{
    /// <summary>
    /// Sessione aperta con tempo partito: InGioco; sessione aperta senza tempo: SessioneAperta;
    /// altrimenti Manutenzione se richiesta, altrimenti Pulizia.
    /// </summary>
    /// <remarks>
    /// Req: D-26 - la sessione aperta ha la precedenza sulla manutenzione (il cliente non perde
    /// la postazione). <paramref name="timeStarted"/> senza sessione aperta non conta.
    /// </remarks>
    public static StationTrigger Decide(bool maintenanceRequested, bool hasOpenSession, bool timeStarted)
    {
        if (hasOpenSession)
        {
            return timeStarted ? StationTrigger.BootCompletedInGame : StationTrigger.BootCompletedSessionOpen;
        }

        return maintenanceRequested ? StationTrigger.BootCompletedMaintenance : StationTrigger.BootCompletedNoSession;
    }
}
