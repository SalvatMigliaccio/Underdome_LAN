using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Commands;

/// <summary>Comando <c>RetryCleanup</c> della postazione candidato al collegamento con <c>CleanupStarted</c>
/// (piano 050, par. 5.3; piano 056, par. 5.3: <c>ExpiresAt</c> e <c>DeliveredAt</c>).</summary>
// Req: SC-10, D-22, CV-01
public sealed record RetryCleanupCandidate(
    Guid CommandId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? DeliveredAt,
    CommandStatus Status,
    Guid? IssuedBy);

/// <summary>
/// Sceglie il "Riprova pulizia" del gestore che ha causato un <c>CleanupStarted</c> ricevuto con la postazione ancora
/// <c>Bloccata</c> sul server (esito del comando perso; piano 050, par. 5.3, Q85 = A, Q86 = A; piano 056, Q95 = A:
/// un comando scaduto vale solo se era stato consegnato; piano 074: un <c>Pending</c>/<c>Delivered</c> gia' oltre
/// <c>ExpiresAt</c> secondo l'ora del server si valuta come <c>Expired</c>). Codice puro.
/// </summary>
// Req: SC-10, D-22, CV-01, CV-02, TR-04, NF-04
public static class RetryCleanupCorrelation
{
    /// <summary>Nessun candidato collegabile (motivo del log <c>CleanupStartedWhileBlocked</c>).</summary>
    public const string ReasonNoCandidate = "no-candidate";

    /// <summary>Il candidato piu' recente e' scaduto senza essere stato consegnato prima della scadenza.</summary>
    public const string ReasonExpiredNotDelivered = "expired-not-delivered";

    /// <summary>Il candidato piu' recente era stato consegnato, ma l'evento e' oltre l'intervallo massimo dopo la scadenza.</summary>
    public const string ReasonExpiredTooLate = "expired-too-late";

    /// <summary>
    /// Regole comuni: emesso da un gestore (<c>IssuedBy</c> non nullo), <c>IssuedAt</c> fra l'ultimo ingresso in
    /// <c>Bloccata</c> e <c>OccurredAt</c> dell'evento piu' la tolleranza dell'orologio. Per stato: <c>Pending</c> e
    /// <c>Delivered</c> ammessi; <c>Expired</c> solo se consegnato entro <c>ExpiresAt</c> e con l'evento entro
    /// <c>ExpiresAt + skew + expiredGrace</c>; ogni altro stato escluso. Vince il piu' recente (<c>IssuedAt</c>, poi
    /// <c>CommandId</c>); nessun candidato: <c>null</c>. Le regole per stato valgono sullo stato effettivo
    /// (<see cref="EffectiveStatus"/>, piano 074) calcolato con <paramref name="now"/>, ora del server all'ingestione.
    /// </summary>
    public static RetryCleanupCandidate? Select(
        IReadOnlyList<RetryCleanupCandidate> candidates,
        DateTimeOffset blockedSince,
        DateTimeOffset eventOccurredAt,
        DateTimeOffset now,
        TimeSpan skew,
        TimeSpan expiredGrace)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        RetryCleanupCandidate? best = null;
        foreach (var candidate in candidates)
        {
            if (candidate is null
                || !PassesCommonRules(candidate, blockedSince, eventOccurredAt, skew)
                || ClassifyStatus(candidate, eventOccurredAt, now, skew, expiredGrace) is not null)
            {
                continue;
            }

            if (IsMoreRecent(candidate, best))
            {
                best = candidate;
            }
        }

        return best;
    }

    /// <summary>
    /// Motivo per cui <see cref="Select"/> non collega nulla, per la diagnosi sul pilota (piano 056, par. 5.4):
    /// <c>null</c> se un candidato viene collegato; altrimenti il motivo del comando <c>Expired</c> escluso piu'
    /// recente (stato effettivo) che rispetta le regole comuni (<see cref="ReasonExpiredNotDelivered"/> o
    /// <see cref="ReasonExpiredTooLate"/>), oppure <see cref="ReasonNoCandidate"/>.
    /// </summary>
    public static string? Explain(
        IReadOnlyList<RetryCleanupCandidate> candidates,
        DateTimeOffset blockedSince,
        DateTimeOffset eventOccurredAt,
        DateTimeOffset now,
        TimeSpan skew,
        TimeSpan expiredGrace)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (Select(candidates, blockedSince, eventOccurredAt, now, skew, expiredGrace) is not null)
        {
            return null;
        }

        RetryCleanupCandidate? latestExpired = null;
        string? reason = null;
        foreach (var candidate in candidates)
        {
            if (candidate is null
                || EffectiveStatus(candidate.Status, candidate.ExpiresAt, now) != CommandStatus.Expired
                || !PassesCommonRules(candidate, blockedSince, eventOccurredAt, skew))
            {
                continue;
            }

            if (IsMoreRecent(candidate, latestExpired))
            {
                latestExpired = candidate;
                reason = ClassifyStatus(candidate, eventOccurredAt, now, skew, expiredGrace);
            }
        }

        return reason ?? ReasonNoCandidate;
    }

    /// <summary>
    /// Stato effettivo di un comando all'ora del server <paramref name="now"/> (piano 074, par. 5.1): <c>Pending</c> o
    /// <c>Delivered</c> con <c>ExpiresAt &lt;= now</c> (stesso confine di <c>ExpireDueAsync</c> e dell'invio dei comandi)
    /// vale come <c>Expired</c> anche se <c>ExpireDueAsync</c> non e' ancora passato; ogni altro stato resta quello salvato.
    /// </summary>
    // Req: D-22, SC-10, AG-03
    public static CommandStatus EffectiveStatus(CommandStatus status, DateTimeOffset expiresAt, DateTimeOffset now) =>
        (status is CommandStatus.Pending or CommandStatus.Delivered) && now >= expiresAt
            ? CommandStatus.Expired
            : status;

    private static bool PassesCommonRules(
        RetryCleanupCandidate candidate,
        DateTimeOffset blockedSince,
        DateTimeOffset eventOccurredAt,
        TimeSpan skew) =>
        candidate.IssuedBy is not null
        && candidate.IssuedAt >= blockedSince
        && candidate.IssuedAt <= eventOccurredAt + skew;

    /// <summary><c>null</c> se lo stato e' ammesso; altrimenti il motivo dell'esclusione.</summary>
    private static string? ClassifyStatus(
        RetryCleanupCandidate candidate,
        DateTimeOffset eventOccurredAt,
        DateTimeOffset now,
        TimeSpan skew,
        TimeSpan expiredGrace)
    {
        switch (EffectiveStatus(candidate.Status, candidate.ExpiresAt, now))
        {
            case CommandStatus.Pending:
            case CommandStatus.Delivered:
                return null;
            case CommandStatus.Expired:
                // L'agente non esegue comandi scaduti: senza consegna prima della scadenza non puo' aver pulito.
                if (candidate.DeliveredAt is not { } deliveredAt || deliveredAt > candidate.ExpiresAt)
                {
                    return ReasonExpiredNotDelivered;
                }

                return eventOccurredAt <= candidate.ExpiresAt + skew + expiredGrace ? null : ReasonExpiredTooLate;
            default:
                return ReasonNoCandidate;
        }
    }

    private static bool IsMoreRecent(RetryCleanupCandidate candidate, RetryCleanupCandidate? current) =>
        current is null
        || candidate.IssuedAt > current.IssuedAt
        || (candidate.IssuedAt == current.IssuedAt && candidate.CommandId.CompareTo(current.CommandId) > 0);
}
