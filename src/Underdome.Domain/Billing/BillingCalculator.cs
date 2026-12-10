using Underdome.Domain.Sessions;

namespace Underdome.Domain.Billing;

/// <summary>
/// Calcolo puro di tempo e importo dagli eventi di sessione salvati (TR-01..06, PN-09, D-06;
/// docs/04-progettazione-tecnica.md par. 7, piano 005 par. 5.2). Solo <c>long</c> e <c>decimal</c>.
/// </summary>
public static class BillingCalculator
{
    private const long SecondsPerMinute = 60;
    private const decimal SecondsPerHour = 3600m;

    /// <summary>Calcola il conto di una sessione.</summary>
    /// <param name="events">Eventi salvati, in qualunque ordine, eventualmente duplicati (stesso Id).</param>
    /// <param name="policy">Tariffa e minimo congelati all'apertura (D-23).</param>
    /// <param name="now">Istante corrente, usato come fine solo se la sessione è ancora aperta.</param>
    /// <exception cref="ArgumentException">Un evento non ha i dati richiesti dal suo tipo.</exception>
    public static BillingResult Calculate(IReadOnlyCollection<SessionEvent> events, BillingPolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(policy);

        // 1. Ordine deterministico, poi un solo evento per Id (TR-04).
        var ordered = Deduplicate(Order(events));

        // 2. Coerenza dei dati.
        foreach (var sessionEvent in ordered)
        {
            Validate(sessionEvent);
        }

        var adjustments = ordered
            .Where(e => e.Type == SessionEventType.Adjusted)
            .Select(e => (AdjustedData)e.Data!)
            .ToList();

        // 3. Inizio: NewStart dell'ultima correzione che lo valorizza, altrimenti il primo FirstGameStarted (TR-03, Q05).
        var start = adjustments.LastOrDefault(a => a.NewStart.HasValue)?.NewStart
            ?? ordered.FirstOrDefault(e => e.Type == SessionEventType.FirstGameStarted)?.OccurredAt;

        // 4. Fine: NewEnd dell'ultima correzione che lo valorizza, altrimenti Closed, altrimenti now.
        var end = adjustments.LastOrDefault(a => a.NewEnd.HasValue)?.NewEnd
            ?? ordered.FirstOrDefault(e => e.Type == SessionEventType.Closed)?.OccurredAt
            ?? now;

        // 5-8. Pause e buchi.
        var pauses = CollectPauses(ordered, end);
        var nonBillableGaps = CollectNonBillableGaps(ordered, out var unresolvedGaps);

        long effectiveSeconds = 0;
        long pausedSeconds = 0;
        if (start is { } startAt && end > startAt)
        {
            var window = new TimeInterval(startAt, end);
            var pausedInWindow = TimeIntervals.Union(TimeIntervals.ClipTo(pauses, window));
            var excludedInWindow = TimeIntervals.Union(TimeIntervals.ClipTo(pauses.Concat(nonBillableGaps), window));

            var windowTicks = (end - startAt).Ticks;
            var excludedTicks = TimeIntervals.TotalTicks(excludedInWindow);
            effectiveSeconds = (windowTicks - excludedTicks) / TimeSpan.TicksPerSecond;
            pausedSeconds = TimeIntervals.TotalTicks(pausedInWindow) / TimeSpan.TicksPerSecond;
        }

        // 9. Minimo (TR-02).
        var minimumSeconds = policy.MinimumMinutes * SecondsPerMinute;
        var minimumApplied = effectiveSeconds < minimumSeconds;
        var billedSeconds = minimumApplied ? minimumSeconds : effectiveSeconds;

        // 10. Importo in decimal, arrotondato a metà verso l'alto sul centesimo (D-06).
        var amountCents = (long)Math.Round(
            policy.RateCentsPerHour * (decimal)billedSeconds / SecondsPerHour,
            0,
            MidpointRounding.AwayFromZero);

        // 11. Importo imposto solo dall'ultima correzione (PN-09, Q05).
        var overrideCents = adjustments.Count > 0 ? adjustments[^1].AmountOverrideCents : null;
        var isOverridden = overrideCents.HasValue;
        if (overrideCents is { } overridden)
        {
            amountCents = overridden;
        }

        return new BillingResult(
            EffectiveSeconds: effectiveSeconds,
            BilledSeconds: billedSeconds,
            MinimumApplied: minimumApplied,
            AmountCents: amountCents,
            PausedSeconds: pausedSeconds,
            UnresolvedGaps: unresolvedGaps,
            IsOverridden: isOverridden,
            TimeStartedAt: start,
            EndedAt: end);
    }

    /// <summary>Per istante, poi per sequenza (gli eventi senza sequenza dopo), poi per Id.</summary>
    private static List<SessionEvent> Order(IEnumerable<SessionEvent> events) =>
        events
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Sequence.HasValue ? 0 : 1)
            .ThenBy(e => e.Sequence ?? 0)
            .ThenBy(e => e.Id)
            .ToList();

    /// <summary>Tiene il primo evento per Id nell'ordine deterministico (TR-04).</summary>
    private static List<SessionEvent> Deduplicate(List<SessionEvent> ordered)
    {
        var seen = new HashSet<Guid>();
        return ordered.Where(e => seen.Add(e.Id)).ToList();
    }

    private static void Validate(SessionEvent sessionEvent)
    {
        switch (sessionEvent.Type)
        {
            case SessionEventType.GapDetected:
                if (sessionEvent.Data is not GapDetectedData gap)
                {
                    throw MissingData(sessionEvent, nameof(GapDetectedData));
                }

                if (gap.To < gap.From)
                {
                    throw new ArgumentException(
                        $"Session event {sessionEvent.Id} (GapDetected) ends before it starts.",
                        nameof(sessionEvent));
                }

                break;
            case SessionEventType.GapResolved when sessionEvent.Data is not GapResolvedData:
                throw MissingData(sessionEvent, nameof(GapResolvedData));
            case SessionEventType.Adjusted when sessionEvent.Data is not AdjustedData:
                throw MissingData(sessionEvent, nameof(AdjustedData));
            default:
                break;
        }
    }

    private static ArgumentException MissingData(SessionEvent sessionEvent, string expectedData) =>
        new($"Session event {sessionEvent.Id} ({sessionEvent.Type}) requires data of type {expectedData}.", nameof(sessionEvent));

    /// <summary>
    /// Un Paused apre una pausa se non ce n'è una aperta, un Resumed chiude quella aperta;
    /// gli altri si ignorano (Q05). Una pausa aperta arriva fino a <paramref name="end"/> (TR-05).
    /// </summary>
    private static List<TimeInterval> CollectPauses(List<SessionEvent> ordered, DateTimeOffset end)
    {
        var pauses = new List<TimeInterval>();
        DateTimeOffset? openedAt = null;
        foreach (var sessionEvent in ordered)
        {
            if (sessionEvent.Type == SessionEventType.Paused && openedAt is null)
            {
                openedAt = sessionEvent.OccurredAt;
            }
            else if (sessionEvent.Type == SessionEventType.Resumed && openedAt is { } pausedAt)
            {
                pauses.Add(new TimeInterval(pausedAt, sessionEvent.OccurredAt));
                openedAt = null;
            }
        }

        if (openedAt is { } stillPausedAt)
        {
            pauses.Add(new TimeInterval(stillPausedAt, end));
        }

        return pauses;
    }

    /// <summary>
    /// Buchi la cui ultima decisione è "non fatturabile" (TR-06). I buchi senza decisione si fatturano
    /// e si contano in <paramref name="unresolvedGaps"/>.
    /// </summary>
    private static List<TimeInterval> CollectNonBillableGaps(List<SessionEvent> ordered, out int unresolvedGaps)
    {
        var lastDecision = new Dictionary<Guid, bool>();
        foreach (var sessionEvent in ordered.Where(e => e.Type == SessionEventType.GapResolved))
        {
            var resolution = (GapResolvedData)sessionEvent.Data!;
            lastDecision[resolution.GapEventId] = resolution.Billable;
        }

        var nonBillable = new List<TimeInterval>();
        unresolvedGaps = 0;
        foreach (var sessionEvent in ordered.Where(e => e.Type == SessionEventType.GapDetected))
        {
            var gap = (GapDetectedData)sessionEvent.Data!;
            if (!lastDecision.TryGetValue(sessionEvent.Id, out var billable))
            {
                unresolvedGaps++;
            }
            else if (!billable)
            {
                nonBillable.Add(new TimeInterval(gap.From, gap.To));
            }
        }

        return nonBillable;
    }
}
