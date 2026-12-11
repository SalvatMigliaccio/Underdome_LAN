using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;

namespace Underdome.Server.Stations;

/// <summary>Richiesta di accesso pendente visibile nella scheda postazione (piano 017, par. 5.2; PN-01, PN-02).</summary>
// Req: PN-01, PN-02
public sealed record PendingAccessRequestView(
    Guid Id,
    DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt);

/// <summary>Sessione attiva o in chiusura visibile nella scheda postazione (piano 017, par. 5.2; PN-01, TR-02, TR-04).</summary>
// Req: PN-01, TR-02, TR-04, TR-05
public sealed record ActiveSessionView(
    Guid SessionId,
    SessionStatus Status,
    DateTimeOffset OpenedAt,
    DateTimeOffset? TimeStartedAt,
    DateTimeOffset? ClosedAt,
    bool IsPaused,
    long EffectiveSeconds,
    long BilledSeconds,
    long AmountCents,
    long RateCentsPerHour,
    int MinimumMinutes,
    bool MinimumApplied,
    int UnresolvedGaps,
    PaymentStatus PaymentStatus);

/// <summary>Vista arricchita di una postazione per la mappa del pannello senza chiamate N+1 (piano 017, par. 5.2; PN-01).</summary>
// Req: PN-01, PN-02, PN-05, WL-02, WL-03, NF-09
public sealed record PanelStationView(
    Guid Id,
    int Number,
    string DisplayName,
    Guid ProfileId,
    string ProfileName,
    bool IsEnabled,
    long RateCentsPerHour,
    int MinimumMinutes,
    bool HasAgentToken,
    string? MacAddress,
    string? LastIp,
    string? AgentVersion,
    StationState State,
    ConnectivityState Connectivity,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset? WakeExpiresAt,
    string? ForegroundApp,
    Guid? RunningCatalogItemId,
    string? RunningCatalogItemName,
    PendingAccessRequestView? PendingAccessRequest,
    ActiveSessionView? ActiveSession,
    int OpenAlertsCount);

/// <summary>Interrogazioni arricchite delle postazioni per il pannello gestore (piano 017, par. 5.2).</summary>
// Req: PN-01, NF-09
public interface IPanelStationQueries
{
    Task<PanelStationView?> GetStationAsync(Guid stationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PanelStationView>> ListStationsAsync(CancellationToken cancellationToken = default);
}

public sealed class PanelStationQueries : IPanelStationQueries
{
    private readonly UnderdomeDbContext _db;
    private readonly ISettingsStore _settings;
    private readonly StationPresenceTracker _presence;
    private readonly TimeProvider _time;

    public PanelStationQueries(
        UnderdomeDbContext db,
        ISettingsStore settings,
        StationPresenceTracker presence,
        TimeProvider time)
    {
        _db = db;
        _settings = settings;
        _presence = presence;
        _time = time;
    }

    public async Task<PanelStationView?> GetStationAsync(Guid stationId, CancellationToken cancellationToken = default)
    {
        var station = await _db.Stations.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == stationId, cancellationToken)
            .ConfigureAwait(false);
        if (station is null)
        {
            return null;
        }

        var list = await BuildViewsAsync([station], cancellationToken).ConfigureAwait(false);
        return list.Count == 1 ? list[0] : null;
    }

    public async Task<IReadOnlyList<PanelStationView>> ListStationsAsync(CancellationToken cancellationToken = default)
    {
        var stations = await _db.Stations.AsNoTracking()
            .OrderBy(s => s.Number)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (stations.Count == 0)
        {
            return [];
        }

        return await BuildViewsAsync(stations, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<PanelStationView>> BuildViewsAsync(
        List<Station> stations,
        CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var stationIds = stations.Select(s => s.Id).ToList();
        var profileIds = stations.Select(s => s.ProfileId).Distinct().ToList();

        var profiles = await _db.StationProfiles.AsNoTracking()
            .Where(p => profileIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken)
            .ConfigureAwait(false);

        var ratesRaw = await _db.StationRates.AsNoTracking()
            .Where(r => stationIds.Contains(r.StationId) && r.EffectiveFrom <= now)
            .OrderByDescending(r => r.EffectiveFrom)
            .ThenByDescending(r => r.Id)
            .Select(r => new { r.StationId, r.CentsPerHour })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var ratesByStation = new Dictionary<Guid, long>(stations.Count);
        foreach (var r in ratesRaw)
        {
            ratesByStation.TryAdd(r.StationId, r.CentsPerHour);
        }

        var minimumMinutes = await _settings
            .GetIntAsync(SettingKeys.BillingMinimumMinutes, cancellationToken)
            .ConfigureAwait(false);

        var pendingRequests = await _db.AccessRequests.AsNoTracking()
            .Where(r => stationIds.Contains(r.StationId) && r.Status == AccessRequestStatus.Pending)
            .Select(r => new { r.StationId, r.Id, r.RequestedAt, r.ExpiresAt })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var pendingByStation = new Dictionary<Guid, PendingAccessRequestView>();
        foreach (var req in pendingRequests)
        {
            pendingByStation[req.StationId] = new PendingAccessRequestView(req.Id, req.RequestedAt, req.ExpiresAt);
        }

        var openAlertCounts = await _db.Alerts.AsNoTracking()
            .Where(a => a.StationId != null && stationIds.Contains(a.StationId.Value) && a.AcknowledgedAt == null)
            .GroupBy(a => a.StationId!.Value)
            .Select(g => new { StationId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.StationId, x => x.Count, cancellationToken)
            .ConfigureAwait(false);

        var openSessionStationIds = stations
            .Where(s => s.CurrentState is StationState.SessionOpen or StationState.InGame)
            .Select(s => s.Id)
            .ToList();
        var closingStationIds = stations
            .Where(s => s.CurrentState == StationState.Closing)
            .Select(s => s.Id)
            .ToList();

        var activeSessionsByStation = new Dictionary<Guid, Session>();
        if (openSessionStationIds.Count > 0)
        {
            var openSessions = await _db.Sessions.AsNoTracking()
                .Where(s => openSessionStationIds.Contains(s.StationId) && s.Status == SessionStatus.Open)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var session in openSessions)
            {
                activeSessionsByStation[session.StationId] = session;
            }
        }

        if (closingStationIds.Count > 0)
        {
            var closedSessions = await _db.Sessions.AsNoTracking()
                .Where(s => closingStationIds.Contains(s.StationId) && s.Status == SessionStatus.Closed)
                .OrderByDescending(s => s.OpenedAt)
                .ThenByDescending(s => s.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var session in closedSessions)
            {
                activeSessionsByStation.TryAdd(session.StationId, session);
            }
        }

        var eventsBySession = new Dictionary<Guid, List<SessionEvent>>();
        if (activeSessionsByStation.Count > 0)
        {
            var sessionIds = activeSessionsByStation.Values.Select(s => s.Id).ToList();
            var events = await _db.SessionEvents.AsNoTracking()
                .Where(e => sessionIds.Contains(e.SessionId))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            foreach (var ev in events)
            {
                if (!eventsBySession.TryGetValue(ev.SessionId, out var list))
                {
                    list = [];
                    eventsBySession[ev.SessionId] = list;
                }

                list.Add(ev);
            }
        }

        var result = new List<PanelStationView>(stations.Count);
        foreach (var station in stations)
        {
            var presence = _presence.Get(station.Id);
            var lastSeen = Latest(station.LastSeenAt, presence.LastMessageAt);
            var wakeExpiresAt = presence.Connectivity == ConnectivityState.WakingUp ? presence.WakeExpiresAt : null;

            PendingAccessRequestView? pendingRequest = station.CurrentState == StationState.AccessRequested
                && pendingByStation.TryGetValue(station.Id, out var pr)
                ? pr
                : null;

            ActiveSessionView? activeSessionView = null;
            if (activeSessionsByStation.TryGetValue(station.Id, out var session))
            {
                var sessionEvents = eventsBySession.TryGetValue(session.Id, out var evList)
                    ? evList
                    : [];
                var billing = SessionBilling.Calculate(session, sessionEvents, now);
                var isPaused = session.Status == SessionStatus.Open && SessionBilling.ComputeIsPaused(sessionEvents);
                activeSessionView = new ActiveSessionView(
                    SessionId: session.Id,
                    Status: session.Status,
                    OpenedAt: session.OpenedAt,
                    TimeStartedAt: billing.TimeStartedAt,
                    ClosedAt: session.Status == SessionStatus.Closed ? (billing.EndedAt ?? session.ClosedAt) : null,
                    IsPaused: isPaused,
                    EffectiveSeconds: billing.EffectiveSeconds,
                    BilledSeconds: billing.BilledSeconds,
                    AmountCents: billing.AmountCents,
                    RateCentsPerHour: session.RateCentsPerHourSnapshot,
                    MinimumMinutes: session.MinimumMinutesSnapshot,
                    MinimumApplied: billing.MinimumApplied,
                    UnresolvedGaps: billing.UnresolvedGaps,
                    PaymentStatus: session.PaymentStatus);
            }

            result.Add(new PanelStationView(
                Id: station.Id,
                Number: station.Number,
                DisplayName: station.DisplayName,
                ProfileId: station.ProfileId,
                ProfileName: profiles.GetValueOrDefault(station.ProfileId, string.Empty),
                IsEnabled: station.IsEnabled,
                RateCentsPerHour: ratesByStation.GetValueOrDefault(station.Id, 0L),
                MinimumMinutes: minimumMinutes,
                HasAgentToken: station.AgentTokenHash is not null,
                MacAddress: station.MacAddress,
                LastIp: station.LastIp,
                AgentVersion: station.AgentVersion,
                State: station.CurrentState,
                Connectivity: presence.Connectivity,
                LastSeenAt: lastSeen,
                WakeExpiresAt: wakeExpiresAt,
                ForegroundApp: presence.LastStatus?.ForegroundApp,
                RunningCatalogItemId: presence.LastStatus?.RunningCatalogItemId,
                RunningCatalogItemName: null,
                PendingAccessRequest: pendingRequest,
                ActiveSession: activeSessionView,
                OpenAlertsCount: openAlertCounts.GetValueOrDefault(station.Id, 0)));
        }

        return result;
    }

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b)
    {
        if (a is null)
        {
            return b;
        }

        if (b is null)
        {
            return a;
        }

        return a.Value >= b.Value ? a : b;
    }
}
