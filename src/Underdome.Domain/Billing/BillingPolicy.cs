namespace Underdome.Domain.Billing;

/// <summary>
/// Tariffa e minimo congelati all'apertura della sessione (TR-01, TR-02, D-23). È l'unica fonte della tariffa.
/// </summary>
/// <param name="RateCentsPerHour">Tariffa oraria in centesimi; non negativa.</param>
/// <param name="MinimumMinutes">Minuti minimi fatturati; non negativi.</param>
public sealed record BillingPolicy(long RateCentsPerHour, int MinimumMinutes)
{
    /// <summary>Tariffa oraria in centesimi.</summary>
    public long RateCentsPerHour { get; } =
        RateCentsPerHour >= 0
            ? RateCentsPerHour
            : throw new ArgumentOutOfRangeException(nameof(RateCentsPerHour), RateCentsPerHour, "The hourly rate cannot be negative.");

    /// <summary>Minuti minimi fatturati.</summary>
    public int MinimumMinutes { get; } =
        MinimumMinutes >= 0
            ? MinimumMinutes
            : throw new ArgumentOutOfRangeException(nameof(MinimumMinutes), MinimumMinutes, "The billing minimum cannot be negative.");
}
