namespace Underdome.Domain.Billing;

/// <summary>
/// Arrotondamento unico dell'importo, condiviso da <see cref="BillingCalculator"/> e <see cref="SessionEstimator"/>
/// (TR-02, D-06; piano 034, par. 5.4). Solo <c>long</c> e <c>decimal</c>.
/// </summary>
internal static class BillingMath
{
    public const long SecondsPerMinute = 60;
    private const decimal SecondsPerHour = 3600m;

    /// <summary>Importo in centesimi: tariffa × secondi / 3600, a metà verso l'alto sul centesimo.</summary>
    public static long AmountCents(long rateCentsPerHour, long billedSeconds) =>
        (long)Math.Round(
            rateCentsPerHour * (decimal)billedSeconds / SecondsPerHour,
            0,
            MidpointRounding.AwayFromZero);
}
