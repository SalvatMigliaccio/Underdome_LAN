using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Domain.Sessions;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Time;
using EntitySessionEvent = Underdome.Server.Persistence.Entities.SessionEvent;

namespace Underdome.Server.Sessions;

/// <summary>Vista di un buco temporale rilevato nella sessione (piano 018, par. 5.2; TR-06).</summary>
// Req: TR-06
public sealed record SessionGapView(
    Guid GapEventId,
    DateTimeOffset From,
    DateTimeOffset To,
    bool Resolved,
    bool Billable);

/// <summary>Vista di una rettifica manuale registrata nella sessione (piano 018, par. 5.2; PN-09).</summary>
// Req: PN-09, NF-06
public sealed record SessionAdjustmentView(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid? ActorId,
    string? ActorName,
    string Reason,
    DateTimeOffset? NewStart,
    DateTimeOffset? NewEnd,
    long? AmountOverrideCents);

/// <summary>Riga compatta della cronologia degli eventi di sessione (piano 018, par. 5.2).</summary>
// Req: TR-04, NF-06
public sealed record SessionEventSummaryView(
    Guid Id,
    SessionEventType Type,
    DateTimeOffset OccurredAt,
    SessionEventSource Source,
    Guid? ActorId,
    string? ActorName);

/// <summary>Dettaglio completo di una sessione per il pannello (piano 018, par. 5.2; PN-06, PN-09, TR-06).</summary>
// Req: PN-06, PN-09, TR-06, NF-06
public sealed record SessionDetailView(
    BillView Bill,
    Guid StationId,
    string StationDisplayName,
    SessionStatus Status,
    SessionOpenedVia OpenedVia,
    Guid? OpenedBy,
    string? OpenedByName,
    DateTimeOffset? PaidAt,
    Guid? PaidBy,
    string? PaidByName,
    IReadOnlyList<SessionGapView> Gaps,
    IReadOnlyList<SessionAdjustmentView> Adjustments,
    IReadOnlyList<SessionEventSummaryView> Events);

/// <summary>Riepilogo giornaliero per singola postazione (piano 018, par. 5.2; PN-07). Solo interi <c>long</c>/<c>int</c>.</summary>
// Req: PN-07, TR-02
public sealed record StationDailySummaryView(
    Guid StationId,
    int StationNumber,
    string DisplayName,
    int SessionsCount,
    long EffectiveSeconds,
    long BilledSeconds,
    long TotalCents);

/// <summary>Resoconto giornaliero della sala nel fuso <c>Europe/Rome</c> (piano 018, par. 5.2; PN-07).
/// Tutti gli importi sono in centesimi interi (<c>long</c>), mai <c>double</c>/<c>float</c>.</summary>
// Req: PN-07, TR-02
public sealed record DailyReportView(
    DateOnly Date,
    string TimeZone,
    int TotalClosedSessions,
    int PaidSessionsCount,
    int UnpaidSessionsCount,
    int OpenSessionsCount,
    long PaidTotalCents,
    long UnpaidTotalCents,
    long GrandTotalCents,
    IReadOnlyList<StationDailySummaryView> ByStation,
    IReadOnlyList<BillView> UnpaidSessions);

/// <summary>Riga dello storico sessioni filtrabile (piano 018, par. 5.2; PN-08). Solo interi <c>long</c>/<c>int</c>.</summary>
// Req: PN-08, TR-02
public sealed record SessionSummaryView(
    Guid SessionId,
    Guid StationId,
    int StationNumber,
    string StationDisplayName,
    SessionStatus Status,
    DateTimeOffset OpenedAt,
    DateTimeOffset? TimeStartedAt,
    DateTimeOffset? ClosedAt,
    long EffectiveSeconds,
    long BilledSeconds,
    bool MinimumApplied,
    long PausedSeconds,
    long RateCentsPerHour,
    int MinimumMinutes,
    long AmountCents,
    PaymentStatus PaymentStatus,
    DateTimeOffset? PaidAt,
    int UnresolvedGaps,
    bool IsOverridden,
    bool HasAdjustments);

/// <summary>Risultato paginato dello storico sessioni (piano 018, par. 5.2; PN-08).</summary>
// Req: PN-08
public sealed record PagedSessionsView(
    IReadOnlyList<SessionSummaryView> Items,
    int TotalCount,
    int Page,
    int PageSize);

/// <summary>Riga dati per l'esportazione CSV delle sessioni (piano 018, par. 5.2; PN-08, Q48).</summary>
// Req: PN-08, TR-02
public sealed record SessionCsvRow(
    Guid SessionId,
    int StationNumber,
    string StationDisplayName,
    DateTimeOffset OpenedAt,
    DateTimeOffset? TimeStartedAt,
    DateTimeOffset? ClosedAt,
    long EffectiveSeconds,
    long BilledSeconds,
    bool MinimumApplied,
    long PausedSeconds,
    long RateCentsPerHour,
    long AmountCents,
    PaymentStatus PaymentStatus,
    DateTimeOffset? PaidAt,
    bool HasAdjustments,
    string AdjustmentNotes);

/// <summary>Interrogazioni di cassa, dettaglio sessione, resoconto giornaliero e storico (piano 018, par. 5.2).</summary>
// Req: PN-06, PN-07, PN-08, PN-09, TR-02, TR-06
public interface ISessionReportsService
{
    Task<SessionDetailView?> GetSessionDetailAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default);

    Task<DailyReportView> GetDailyReportAsync(
        DateOnly localDate,
        CancellationToken cancellationToken = default);

    Task<PagedSessionsView> QuerySessionsAsync(
        DateOnly? fromDate,
        DateOnly? toDate,
        Guid? stationId,
        PaymentStatus? paymentStatus,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SessionCsvRow>> QuerySessionsForCsvAsync(
        DateOnly fromDate,
        DateOnly toDate,
        Guid? stationId,
        PaymentStatus? paymentStatus,
        CancellationToken cancellationToken = default);
}

public sealed class SessionReportsService : ISessionReportsService
{
    private readonly UnderdomeDbContext _db;
    private readonly ServerTimeZone _timeZone;
    private readonly TimeProvider _time;

    public SessionReportsService(
        UnderdomeDbContext db,
        ServerTimeZone timeZone,
        TimeProvider time)
    {
        _db = db;
        _timeZone = timeZone;
        _time = time;
    }

    public async Task<SessionDetailView?> GetSessionDetailAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var row = await _db.Sessions.AsNoTracking()
            .Where(s => s.Id == sessionId)
            .Join(
                _db.Stations.AsNoTracking(),
                s => s.StationId,
                st => st.Id,
                (session, station) => new
                {
                    Session = session,
                    StationNumber = station.Number,
                    StationDisplayName = station.DisplayName,
                })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var rawEvents = await _db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var orderedEvents = OrderAndDeduplicate(rawEvents);
        var now = _time.GetUtcNow();
        var billing = SessionBilling.Calculate(row.Session, orderedEvents, now);
        var billView = SessionBilling.ToBillView(row.Session, row.StationNumber, billing);

        var operatorIds = new HashSet<Guid>();
        if (row.Session.OpenedBy is { } openedBy)
        {
            operatorIds.Add(openedBy);
        }

        if (row.Session.PaidBy is { } paidBy)
        {
            operatorIds.Add(paidBy);
        }

        foreach (var ev in orderedEvents)
        {
            if (ev.Source == SessionEventSource.Server && ev.ActorId is { } actorId)
            {
                operatorIds.Add(actorId);
            }
        }

        var operatorNames = operatorIds.Count > 0
            ? await _db.Operators.AsNoTracking()
                .Where(o => operatorIds.Contains(o.Id))
                .ToDictionaryAsync(o => o.Id, o => o.Name, cancellationToken)
                .ConfigureAwait(false)
            : [];

        var lastGapDecision = new Dictionary<Guid, bool>();
        foreach (var ev in orderedEvents.Where(e => e.Type == SessionEventType.GapResolved))
        {
            var resolvedData = DeserializePayload<GapResolvedData>(ev.PayloadJson);
            if (resolvedData is not null)
            {
                lastGapDecision[resolvedData.GapEventId] = resolvedData.Billable;
            }
        }

        var gaps = new List<SessionGapView>();
        foreach (var ev in orderedEvents.Where(e => e.Type == SessionEventType.GapDetected))
        {
            var gapData = DeserializePayload<GapDetectedData>(ev.PayloadJson);
            if (gapData is null)
            {
                continue;
            }

            var isResolved = lastGapDecision.TryGetValue(ev.Id, out var billable);
            gaps.Add(new SessionGapView(
                GapEventId: ev.Id,
                From: gapData.From,
                To: gapData.To,
                Resolved: isResolved,
                Billable: isResolved ? billable : true));
        }

        var adjustments = new List<SessionAdjustmentView>();
        foreach (var ev in orderedEvents.Where(e => e.Type == SessionEventType.Adjusted))
        {
            var adjustedData = DeserializePayload<AdjustedData>(ev.PayloadJson);
            if (adjustedData is null)
            {
                continue;
            }

            adjustments.Add(new SessionAdjustmentView(
                EventId: ev.Id,
                OccurredAt: ev.OccurredAt,
                ActorId: ev.ActorId,
                ActorName: ResolveName(ev.ActorId, operatorNames),
                Reason: adjustedData.Reason,
                NewStart: adjustedData.NewStart,
                NewEnd: adjustedData.NewEnd,
                AmountOverrideCents: adjustedData.AmountOverrideCents));
        }

        var eventSummaries = orderedEvents
            .Select(ev => new SessionEventSummaryView(
                Id: ev.Id,
                Type: ev.Type,
                OccurredAt: ev.OccurredAt,
                Source: ev.Source,
                ActorId: ev.ActorId,
                ActorName: ev.Source == SessionEventSource.Server ? ResolveName(ev.ActorId, operatorNames) : null))
            .ToList();

        return new SessionDetailView(
            Bill: billView,
            StationId: row.Session.StationId,
            StationDisplayName: row.StationDisplayName,
            Status: row.Session.Status,
            OpenedVia: row.Session.OpenedVia,
            OpenedBy: row.Session.OpenedBy,
            OpenedByName: ResolveName(row.Session.OpenedBy, operatorNames),
            PaidAt: row.Session.PaidAt,
            PaidBy: row.Session.PaidBy,
            PaidByName: ResolveName(row.Session.PaidBy, operatorNames),
            Gaps: gaps,
            Adjustments: adjustments,
            Events: eventSummaries);
    }

    public async Task<DailyReportView> GetDailyReportAsync(
        DateOnly localDate,
        CancellationToken cancellationToken = default)
    {
        var startUtc = _timeZone.ToUtc(localDate.ToDateTime(TimeOnly.MinValue));
        var endUtc = _timeZone.ToUtc(localDate.AddDays(1).ToDateTime(TimeOnly.MinValue));

        var closedOfDay = await _db.Sessions.AsNoTracking()
            .Where(s => s.Status == SessionStatus.Closed
                && s.ClosedAt != null
                && s.ClosedAt >= startUtc
                && s.ClosedAt < endUtc)
            .OrderByDescending(s => s.ClosedAt)
            .ThenByDescending(s => s.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var openCount = await _db.Sessions.AsNoTracking()
            .CountAsync(s => s.Status == SessionStatus.Open, cancellationToken)
            .ConfigureAwait(false);

        var unpaidAll = await _db.Sessions.AsNoTracking()
            .Where(s => s.Status == SessionStatus.Closed && s.PaymentStatus == PaymentStatus.Unpaid)
            .OrderByDescending(s => s.ClosedAt)
            .ThenByDescending(s => s.OpenedAt)
            .ThenByDescending(s => s.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var allSessionIds = closedOfDay
            .Select(s => s.Id)
            .Concat(unpaidAll.Select(s => s.Id))
            .Distinct()
            .ToList();

        var allStationIds = closedOfDay
            .Select(s => s.StationId)
            .Concat(unpaidAll.Select(s => s.StationId))
            .Distinct()
            .ToList();

        var stationsById = await LoadStationsByIdAsync(allStationIds, cancellationToken).ConfigureAwait(false);
        var eventsBySession = await LoadEventsBySessionIdAsync(allSessionIds, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();

        var paidSessionsCount = 0;
        var unpaidSessionsCount = 0;
        long paidTotalCents = 0;
        long unpaidTotalCents = 0;

        var stationAccumulators = new Dictionary<Guid, StationAccumulator>();
        foreach (var session in closedOfDay)
        {
            var events = eventsBySession.GetValueOrDefault(session.Id) ?? [];
            var billing = SessionBilling.Calculate(session, events, now);

            if (session.PaymentStatus == PaymentStatus.Paid)
            {
                paidSessionsCount++;
                paidTotalCents = checked(paidTotalCents + billing.AmountCents);
            }
            else
            {
                unpaidSessionsCount++;
                unpaidTotalCents = checked(unpaidTotalCents + billing.AmountCents);
            }

            if (!stationAccumulators.TryGetValue(session.StationId, out var acc))
            {
                var station = stationsById.GetValueOrDefault(session.StationId);
                acc = new StationAccumulator(
                    session.StationId,
                    station?.Number ?? 0,
                    station?.DisplayName ?? string.Empty);
                stationAccumulators[session.StationId] = acc;
            }

            acc.SessionsCount++;
            acc.EffectiveSeconds = checked(acc.EffectiveSeconds + billing.EffectiveSeconds);
            acc.BilledSeconds = checked(acc.BilledSeconds + billing.BilledSeconds);
            acc.TotalCents = checked(acc.TotalCents + billing.AmountCents);
        }

        var grandTotalCents = checked(paidTotalCents + unpaidTotalCents);

        var byStation = stationAccumulators.Values
            .OrderBy(a => a.StationNumber)
            .ThenBy(a => a.StationId)
            .Select(a => new StationDailySummaryView(
                StationId: a.StationId,
                StationNumber: a.StationNumber,
                DisplayName: a.DisplayName,
                SessionsCount: a.SessionsCount,
                EffectiveSeconds: a.EffectiveSeconds,
                BilledSeconds: a.BilledSeconds,
                TotalCents: a.TotalCents))
            .ToList();

        var unpaidBills = unpaidAll
            .Select(session =>
            {
                var events = eventsBySession.GetValueOrDefault(session.Id) ?? [];
                var billing = SessionBilling.Calculate(session, events, now);
                var stationNumber = stationsById.TryGetValue(session.StationId, out var st) ? st.Number : 0;
                return SessionBilling.ToBillView(session, stationNumber, billing);
            })
            .ToList();

        return new DailyReportView(
            Date: localDate,
            TimeZone: _timeZone.Zone.Id,
            TotalClosedSessions: closedOfDay.Count,
            PaidSessionsCount: paidSessionsCount,
            UnpaidSessionsCount: unpaidSessionsCount,
            OpenSessionsCount: openCount,
            PaidTotalCents: paidTotalCents,
            UnpaidTotalCents: unpaidTotalCents,
            GrandTotalCents: grandTotalCents,
            ByStation: byStation,
            UnpaidSessions: unpaidBills);
    }

    public async Task<PagedSessionsView> QuerySessionsAsync(
        DateOnly? fromDate,
        DateOnly? toDate,
        Guid? stationId,
        PaymentStatus? paymentStatus,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = BuildFilteredQuery(fromDate, toDate, stationId, paymentStatus);

        var totalCount = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        if (totalCount == 0)
        {
            return new PagedSessionsView([], 0, page, pageSize);
        }

        var pageRows = await query
            .OrderByDescending(s => s.OpenedAt)
            .ThenByDescending(s => s.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var sessionIds = pageRows.Select(s => s.Id).ToList();
        var stationIds = pageRows.Select(s => s.StationId).Distinct().ToList();

        var stationsById = await LoadStationsByIdAsync(stationIds, cancellationToken).ConfigureAwait(false);
        var eventsBySession = await LoadEventsBySessionIdAsync(sessionIds, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();

        var items = pageRows
            .Select(session =>
            {
                var events = eventsBySession.GetValueOrDefault(session.Id) ?? [];
                var billing = SessionBilling.Calculate(session, events, now);
                var station = stationsById.GetValueOrDefault(session.StationId);
                var hasAdjustments = events.Any(e => e.Type == SessionEventType.Adjusted);

                return new SessionSummaryView(
                    SessionId: session.Id,
                    StationId: session.StationId,
                    StationNumber: station?.Number ?? 0,
                    StationDisplayName: station?.DisplayName ?? string.Empty,
                    Status: session.Status,
                    OpenedAt: session.OpenedAt,
                    TimeStartedAt: billing.TimeStartedAt,
                    ClosedAt: session.Status == SessionStatus.Closed ? (billing.EndedAt ?? session.ClosedAt) : null,
                    EffectiveSeconds: billing.EffectiveSeconds,
                    BilledSeconds: billing.BilledSeconds,
                    MinimumApplied: billing.MinimumApplied,
                    PausedSeconds: billing.PausedSeconds,
                    RateCentsPerHour: session.RateCentsPerHourSnapshot,
                    MinimumMinutes: session.MinimumMinutesSnapshot,
                    AmountCents: billing.AmountCents,
                    PaymentStatus: session.PaymentStatus,
                    PaidAt: session.PaidAt,
                    UnresolvedGaps: billing.UnresolvedGaps,
                    IsOverridden: billing.IsOverridden,
                    HasAdjustments: hasAdjustments);
            })
            .ToList();

        return new PagedSessionsView(items, totalCount, page, pageSize);
    }

    public async Task<IReadOnlyList<SessionCsvRow>> QuerySessionsForCsvAsync(
        DateOnly fromDate,
        DateOnly toDate,
        Guid? stationId,
        PaymentStatus? paymentStatus,
        CancellationToken cancellationToken = default)
    {
        var sessions = await BuildFilteredQuery(fromDate, toDate, stationId, paymentStatus)
            .OrderByDescending(s => s.OpenedAt)
            .ThenByDescending(s => s.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (sessions.Count == 0)
        {
            return [];
        }

        var sessionIds = sessions.Select(s => s.Id).ToList();
        var stationIds = sessions.Select(s => s.StationId).Distinct().ToList();

        var stationsById = await LoadStationsByIdAsync(stationIds, cancellationToken).ConfigureAwait(false);
        var eventsBySession = await LoadEventsBySessionIdAsync(sessionIds, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();

        var rows = new List<SessionCsvRow>(sessions.Count);
        foreach (var session in sessions)
        {
            var rawEvents = eventsBySession.GetValueOrDefault(session.Id) ?? [];
            var orderedEvents = OrderAndDeduplicate(rawEvents);
            var billing = SessionBilling.Calculate(session, orderedEvents, now);
            var station = stationsById.GetValueOrDefault(session.StationId);

            var reasons = orderedEvents
                .Where(e => e.Type == SessionEventType.Adjusted)
                .Select(e => DeserializePayload<AdjustedData>(e.PayloadJson)?.Reason)
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r!)
                .ToList();

            rows.Add(new SessionCsvRow(
                SessionId: session.Id,
                StationNumber: station?.Number ?? 0,
                StationDisplayName: station?.DisplayName ?? string.Empty,
                OpenedAt: session.OpenedAt,
                TimeStartedAt: billing.TimeStartedAt,
                ClosedAt: session.Status == SessionStatus.Closed ? (billing.EndedAt ?? session.ClosedAt) : null,
                EffectiveSeconds: billing.EffectiveSeconds,
                BilledSeconds: billing.BilledSeconds,
                MinimumApplied: billing.MinimumApplied,
                PausedSeconds: billing.PausedSeconds,
                RateCentsPerHour: session.RateCentsPerHourSnapshot,
                AmountCents: billing.AmountCents,
                PaymentStatus: session.PaymentStatus,
                PaidAt: session.PaidAt,
                HasAdjustments: reasons.Count > 0,
                AdjustmentNotes: reasons.Count > 0 ? string.Join(" | ", reasons) : string.Empty));
        }

        return rows;
    }

    private IQueryable<Session> BuildFilteredQuery(
        DateOnly? from,
        DateOnly? to,
        Guid? stationId,
        PaymentStatus? paymentStatus)
    {
        var query = _db.Sessions.AsNoTracking();

        if (from is { } fromDate)
        {
            var fromUtc = _timeZone.ToUtc(fromDate.ToDateTime(TimeOnly.MinValue));
            query = query.Where(s => s.OpenedAt >= fromUtc);
        }

        if (to is { } toDate)
        {
            var toExclusiveUtc = _timeZone.ToUtc(toDate.AddDays(1).ToDateTime(TimeOnly.MinValue));
            query = query.Where(s => s.OpenedAt < toExclusiveUtc);
        }

        if (stationId is { } targetStationId)
        {
            query = query.Where(s => s.StationId == targetStationId);
        }

        if (paymentStatus is { } targetPaymentStatus)
        {
            query = query.Where(s => s.PaymentStatus == targetPaymentStatus);
        }

        return query;
    }

    private async Task<Dictionary<Guid, StationInfo>> LoadStationsByIdAsync(
        List<Guid> stationIds,
        CancellationToken cancellationToken)
    {
        if (stationIds.Count == 0)
        {
            return [];
        }

        return await _db.Stations.AsNoTracking()
            .Where(s => stationIds.Contains(s.Id))
            .Select(s => new StationInfo(s.Id, s.Number, s.DisplayName))
            .ToDictionaryAsync(s => s.Id, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<Dictionary<Guid, List<EntitySessionEvent>>> LoadEventsBySessionIdAsync(
        List<Guid> sessionIds,
        CancellationToken cancellationToken)
    {
        if (sessionIds.Count == 0)
        {
            return [];
        }

        var events = await _db.SessionEvents.AsNoTracking()
            .Where(e => sessionIds.Contains(e.SessionId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return events
            .GroupBy(e => e.SessionId)
            .ToDictionary(g => g.Key, g => g.ToList());
    }

    private static List<EntitySessionEvent> OrderAndDeduplicate(IReadOnlyCollection<EntitySessionEvent> events)
    {
        var seen = new HashSet<Guid>();
        return events
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.AgentSequence.HasValue ? 0 : 1)
            .ThenBy(e => e.AgentSequence ?? 0)
            .ThenBy(e => e.Id)
            .Where(e => seen.Add(e.Id))
            .ToList();
    }

    private static T? DeserializePayload<T>(string? payloadJson)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return null;
        }

        return JsonSerializer.Deserialize<T>(payloadJson, JsonDefaults.Options);
    }

    private static string? ResolveName(Guid? operatorId, Dictionary<Guid, string> operatorNames) =>
        operatorId is { } id && operatorNames.TryGetValue(id, out var name) ? name : null;

    private sealed record StationInfo(Guid Id, int Number, string DisplayName);

    private sealed class StationAccumulator(Guid stationId, int stationNumber, string displayName)
    {
        public Guid StationId { get; } = stationId;

        public int StationNumber { get; } = stationNumber;

        public string DisplayName { get; } = displayName;

        public int SessionsCount { get; set; }

        public long EffectiveSeconds { get; set; }

        public long BilledSeconds { get; set; }

        public long TotalCents { get; set; }
    }
}
