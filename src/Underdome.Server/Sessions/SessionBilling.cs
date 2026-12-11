using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Domain.Billing;
using Underdome.Domain.Sessions;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using DomainSessionEvent = Underdome.Domain.Sessions.SessionEvent;
using EntitySessionEvent = Underdome.Server.Persistence.Entities.SessionEvent;

namespace Underdome.Server.Sessions;

/// <summary>
/// Calcolo del conto sul server dagli eventi di sessione salvati (piano 012, par. 5.3; TR-01..06, D-23).
/// Delega la formula pura a <see cref="BillingCalculator"/> usando solo interi <c>long</c> e <c>decimal</c>.
/// </summary>
// Req: TR-01, TR-02, TR-03, TR-04, TR-05, TR-06, D-23
public interface ISessionBilling
{
    Task<BillingResult> CalculateAsync(Session session, CancellationToken cancellationToken = default);

    Task<(BillingResult Result, bool IsPaused)> CalculateWithStateAsync(Session session, CancellationToken cancellationToken = default);

    Task<BillView?> GetBillAsync(Guid sessionId, CancellationToken cancellationToken = default);
}

public sealed class SessionBilling : ISessionBilling
{
    private readonly UnderdomeDbContext _db;
    private readonly TimeProvider _time;
    private readonly ILogger<SessionBilling> _logger;

    public SessionBilling(
        UnderdomeDbContext db,
        TimeProvider time,
        ILogger<SessionBilling> logger)
    {
        _db = db;
        _time = time;
        _logger = logger;
    }

    public async Task<BillingResult> CalculateAsync(Session session, CancellationToken cancellationToken = default)
    {
        var (result, _) = await CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<(BillingResult Result, bool IsPaused)> CalculateWithStateAsync(
        Session session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        var events = await LoadSessionEventsAsync(session.Id, cancellationToken).ConfigureAwait(false);
        var result = Calculate(session, events, _time.GetUtcNow());
        var isPaused = session.Status == SessionStatus.Open && ComputeIsPaused(events);
        return (result, isPaused);
    }

    public async Task<BillView?> GetBillAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var row = await _db.Sessions.AsNoTracking()
            .Where(s => s.Id == sessionId)
            .Join(
                _db.Stations.AsNoTracking(),
                s => s.StationId,
                st => st.Id,
                (session, station) => new { Session = session, StationNumber = station.Number })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var session = row.Session;
        var result = await CalculateAsync(session, cancellationToken).ConfigureAwait(false);

        // Par. 5.3: AmountCents salvato alla chiusura e' una cache; se differisce dal ricalcolo dagli eventi
        // (es. eventi tardivi), registra Warning e AuditEntry BillRecalculated e riallinea la cache.
        if (session.Status == SessionStatus.Closed
            && session.AmountCents is { } cached
            && cached != result.AmountCents)
        {
            var now = _time.GetUtcNow();
            SessionsLog.BillRecalculated(_logger, session.Id, row.StationNumber, cached, result.AmountCents);

            var tracked = await _db.Sessions
                .SingleAsync(s => s.Id == session.Id, cancellationToken)
                .ConfigureAwait(false);
            tracked.AmountCents = result.AmountCents;

            _db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.CreateVersion7(now),
                OccurredAt = now,
                ActorType = ActorType.System,
                ActorId = null,
                Action = AuditActions.BillRecalculated,
                TargetType = "Session",
                TargetId = session.Id.ToString(),
                DetailsJson = JsonDefaults.Serialize(new
                {
                    stationId = session.StationId,
                    stationNumber = row.StationNumber,
                    cachedAmountCents = cached,
                    recalculatedAmountCents = result.AmountCents,
                }),
            });

            if (_db.Database.CurrentTransaction is null)
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return ToBillView(session, row.StationNumber, result);
    }

    internal static BillingResult Calculate(
        Session session,
        IReadOnlyCollection<EntitySessionEvent> events,
        DateTimeOffset now)
    {
        var policy = new BillingPolicy(session.RateCentsPerHourSnapshot, session.MinimumMinutesSnapshot);
        var domainEvents = events.Select(ToDomainEvent).ToList();
        return BillingCalculator.Calculate(domainEvents, policy, now);
    }

    internal static BillView ToBillView(Session session, int stationNumber, BillingResult result) =>
        new(
            SessionId: session.Id,
            StationNumber: stationNumber,
            OpenedAt: session.OpenedAt,
            TimeStartedAt: result.TimeStartedAt,
            ClosedAt: session.Status == SessionStatus.Closed ? (result.EndedAt ?? session.ClosedAt) : null,
            EffectiveSeconds: result.EffectiveSeconds,
            BilledSeconds: result.BilledSeconds,
            MinimumApplied: result.MinimumApplied,
            PausedSeconds: result.PausedSeconds,
            RateCentsPerHour: session.RateCentsPerHourSnapshot,
            MinimumMinutes: session.MinimumMinutesSnapshot,
            AmountCents: result.AmountCents,
            PaymentStatus: session.PaymentStatus,
            UnresolvedGaps: result.UnresolvedGaps,
            IsOverridden: result.IsOverridden);

    /// <summary>Stato corrente di pausa ricavato dagli eventi nell'ordine deterministico di <see cref="BillingCalculator"/>.</summary>
    internal static bool ComputeIsPaused(IReadOnlyCollection<EntitySessionEvent> events)
    {
        var paused = false;
        var seen = new HashSet<Guid>();
        foreach (var e in events
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.AgentSequence.HasValue ? 0 : 1)
            .ThenBy(e => e.AgentSequence ?? 0)
            .ThenBy(e => e.Id))
        {
            if (!seen.Add(e.Id))
            {
                continue;
            }

            if (e.Type == SessionEventType.Paused && !paused)
            {
                paused = true;
            }
            else if (e.Type == SessionEventType.Resumed && paused)
            {
                paused = false;
            }
        }

        return paused;
    }

    internal async Task<List<EntitySessionEvent>> LoadSessionEventsAsync(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        var persisted = await _db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Include eventuali eventi appena aggiunti nella transazione corrente prima del SaveChangesAsync.
        var pending = _db.ChangeTracker.Entries<EntitySessionEvent>()
            .Where(e => e.State == EntityState.Added && e.Entity.SessionId == sessionId)
            .Select(e => e.Entity)
            .ToList();

        if (pending.Count == 0)
        {
            return persisted;
        }

        persisted.AddRange(pending);
        return persisted;
    }

    private static DomainSessionEvent ToDomainEvent(EntitySessionEvent entity) =>
        new(
            Id: entity.Id,
            Type: entity.Type,
            OccurredAt: entity.OccurredAt,
            Sequence: entity.AgentSequence,
            Data: DeserializeData(entity.Type, entity.PayloadJson));

    private static SessionEventData? DeserializeData(SessionEventType type, string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return null;
        }

        return type switch
        {
            SessionEventType.FirstGameStarted or SessionEventType.GameStarted or SessionEventType.GameStopped =>
                JsonSerializer.Deserialize<GameData>(payloadJson, JsonDefaults.Options),
            SessionEventType.GapDetected =>
                JsonSerializer.Deserialize<GapDetectedData>(payloadJson, JsonDefaults.Options),
            SessionEventType.GapResolved =>
                JsonSerializer.Deserialize<GapResolvedData>(payloadJson, JsonDefaults.Options),
            SessionEventType.Adjusted =>
                JsonSerializer.Deserialize<AdjustedData>(payloadJson, JsonDefaults.Options),
            _ => null,
        };
    }
}
