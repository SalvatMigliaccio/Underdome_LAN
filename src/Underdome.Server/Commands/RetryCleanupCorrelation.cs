using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Commands;

/// <summary>Comando <c>RetryCleanup</c> della postazione candidato al collegamento con <c>CleanupStarted</c>
/// (piano 050, par. 5.3).</summary>
// Req: SC-10, D-22, CV-01
public sealed record RetryCleanupCandidate(Guid CommandId, DateTimeOffset IssuedAt, CommandStatus Status, Guid? IssuedBy);

/// <summary>
/// Sceglie il "Riprova pulizia" del gestore che ha causato un <c>CleanupStarted</c> ricevuto con la postazione ancora
/// <c>Bloccata</c> sul server (esito del comando perso; piano 050, par. 5.3, Q85 = A, Q86 = A). Codice puro.
/// </summary>
// Req: SC-10, D-22, CV-01, CV-02, TR-04, NF-04
public static class RetryCleanupCorrelation
{
    /// <summary>
    /// Ammessi solo i comandi <c>Pending</c>, <c>Delivered</c> o <c>Expired</c>, emessi da un gestore
    /// (<c>IssuedBy</c> non nullo), con <c>IssuedAt</c> fra l'ultimo ingresso in <c>Bloccata</c> e
    /// <c>OccurredAt</c> dell'evento piu' la tolleranza dell'orologio. Vince il piu' recente (<c>IssuedAt</c>, poi
    /// <c>CommandId</c>); nessun candidato: <c>null</c>.
    /// </summary>
    public static RetryCleanupCandidate? Select(
        IReadOnlyList<RetryCleanupCandidate> candidates,
        DateTimeOffset blockedSince,
        DateTimeOffset eventOccurredAt,
        TimeSpan skew)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        RetryCleanupCandidate? best = null;
        var latestAllowed = eventOccurredAt + skew;
        foreach (var candidate in candidates)
        {
            if (candidate is null
                || candidate.Status is not (CommandStatus.Pending or CommandStatus.Delivered or CommandStatus.Expired)
                || candidate.IssuedBy is null
                || candidate.IssuedAt < blockedSince
                || candidate.IssuedAt > latestAllowed)
            {
                continue;
            }

            if (best is null
                || candidate.IssuedAt > best.IssuedAt
                || (candidate.IssuedAt == best.IssuedAt && candidate.CommandId.CompareTo(best.CommandId) > 0))
            {
                best = candidate;
            }
        }

        return best;
    }
}
