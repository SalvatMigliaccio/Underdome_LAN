namespace Underdome.Domain.Billing;

/// <summary>Stima del conto di una sessione aperta, solo per la visualizzazione al cliente (TR-07).</summary>
/// <param name="EffectiveSeconds">Secondi effettivi stimati.</param>
/// <param name="BilledSeconds">Secondi fatturati: il massimo tra effettivi e minimo.</param>
/// <param name="AmountCents">Importo stimato in centesimi.</param>
/// <param name="MinimumApplied">Se è scattato il minimo.</param>
public sealed record SessionEstimate(long EffectiveSeconds, long BilledSeconds, long AmountCents, bool MinimumApplied);

/// <summary>
/// Stima pura del conto tra un aggiornamento del server e l'altro (TR-07, TR-02; piano 034, par. 5.4).
/// Il conto vero lo calcola sempre il server dagli eventi salvati (TR-04): questa è solo visualizzazione.
/// </summary>
public static class SessionEstimator
{
    /// <summary>Stima secondi e importo all'istante <paramref name="now"/>.</summary>
    /// <param name="effectiveSecondsAtAsOf">Secondi effettivi noti all'istante <paramref name="asOf"/> (dal server o dal journal).</param>
    /// <param name="asOf">Istante a cui si riferisce <paramref name="effectiveSecondsAtAsOf"/>.</param>
    /// <param name="running">Tempo partito e sessione non in pausa.</param>
    /// <param name="rateCentsPerHour">Tariffa congelata della sessione (D-23).</param>
    /// <param name="minimumMinutes">Minimo congelato della sessione (TR-02).</param>
    /// <param name="now">Istante corrente.</param>
    /// <exception cref="ArgumentOutOfRangeException">Tariffa o minimo negativi.</exception>
    public static SessionEstimate Estimate(
        long effectiveSecondsAtAsOf,
        DateTimeOffset asOf,
        bool running,
        long rateCentsPerHour,
        int minimumMinutes,
        DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rateCentsPerHour);
        ArgumentOutOfRangeException.ThrowIfNegative(minimumMinutes);

        var effectiveSeconds = Math.Max(0, effectiveSecondsAtAsOf);
        if (running && now > asOf)
        {
            effectiveSeconds += (now - asOf).Ticks / TimeSpan.TicksPerSecond;
        }

        var minimumSeconds = minimumMinutes * BillingMath.SecondsPerMinute;
        var minimumApplied = effectiveSeconds < minimumSeconds;
        var billedSeconds = minimumApplied ? minimumSeconds : effectiveSeconds;

        return new SessionEstimate(
            EffectiveSeconds: effectiveSeconds,
            BilledSeconds: billedSeconds,
            AmountCents: BillingMath.AmountCents(rateCentsPerHour, billedSeconds),
            MinimumApplied: minimumApplied);
    }
}
