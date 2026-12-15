using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Billing;
using Underdome.Domain.Sessions;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Stations;
using EntitySessionEvent = Underdome.Server.Persistence.Entities.SessionEvent;

namespace Underdome.Server.Sessions;

/// <summary>Esito tipizzato di un'operazione su sessioni o richieste di accesso (piano 012, par. 5.1).</summary>
// Req: TR-01, TR-02, TR-03, TR-05, CV-03, D-08, D-19
public enum SessionOperationStatus
{
    Ok,
    NotFound,
    InvalidState,
    StationOffline,
    AlreadyPaused,
    NotPaused,
    NoRateConfigured,
    Expired,
    ValidationError,
}

/// <summary>Richiesta di rettifica manuale di una sessione (piano 018, par. 5.1; PN-09).</summary>
// Req: PN-09, NF-06
public sealed record SessionAdjustmentRequest(
    string Reason,
    DateTimeOffset? NewStart = null,
    DateTimeOffset? NewEnd = null,
    long? AmountOverrideCents = null,
    bool ClearAmountOverride = false);

/// <summary>Risultato delle operazioni di <see cref="ISessionService"/>: mai eccezioni per i casi previsti.</summary>
// Req: TR-01, TR-02, TR-03, TR-05, TR-06, CV-03, D-08, D-19, PN-09
public sealed record SessionOperationResult(
    SessionOperationStatus Status,
    Guid? AccessRequestId = null,
    Guid? SessionId = null,
    Guid? CommandId = null,
    BillView? Bill = null,
    string? Error = null)
{
    public bool IsOk => Status == SessionOperationStatus.Ok;

    public static SessionOperationResult Ok(
        Guid? accessRequestId = null,
        Guid? sessionId = null,
        Guid? commandId = null,
        BillView? bill = null) => new(SessionOperationStatus.Ok, accessRequestId, sessionId, commandId, bill);

    public static SessionOperationResult Fail(SessionOperationStatus status, string? error = null) => new(status, Error: error);
}

/// <summary>Ciclo di vita di richieste di accesso, sessioni e conto sul server (piano 012, par. 5.1–5.4).</summary>
// Req: TR-01, TR-02, TR-03, TR-04, TR-05, CV-01, CV-03, D-08, D-19, D-23, PN-06, PN-07, NF-06
public interface ISessionService
{
    Task<SessionOperationResult> CreateAccessRequestAsync(
        Guid stationId,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> CancelAccessRequestAsync(
        Guid stationId,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> AcceptAccessRequestAsync(
        Guid requestId,
        Actor actor,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> RejectAccessRequestAsync(
        Guid requestId,
        Actor actor,
        CancellationToken cancellationToken = default);

    Task<int> ExpireAccessRequestsAsync(CancellationToken cancellationToken = default);

    Task<SessionOperationResult> OpenSessionAsync(
        Guid stationId,
        Actor actor,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> RecordGameStartedAsync(
        Guid sessionId,
        Guid eventId,
        DateTimeOffset occurredAt,
        long? sequence,
        GamePayload payload,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> RecordGameStoppedAsync(
        Guid sessionId,
        Guid eventId,
        DateTimeOffset occurredAt,
        long? sequence,
        GamePayload payload,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> PauseAsync(
        Guid sessionId,
        Actor actor,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> ResumeAsync(
        Guid sessionId,
        Actor actor,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> EndSessionAsync(
        Guid sessionId,
        Actor actor,
        DateTimeOffset? occurredAt = null,
        CancellationToken cancellationToken = default);

    internal Task<SessionOperationResult> EndSessionFromAgentAsync(
        Guid sessionId,
        Guid stationId,
        Guid eventId,
        long sequence,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken = default);

    internal Task TryNotifySessionUpdatedAsync(
        Guid stationId,
        Guid sessionId,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> SettleBillAsync(
        Guid sessionId,
        bool paid,
        Actor actor,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> MarkPaidAsync(
        Guid sessionId,
        Actor actor,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> AdjustSessionAsync(
        Guid sessionId,
        SessionAdjustmentRequest request,
        Actor actor,
        CancellationToken cancellationToken = default);

    Task<SessionOperationResult> ResolveGapAsync(
        Guid sessionId,
        Guid gapEventId,
        bool billable,
        Actor actor,
        CancellationToken cancellationToken = default);

    Task<BillView?> GetBillAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task<SessionView?> GetOpenSessionAsync(Guid stationId, CancellationToken cancellationToken = default);
}

public sealed class SessionService : ISessionService
{
    private const int SqliteConstraintErrorCode = 19;

    private readonly UnderdomeDbContext _db;
    private readonly IStationStateService _stateService;
    private readonly ICommandService _commands;
    private readonly ISessionBilling _billing;
    private readonly ISettingsStore _settings;
    private readonly StationPresenceTracker _presence;
    private readonly IHubContext<AgentHub, IAgentClient> _hub;
    private readonly TimeProvider _time;
    private readonly ILogger<SessionService> _logger;
    private readonly IPanelNotifier _panelNotifier;

    public SessionService(
        UnderdomeDbContext db,
        IStationStateService stateService,
        ICommandService commands,
        ISessionBilling billing,
        ISettingsStore settings,
        StationPresenceTracker presence,
        IHubContext<AgentHub, IAgentClient> hub,
        TimeProvider time,
        ILogger<SessionService> logger,
        IPanelNotifier? panelNotifier = null)
    {
        _db = db;
        _stateService = stateService;
        _commands = commands;
        _billing = billing;
        _settings = settings;
        _presence = presence;
        _hub = hub;
        _time = time;
        _logger = logger;
        _panelNotifier = panelNotifier ?? NoOpPanelNotifier.Instance;
    }

    public async Task<SessionOperationResult> CreateAccessRequestAsync(
        Guid stationId,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken = default)
    {
        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        await using (tx)
        {
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var hasPending = await _db.AccessRequests.AsNoTracking()
                .AnyAsync(r => r.StationId == stationId && r.Status == AccessRequestStatus.Pending, cancellationToken)
                .ConfigureAwait(false);
            if (hasPending)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            var clientActor = Actor.Client(stationId);
            var transition = await _stateService
                .ApplyAsync(stationId, StationTrigger.AccessRequested, clientActor, "access:requested", cancellationToken)
                .ConfigureAwait(false);
            if (!transition.IsSuccess)
            {
                return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
            }

            // Par. 5.1 e par. 8: ExpiresAt usa l'ora del server, mai l'orologio dell'agente.
            var now = _time.GetUtcNow();
            var timeoutSeconds = await _settings
                .GetIntAsync(SettingKeys.AccessRequestTimeoutSeconds, cancellationToken)
                .ConfigureAwait(false);
            var expiresAt = now.AddSeconds(timeoutSeconds);

            var request = new AccessRequest
            {
                Id = Guid.CreateVersion7(now),
                StationId = stationId,
                RequestedAt = occurredAt,
                ExpiresAt = expiresAt,
                Status = AccessRequestStatus.Pending,
            };
            _db.AccessRequests.Add(request);

            AddAuditEntry(
                now,
                clientActor,
                AuditActions.AccessRequestCreated,
                "AccessRequest",
                request.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                    requestedAt = occurredAt,
                    expiresAt,
                });

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.AccessRequestCreated(_logger, station.Number, request.Id, expiresAt);
            if (ownsTransaction)
            {
                await _panelNotifier.NotifyAccessRequestCreatedAsync(
                    new AccessRequestView(
                        request.Id,
                        stationId,
                        station.Number,
                        station.DisplayName,
                        request.RequestedAt,
                        request.ExpiresAt,
                        request.Status,
                        request.HandledBy,
                        request.HandledAt,
                        request.SessionId),
                    cancellationToken).ConfigureAwait(false);
                await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
            }

            return SessionOperationResult.Ok(accessRequestId: request.Id);
        }
    }

    public async Task<SessionOperationResult> CancelAccessRequestAsync(
        Guid stationId,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken = default)
    {
        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        await using (tx)
        {
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var pending = await _db.AccessRequests
                .SingleOrDefaultAsync(r => r.StationId == stationId && r.Status == AccessRequestStatus.Pending, cancellationToken)
                .ConfigureAwait(false);
            if (pending is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            var clientActor = Actor.Client(stationId);
            var transition = await _stateService
                .ApplyAsync(stationId, StationTrigger.AccessCancelled, clientActor, "access:cancelled", cancellationToken)
                .ConfigureAwait(false);
            if (!transition.IsSuccess)
            {
                return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            pending.Status = AccessRequestStatus.Cancelled;
            pending.HandledBy = null;
            pending.HandledAt = occurredAt;

            AddAuditEntry(
                now,
                clientActor,
                AuditActions.AccessRequestCancelled,
                "AccessRequest",
                pending.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                    occurredAt,
                });

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.AccessRequestCancelled(_logger, station.Number, pending.Id);
            if (ownsTransaction)
            {
                await _panelNotifier.NotifyAccessRequestResolvedAsync(
                    new AccessRequestResolutionView(
                        pending.Id,
                        stationId,
                        station.Number,
                        AccessRequestStatus.Cancelled,
                        null,
                        pending.HandledAt,
                        null),
                    cancellationToken).ConfigureAwait(false);
                await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
            }

            return SessionOperationResult.Ok(accessRequestId: pending.Id);
        }
    }

    public async Task<SessionOperationResult> AcceptAccessRequestAsync(
        Guid requestId,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        int stationNumber;
        DateTimeOffset handledAt;
        Guid sessionId;
        Guid commandId;
        SessionView? postCommitView;

        await using (tx)
        {
            var request = await _db.AccessRequests
                .SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken)
                .ConfigureAwait(false);
            if (request is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (request.Status == AccessRequestStatus.Expired)
            {
                return await AbortAsync(tx, SessionOperationStatus.Expired, cancellationToken).ConfigureAwait(false);
            }

            if (request.Status != AccessRequestStatus.Pending)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            if (request.ExpiresAt <= now)
            {
                return await AbortAsync(tx, SessionOperationStatus.Expired, cancellationToken).ConfigureAwait(false);
            }

            stationId = request.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            // Q27: accettazione richiede la postazione Online.
            if (_presence.Get(stationId).Connectivity != ConnectivityState.Online)
            {
                return await AbortAsync(tx, SessionOperationStatus.StationOffline, cancellationToken).ConfigureAwait(false);
            }

            var rateCentsPerHour = await FindActiveRateCentsPerHourAsync(stationId, now, cancellationToken).ConfigureAwait(false);
            if (rateCentsPerHour is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NoRateConfigured, cancellationToken).ConfigureAwait(false);
            }

            var hasOpenSession = await _db.Sessions.AsNoTracking()
                .AnyAsync(s => s.StationId == stationId && s.Status == SessionStatus.Open, cancellationToken)
                .ConfigureAwait(false);
            if (hasOpenSession)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            var transition = await _stateService
                .ApplyAsync(stationId, StationTrigger.AccessAccepted, actor, "access:accepted", cancellationToken)
                .ConfigureAwait(false);
            if (!transition.IsSuccess)
            {
                return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
            }

            var minimumMinutes = await _settings
                .GetIntAsync(SettingKeys.BillingMinimumMinutes, cancellationToken)
                .ConfigureAwait(false);

            var session = CreateNewSession(
                stationId,
                now,
                SessionOpenedVia.AccessRequest,
                actor,
                rateCentsPerHour.Value,
                minimumMinutes);
            sessionId = session.Id;

            var openedEvent = CreateOpenedEvent(session, now, actor);
            _db.Sessions.Add(session);
            _db.SessionEvents.Add(openedEvent);

            request.Status = AccessRequestStatus.Accepted;
            request.HandledBy = actor.Id;
            request.HandledAt = now;
            request.SessionId = session.Id;
            stationNumber = station.Number;
            handledAt = now;

            var issued = await _commands
                .IssueAsync(
                    stationId,
                    CommandType.GrantAccess,
                    new GrantAccessPayload(request.Id, session.Id),
                    actor,
                    issuedBySessionService: true,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!issued.IsIssued || issued.CommandId is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            commandId = issued.CommandId.Value;

            AddAuditEntry(
                now,
                actor,
                AuditActions.AccessRequestAccepted,
                "AccessRequest",
                request.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                    sessionId = session.Id,
                    rateCentsPerHour = rateCentsPerHour.Value,
                    minimumMinutes,
                });

            var billingResult = SessionBilling.Calculate(session, [openedEvent], now);
            postCommitView = BuildSessionView(session, billingResult, isPaused: false, now);

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.AccessRequestAccepted(_logger, station.Number, request.Id, session.Id, rateCentsPerHour.Value, minimumMinutes);
        }

        if (ownsTransaction)
        {
            await _commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyAccessRequestResolvedAsync(
                new AccessRequestResolutionView(
                    requestId,
                    stationId,
                    stationNumber,
                    AccessRequestStatus.Accepted,
                    actor.Id,
                    handledAt,
                    sessionId),
                cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(accessRequestId: requestId, sessionId: sessionId, commandId: commandId);
    }

    public async Task<SessionOperationResult> RejectAccessRequestAsync(
        Guid requestId,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        int stationNumber;
        DateTimeOffset handledAt;
        Guid commandId;

        await using (tx)
        {
            var request = await _db.AccessRequests
                .SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken)
                .ConfigureAwait(false);
            if (request is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (request.Status == AccessRequestStatus.Expired)
            {
                return await AbortAsync(tx, SessionOperationStatus.Expired, cancellationToken).ConfigureAwait(false);
            }

            if (request.Status != AccessRequestStatus.Pending)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            stationId = request.StationId;
            var station = await FindStationSummaryAsync(request.StationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            stationNumber = station.Number;
            var transition = await _stateService
                .ApplyAsync(request.StationId, StationTrigger.AccessRejected, actor, "access:rejected", cancellationToken)
                .ConfigureAwait(false);
            if (!transition.IsSuccess)
            {
                return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            handledAt = now;
            request.Status = AccessRequestStatus.Rejected;
            request.HandledBy = actor.Id;
            request.HandledAt = now;

            var issued = await _commands
                .IssueAsync(
                    request.StationId,
                    CommandType.DenyAccess,
                    new DenyAccessPayload(request.Id, AccessDenialReason.Rejected),
                    actor,
                    issuedBySessionService: true,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!issued.IsIssued || issued.CommandId is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            commandId = issued.CommandId.Value;

            AddAuditEntry(
                now,
                actor,
                AuditActions.AccessRequestRejected,
                "AccessRequest",
                request.Id.ToString(),
                new
                {
                    stationId = request.StationId,
                    stationNumber = station.Number,
                });

            if (!await TryCommitAsync(tx, request.StationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.AccessRequestRejected(_logger, station.Number, request.Id);
        }

        if (ownsTransaction)
        {
            await _commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyAccessRequestResolvedAsync(
                new AccessRequestResolutionView(
                    requestId,
                    stationId,
                    stationNumber,
                    AccessRequestStatus.Rejected,
                    actor.Id,
                    handledAt,
                    null),
                cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(accessRequestId: requestId, commandId: commandId);
    }

    public async Task<int> ExpireAccessRequestsAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var dueIds = await _db.AccessRequests.AsNoTracking()
            .Where(r => r.Status == AccessRequestStatus.Pending && r.ExpiresAt <= now)
            .OrderBy(r => r.ExpiresAt)
            .ThenBy(r => r.Id)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (dueIds.Count == 0)
        {
            return 0;
        }

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        var expiredCount = 0;
        var commandsToDispatch = new List<Guid>(dueIds.Count);
        var expiredResolutions = new List<AccessRequestResolutionView>(dueIds.Count);

        foreach (var requestId in dueIds)
        {
            IDbContextTransaction? tx = ownsTransaction
                ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
                : null;

            await using (tx)
            {
                var request = await _db.AccessRequests
                    .SingleOrDefaultAsync(r => r.Id == requestId, cancellationToken)
                    .ConfigureAwait(false);
                var currentNow = _time.GetUtcNow();
                if (request is null || request.Status != AccessRequestStatus.Pending || request.ExpiresAt > currentNow)
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                var station = await FindStationSummaryAsync(request.StationId, cancellationToken).ConfigureAwait(false);
                if (station is null)
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                var transition = await _stateService
                    .ApplyAsync(request.StationId, StationTrigger.AccessExpired, Actor.System, "access:expired", cancellationToken)
                    .ConfigureAwait(false);
                if (!transition.IsSuccess && transition.Error == StationTransitionError.ConcurrencyConflict)
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                request.Status = AccessRequestStatus.Expired;
                request.HandledBy = null;
                request.HandledAt = currentNow;

                var issued = await _commands
                    .IssueAsync(
                        request.StationId,
                        CommandType.DenyAccess,
                        new DenyAccessPayload(request.Id, AccessDenialReason.Expired),
                        Actor.System,
                        issuedBySessionService: true,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (!issued.IsIssued || issued.CommandId is null)
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                AddAuditEntry(
                    currentNow,
                    Actor.System,
                    AuditActions.AccessRequestExpired,
                    "AccessRequest",
                    request.Id.ToString(),
                    new
                    {
                        stationId = request.StationId,
                        stationNumber = station.Number,
                        requestedAt = request.RequestedAt,
                        expiresAt = request.ExpiresAt,
                    });

                if (!await TryCommitAsync(tx, request.StationId, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                expiredCount++;
                commandsToDispatch.Add(issued.CommandId.Value);
                expiredResolutions.Add(new AccessRequestResolutionView(
                    request.Id,
                    request.StationId,
                    station.Number,
                    AccessRequestStatus.Expired,
                    null,
                    currentNow,
                    null));
            }
        }

        if (ownsTransaction)
        {
            foreach (var commandId in commandsToDispatch)
            {
                await _commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            }

            foreach (var resolution in expiredResolutions)
            {
                await _panelNotifier.NotifyAccessRequestResolvedAsync(resolution, cancellationToken).ConfigureAwait(false);
                await _panelNotifier.NotifyStationChangedAsync(resolution.StationId, cancellationToken).ConfigureAwait(false);
            }
        }

        if (expiredCount > 0)
        {
            SessionsLog.AccessRequestsExpired(_logger, expiredCount);
        }

        return expiredCount;
    }

    public async Task<SessionOperationResult> OpenSessionAsync(
        Guid stationId,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid sessionId;
        Guid commandId;
        SessionView? postCommitView;

        await using (tx)
        {
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            // Q27: apertura dal gestore richiede la postazione Online.
            if (_presence.Get(stationId).Connectivity != ConnectivityState.Online)
            {
                return await AbortAsync(tx, SessionOperationStatus.StationOffline, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            var rateCentsPerHour = await FindActiveRateCentsPerHourAsync(stationId, now, cancellationToken).ConfigureAwait(false);
            if (rateCentsPerHour is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NoRateConfigured, cancellationToken).ConfigureAwait(false);
            }

            var hasOpenSession = await _db.Sessions.AsNoTracking()
                .AnyAsync(s => s.StationId == stationId && s.Status == SessionStatus.Open, cancellationToken)
                .ConfigureAwait(false);
            if (hasOpenSession)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            var transition = await _stateService
                .ApplyAsync(stationId, StationTrigger.SessionOpened, actor, "session:opened", cancellationToken)
                .ConfigureAwait(false);
            if (!transition.IsSuccess)
            {
                return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
            }

            var minimumMinutes = await _settings
                .GetIntAsync(SettingKeys.BillingMinimumMinutes, cancellationToken)
                .ConfigureAwait(false);

            var session = CreateNewSession(
                stationId,
                now,
                SessionOpenedVia.Panel,
                actor,
                rateCentsPerHour.Value,
                minimumMinutes);
            sessionId = session.Id;

            var openedEvent = CreateOpenedEvent(session, now, actor);
            _db.Sessions.Add(session);
            _db.SessionEvents.Add(openedEvent);

            var issued = await _commands
                .IssueAsync(
                    stationId,
                    CommandType.OpenSession,
                    new SessionPayload(session.Id),
                    actor,
                    issuedBySessionService: true,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!issued.IsIssued || issued.CommandId is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            commandId = issued.CommandId.Value;

            AddAuditEntry(
                now,
                actor,
                AuditActions.SessionOpened,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                    openedVia = SessionOpenedVia.Panel.ToString(),
                    rateCentsPerHour = rateCentsPerHour.Value,
                    minimumMinutes,
                });

            var billingResult = SessionBilling.Calculate(session, [openedEvent], now);
            postCommitView = BuildSessionView(session, billingResult, isPaused: false, now);

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.SessionOpened(_logger, station.Number, session.Id, rateCentsPerHour.Value, minimumMinutes);
        }

        if (ownsTransaction)
        {
            await _commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(sessionId: sessionId, commandId: commandId);
    }

    public async Task<SessionOperationResult> RecordGameStartedAsync(
        Guid sessionId,
        Guid eventId,
        DateTimeOffset occurredAt,
        long? sequence,
        GamePayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (eventId == Guid.Empty)
        {
            return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
        }

        if (payload.SessionId != Guid.Empty && payload.SessionId != sessionId)
        {
            return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
        }

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        SessionView? postCommitView;

        await using (tx)
        {
            var session = await _db.Sessions.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (session.Status != SessionStatus.Open)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            stationId = session.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (await IsDuplicateEventAsync(eventId, stationId, station.EnrollmentEpoch, sequence, cancellationToken).ConfigureAwait(false))
            {
                if (tx is not null)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                }

                return SessionOperationResult.Ok(sessionId: session.Id);
            }

            // Piano 035, par. 5.1 (TR-03, Q29, Q74): solo una voce Game abilitata e assegnata fa partire il tempo;
            // le altre si salvano come GameStarted (statistiche), senza trigger di stato e senza rifiuto.
            var notBillableReason = await GameBillability
                .GetNotBillableReasonAsync(_db, stationId, payload.CatalogItemId, cancellationToken)
                .ConfigureAwait(false);
            var billable = notBillableReason is null;
            var hasFirstGame = !billable || await HasFirstGameEventAsync(session.Id, cancellationToken).ConfigureAwait(false);
            var agentActor = Actor.Agent(stationId);
            var eventType = hasFirstGame ? SessionEventType.GameStarted : SessionEventType.FirstGameStarted;

            if (!hasFirstGame)
            {
                var transition = await _stateService
                    .ApplyAsync(stationId, StationTrigger.FirstGameStarted, agentActor, "session:first-game", cancellationToken)
                    .ConfigureAwait(false);
                if (!transition.IsSuccess)
                {
                    return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
                }
            }

            var now = _time.GetUtcNow();
            var gameEvent = new EntitySessionEvent
            {
                Id = eventId,
                SessionId = session.Id,
                StationId = stationId,
                Type = eventType,
                OccurredAt = occurredAt,
                Source = SessionEventSource.Agent,
                EnrollmentEpoch = station.EnrollmentEpoch,
                AgentSequence = sequence,
                ActorId = stationId,
                PayloadJson = JsonDefaults.Serialize(new GameData(payload.CatalogItemId, payload.ProcessName)),
                RecordedAt = now,
            };
            _db.SessionEvents.Add(gameEvent);

            if (billable)
            {
                AddAuditEntry(
                    now,
                    agentActor,
                    hasFirstGame ? AuditActions.SessionGameStarted : AuditActions.SessionFirstGameStarted,
                    "Session",
                    session.Id.ToString(),
                    new
                    {
                        stationId,
                        eventId,
                        catalogItemId = payload.CatalogItemId,
                        processName = payload.ProcessName,
                        occurredAt,
                    });
            }
            else
            {
                AddAuditEntry(
                    now,
                    agentActor,
                    AuditActions.SessionGameStartedNotBillable,
                    "Session",
                    session.Id.ToString(),
                    new
                    {
                        stationId,
                        eventId,
                        catalogItemId = payload.CatalogItemId,
                        processName = payload.ProcessName,
                        occurredAt,
                        reason = notBillableReason,
                    });
            }

            var (billingResult, isPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
            postCommitView = BuildSessionView(session, billingResult, isPaused, now);

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            if (!hasFirstGame)
            {
                SessionsLog.SessionFirstGameStarted(_logger, session.Id, stationId, occurredAt);
            }
            else if (notBillableReason is not null)
            {
                SessionsLog.SessionGameStartedNotBillable(_logger, session.Id, stationId, payload.ProcessName, payload.CatalogItemId, notBillableReason);
            }
        }

        if (ownsTransaction)
        {
            await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(sessionId: sessionId);
    }

    public async Task<SessionOperationResult> RecordGameStoppedAsync(
        Guid sessionId,
        Guid eventId,
        DateTimeOffset occurredAt,
        long? sequence,
        GamePayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (eventId == Guid.Empty)
        {
            return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
        }

        if (payload.SessionId != Guid.Empty && payload.SessionId != sessionId)
        {
            return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
        }

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        SessionView? postCommitView;

        await using (tx)
        {
            var session = await _db.Sessions.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (session.Status != SessionStatus.Open)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            stationId = session.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (await IsDuplicateEventAsync(eventId, stationId, station.EnrollmentEpoch, sequence, cancellationToken).ConfigureAwait(false))
            {
                if (tx is not null)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                }

                return SessionOperationResult.Ok(sessionId: session.Id);
            }

            var now = _time.GetUtcNow();
            var agentActor = Actor.Agent(stationId);
            var stoppedEvent = new EntitySessionEvent
            {
                Id = eventId,
                SessionId = session.Id,
                StationId = stationId,
                Type = SessionEventType.GameStopped,
                OccurredAt = occurredAt,
                Source = SessionEventSource.Agent,
                EnrollmentEpoch = station.EnrollmentEpoch,
                AgentSequence = sequence,
                ActorId = stationId,
                PayloadJson = JsonDefaults.Serialize(new GameData(payload.CatalogItemId, payload.ProcessName)),
                RecordedAt = now,
            };
            _db.SessionEvents.Add(stoppedEvent);

            AddAuditEntry(
                now,
                agentActor,
                AuditActions.SessionGameStopped,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId,
                    eventId,
                    catalogItemId = payload.CatalogItemId,
                    processName = payload.ProcessName,
                    occurredAt,
                });

            var (billingResult, isPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
            postCommitView = BuildSessionView(session, billingResult, isPaused, now);

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }
        }

        if (ownsTransaction)
        {
            await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(sessionId: sessionId);
    }

    public async Task<SessionOperationResult> PauseAsync(
        Guid sessionId,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        Guid commandId;
        SessionView? postCommitView;

        await using (tx)
        {
            var session = await _db.Sessions.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (session.Status != SessionStatus.Open)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            stationId = session.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var transition = await _stateService
                .ApplyAsync(stationId, StationTrigger.Paused, actor, "session:paused", cancellationToken)
                .ConfigureAwait(false);
            if (!transition.IsSuccess)
            {
                return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
            }

            var (_, alreadyPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
            if (alreadyPaused)
            {
                return await AbortAsync(tx, SessionOperationStatus.AlreadyPaused, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            _db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(now),
                SessionId = session.Id,
                StationId = stationId,
                Type = SessionEventType.Paused,
                OccurredAt = now,
                Source = SessionEventSource.Server,
                AgentSequence = null,
                ActorId = actor.Id,
                PayloadJson = null,
                RecordedAt = now,
            });

            var issued = await _commands
                .IssueAsync(
                    stationId,
                    CommandType.PauseSession,
                    new SessionPayload(session.Id),
                    actor,
                    issuedBySessionService: true,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!issued.IsIssued || issued.CommandId is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            commandId = issued.CommandId.Value;

            AddAuditEntry(
                now,
                actor,
                AuditActions.SessionPaused,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                });

            var (billingResult, isPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
            postCommitView = BuildSessionView(session, billingResult, isPaused, now);

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.SessionPaused(_logger, session.Id, station.Number);
        }

        if (ownsTransaction)
        {
            await _commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(sessionId: sessionId, commandId: commandId);
    }

    public async Task<SessionOperationResult> ResumeAsync(
        Guid sessionId,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        Guid commandId;
        SessionView? postCommitView;

        await using (tx)
        {
            var session = await _db.Sessions.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (session.Status != SessionStatus.Open)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            stationId = session.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var transition = await _stateService
                .ApplyAsync(stationId, StationTrigger.Resumed, actor, "session:resumed", cancellationToken)
                .ConfigureAwait(false);
            if (!transition.IsSuccess)
            {
                return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
            }

            var (_, currentlyPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
            if (!currentlyPaused)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotPaused, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            _db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(now),
                SessionId = session.Id,
                StationId = stationId,
                Type = SessionEventType.Resumed,
                OccurredAt = now,
                Source = SessionEventSource.Server,
                AgentSequence = null,
                ActorId = actor.Id,
                PayloadJson = null,
                RecordedAt = now,
            });

            var issued = await _commands
                .IssueAsync(
                    stationId,
                    CommandType.ResumeSession,
                    new SessionPayload(session.Id),
                    actor,
                    issuedBySessionService: true,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!issued.IsIssued || issued.CommandId is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            commandId = issued.CommandId.Value;

            AddAuditEntry(
                now,
                actor,
                AuditActions.SessionResumed,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                });

            var (billingResult, isPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
            postCommitView = BuildSessionView(session, billingResult, isPaused, now);

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.SessionResumed(_logger, session.Id, station.Number);
        }

        if (ownsTransaction)
        {
            await _commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(sessionId: sessionId, commandId: commandId);
    }

    public Task<SessionOperationResult> EndSessionAsync(
        Guid sessionId,
        Actor actor,
        DateTimeOffset? occurredAt = null,
        CancellationToken cancellationToken = default)
        => EndSessionInternalAsync(sessionId, actor, occurredAt, closeRequestedEventId: null, agentSequence: null, cancellationToken);

    Task<SessionOperationResult> ISessionService.EndSessionFromAgentAsync(
        Guid sessionId,
        Guid stationId,
        Guid eventId,
        long sequence,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
        => EndSessionInternalAsync(sessionId, Actor.Client(stationId), occurredAt, eventId, sequence, cancellationToken);

    private async Task<SessionOperationResult> EndSessionInternalAsync(
        Guid sessionId,
        Actor actor,
        DateTimeOffset? occurredAt,
        Guid? closeRequestedEventId,
        long? agentSequence,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        Guid commandId;
        BillView billView;
        SessionView? postCommitView;

        await using (tx)
        {
            var session = await _db.Sessions
                .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (session.Status != SessionStatus.Open)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            stationId = session.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var transition = await _stateService
                .ApplyAsync(stationId, StationTrigger.SessionEnded, actor, "session:ended", cancellationToken)
                .ConfigureAwait(false);
            if (!transition.IsSuccess)
            {
                return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            var closedAt = occurredAt ?? now;

            if (actor.Type == ActorType.Client)
            {
                _db.SessionEvents.Add(new EntitySessionEvent
                {
                    Id = closeRequestedEventId ?? Guid.CreateVersion7(closedAt),
                    SessionId = session.Id,
                    StationId = stationId,
                    Type = SessionEventType.CloseRequested,
                    OccurredAt = closedAt,
                    Source = SessionEventSource.Agent,
                    EnrollmentEpoch = station.EnrollmentEpoch,
                    AgentSequence = agentSequence,
                    ActorId = actor.Id,
                    PayloadJson = null,
                    RecordedAt = now,
                });
            }

            _db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(now),
                SessionId = session.Id,
                StationId = stationId,
                Type = SessionEventType.Closed,
                OccurredAt = closedAt,
                Source = SessionEventSource.Server,
                AgentSequence = null,
                ActorId = actor.Id,
                PayloadJson = null,
                RecordedAt = now,
            });

            var billingResult = await _billing.CalculateAsync(session, cancellationToken).ConfigureAwait(false);

            session.Status = SessionStatus.Closed;
            session.ClosedAt = closedAt;
            session.AmountCents = billingResult.AmountCents;

            var issued = await _commands
                .IssueAsync(
                    stationId,
                    CommandType.EndSession,
                    new SessionPayload(session.Id),
                    actor,
                    issuedBySessionService: true,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!issued.IsIssued || issued.CommandId is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            commandId = issued.CommandId.Value;

            AddAuditEntry(
                now,
                actor,
                AuditActions.SessionEnded,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                    closedAt,
                    amountCents = billingResult.AmountCents,
                    effectiveSeconds = billingResult.EffectiveSeconds,
                    billedSeconds = billingResult.BilledSeconds,
                    minimumApplied = billingResult.MinimumApplied,
                });

            billView = SessionBilling.ToBillView(session, station.Number, billingResult);
            postCommitView = BuildSessionView(session, billingResult, isPaused: false, now);

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.SessionEnded(
                _logger,
                session.Id,
                station.Number,
                closedAt,
                billingResult.AmountCents,
                billingResult.EffectiveSeconds,
                billingResult.BilledSeconds);
        }

        if (ownsTransaction)
        {
            await _commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifySessionClosedAsync(billView, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(sessionId: sessionId, commandId: commandId, bill: billView);
    }

    public async Task<SessionOperationResult> SettleBillAsync(
        Guid sessionId,
        bool paid,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        Guid commandId;
        BillView billView;
        SessionView? postCommitView;

        await using (tx)
        {
            var session = await _db.Sessions
                .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (session.Status != SessionStatus.Closed)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            stationId = session.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var latestSessionId = await _db.Sessions.AsNoTracking()
                .Where(s => s.StationId == stationId)
                .OrderByDescending(s => s.OpenedAt)
                .ThenByDescending(s => s.Id)
                .Select(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (latestSessionId != session.Id)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            var transition = await _stateService
                .ApplyAsync(stationId, StationTrigger.BillSettled, actor, "bill:settled", cancellationToken)
                .ConfigureAwait(false);
            if (!transition.IsSuccess)
            {
                return await HandleTransitionFailureAsync(tx, transition, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            if (paid)
            {
                session.PaymentStatus = PaymentStatus.Paid;
                session.PaidAt = now;
                session.PaidBy = actor.Id;
            }

            // Q28 / D-27: il conto chiuso (pagato o da pagare) emette BeginCleanup verso l'agente.
            var issued = await _commands
                .IssueAsync(
                    stationId,
                    CommandType.BeginCleanup,
                    new SessionPayload(session.Id),
                    actor,
                    issuedBySessionService: true,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!issued.IsIssued || issued.CommandId is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            commandId = issued.CommandId.Value;

            AddAuditEntry(
                now,
                actor,
                AuditActions.BillSettled,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                    paid,
                    paymentStatus = session.PaymentStatus.ToString(),
                    amountCents = session.AmountCents,
                });

            var billingResult = await _billing.CalculateAsync(session, cancellationToken).ConfigureAwait(false);
            billView = SessionBilling.ToBillView(session, station.Number, billingResult);
            postCommitView = BuildSessionView(session, billingResult, isPaused: false, now);

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.BillSettled(_logger, session.Id, station.Number, session.PaymentStatus);
        }

        if (ownsTransaction)
        {
            await _commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(sessionId: sessionId, commandId: commandId, bill: billView);
    }

    public async Task<SessionOperationResult> MarkPaidAsync(
        Guid sessionId,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Type != ActorType.Operator)
        {
            return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
        }

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        BillView billView;
        SessionView? postCommitView = null;

        await using (tx)
        {
            var session = await _db.Sessions
                .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            if (session.Status != SessionStatus.Closed || session.PaymentStatus != PaymentStatus.Unpaid)
            {
                return await AbortAsync(tx, SessionOperationStatus.InvalidState, cancellationToken).ConfigureAwait(false);
            }

            stationId = session.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            session.PaymentStatus = PaymentStatus.Paid;
            session.PaidAt = now;
            session.PaidBy = actor.Id;

            AddAuditEntry(
                now,
                actor,
                AuditActions.SessionMarkedPaid,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                    amountCents = session.AmountCents,
                });

            var billingResult = await _billing.CalculateAsync(session, cancellationToken).ConfigureAwait(false);
            billView = SessionBilling.ToBillView(session, station.Number, billingResult);

            // Non invia una sessione vecchia se la postazione ne ha gia' aperta una piu' recente.
            var latestSessionId = await _db.Sessions.AsNoTracking()
                .Where(s => s.StationId == stationId)
                .OrderByDescending(s => s.OpenedAt)
                .ThenByDescending(s => s.Id)
                .Select(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (latestSessionId == session.Id)
            {
                postCommitView = BuildSessionView(session, billingResult, isPaused: false, now);
            }

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.SessionMarkedPaid(_logger, session.Id, station.Number);
        }

        if (ownsTransaction && postCommitView is not null)
        {
            await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
        }

        if (ownsTransaction)
        {
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(sessionId: sessionId, bill: billView);
    }

    public async Task<SessionOperationResult> AdjustSessionAsync(
        Guid sessionId,
        SessionAdjustmentRequest request,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Type != ActorType.Operator)
        {
            return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
        }

        const long maxOverrideCents = 100_000_000L;
        var trimmedReason = request.Reason?.Trim() ?? string.Empty;
        if (trimmedReason.Length is < 3 or > 300)
        {
            return SessionOperationResult.Fail(
                SessionOperationStatus.ValidationError,
                "Il motivo della rettifica e' obbligatorio e deve essere lungo tra 3 e 300 caratteri.");
        }

        if (trimmedReason.Any(char.IsControl))
        {
            return SessionOperationResult.Fail(
                SessionOperationStatus.ValidationError,
                "Il motivo della rettifica non puo' contenere caratteri di controllo.");
        }

        if (request.ClearAmountOverride && request.AmountOverrideCents.HasValue)
        {
            return SessionOperationResult.Fail(
                SessionOperationStatus.ValidationError,
                "Non e' possibile specificare contemporaneamente un importo forzato e la rimozione dell'override.");
        }

        if (!request.NewStart.HasValue
            && !request.NewEnd.HasValue
            && !request.AmountOverrideCents.HasValue
            && !request.ClearAmountOverride)
        {
            return SessionOperationResult.Fail(
                SessionOperationStatus.ValidationError,
                "Specificare almeno un campo da rettificare (newStart, newEnd, amountOverrideCents o clearAmountOverride).");
        }

        if (request.AmountOverrideCents is { } overrideCents && (overrideCents < 0 || overrideCents > maxOverrideCents))
        {
            return SessionOperationResult.Fail(
                SessionOperationStatus.ValidationError,
                "L'importo rettificato deve essere compreso tra 0 e 100000000 centesimi.");
        }

        var normalizedStart = request.NewStart?.ToUniversalTime();
        var normalizedEnd = request.NewEnd?.ToUniversalTime();
        if (normalizedStart.HasValue && normalizedEnd.HasValue && normalizedEnd.Value < normalizedStart.Value)
        {
            return SessionOperationResult.Fail(
                SessionOperationStatus.ValidationError,
                "L'orario di fine rettificato non puo' precedere l'orario di inizio.");
        }

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        BillView billView;
        SessionView? postCommitView = null;
        var notifyStation = false;

        await using (tx)
        {
            var session = await _db.Sessions
                .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            stationId = session.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var before = await _billing.CalculateAsync(session, cancellationToken).ConfigureAwait(false);
            var now = _time.GetUtcNow();
            var effectiveOverride = request.ClearAmountOverride ? (long?)null : request.AmountOverrideCents;

            // PN-09: append-only, mai modificare o cancellare eventi esistenti.
            _db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(now),
                SessionId = session.Id,
                StationId = stationId,
                Type = SessionEventType.Adjusted,
                OccurredAt = now,
                Source = SessionEventSource.Server,
                AgentSequence = null,
                ActorId = actor.Id,
                PayloadJson = JsonDefaults.Serialize(new AdjustedData(
                    trimmedReason,
                    normalizedStart,
                    normalizedEnd,
                    effectiveOverride)),
                RecordedAt = now,
            });

            var (after, isPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
            if (session.Status == SessionStatus.Closed)
            {
                session.AmountCents = after.AmountCents;
            }

            AddAuditEntry(
                now,
                actor,
                AuditActions.SessionAdjusted,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                    operatorId = actor.Id,
                    reason = trimmedReason,
                    oldAmountCents = before.AmountCents,
                    newAmountCents = after.AmountCents,
                    oldTimeStartedAt = before.TimeStartedAt,
                    newTimeStartedAt = after.TimeStartedAt,
                    oldEndedAt = before.EndedAt,
                    newEndedAt = after.EndedAt,
                    oldIsOverridden = before.IsOverridden,
                    newIsOverridden = after.IsOverridden,
                    newStart = normalizedStart,
                    newEnd = normalizedEnd,
                    amountOverrideCents = effectiveOverride,
                    clearAmountOverride = request.ClearAmountOverride,
                });

            billView = SessionBilling.ToBillView(session, station.Number, after);

            var latestSessionId = await _db.Sessions.AsNoTracking()
                .Where(s => s.StationId == stationId)
                .OrderByDescending(s => s.OpenedAt)
                .ThenByDescending(s => s.Id)
                .Select(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (session.Status == SessionStatus.Open || latestSessionId == session.Id)
            {
                postCommitView = BuildSessionView(session, after, isPaused, now);
                notifyStation = true;
            }

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.SessionAdjusted(_logger, session.Id, station.Number, before.AmountCents, after.AmountCents);
        }

        if (ownsTransaction)
        {
            if (postCommitView is not null)
            {
                await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            }

            if (notifyStation)
            {
                await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
            }
        }

        return SessionOperationResult.Ok(sessionId: sessionId, bill: billView);
    }

    public async Task<SessionOperationResult> ResolveGapAsync(
        Guid sessionId,
        Guid gapEventId,
        bool billable,
        Actor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Type != ActorType.Operator)
        {
            return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
        }

        if (gapEventId == Guid.Empty)
        {
            return SessionOperationResult.Fail(SessionOperationStatus.NotFound);
        }

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        IDbContextTransaction? tx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

        Guid stationId;
        BillView billView;
        SessionView? postCommitView = null;
        var acknowledgedAlerts = new List<(Guid AlertId, Guid AcknowledgedBy, DateTimeOffset AcknowledgedAt)>();

        await using (tx)
        {
            var session = await _db.Sessions
                .SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            stationId = session.StationId;
            var station = await FindStationSummaryAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (station is null)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var gapExists = await _db.SessionEvents.AsNoTracking()
                .AnyAsync(
                    e => e.Id == gapEventId && e.SessionId == sessionId && e.Type == SessionEventType.GapDetected,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!gapExists)
            {
                return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();

            // TR-06: decisione append-only sul buco.
            _db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(now),
                SessionId = session.Id,
                StationId = stationId,
                Type = SessionEventType.GapResolved,
                OccurredAt = now,
                Source = SessionEventSource.Server,
                AgentSequence = null,
                ActorId = actor.Id,
                PayloadJson = JsonDefaults.Serialize(new GapResolvedData(gapEventId, billable)),
                RecordedAt = now,
            });

            var (billingResult, isPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
            if (session.Status == SessionStatus.Closed)
            {
                session.AmountCents = billingResult.AmountCents;
            }

            if (billingResult.UnresolvedGaps == 0 && actor.Id is { } operatorId)
            {
                var openGapAlerts = await _db.Alerts
                    .Where(a => a.SessionId == session.Id
                        && a.Type == AlertType.SessionGap
                        && a.AcknowledgedAt == null)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                foreach (var alert in openGapAlerts)
                {
                    alert.AcknowledgedBy = operatorId;
                    alert.AcknowledgedAt = now;
                    acknowledgedAlerts.Add((alert.Id, operatorId, now));
                }
            }

            AddAuditEntry(
                now,
                actor,
                AuditActions.SessionGapResolved,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId,
                    stationNumber = station.Number,
                    gapEventId,
                    billable,
                    amountCents = billingResult.AmountCents,
                    unresolvedGaps = billingResult.UnresolvedGaps,
                    acknowledgedAlertIds = acknowledgedAlerts.Select(a => a.AlertId).ToArray(),
                });

            billView = SessionBilling.ToBillView(session, station.Number, billingResult);

            var latestSessionId = await _db.Sessions.AsNoTracking()
                .Where(s => s.StationId == stationId)
                .OrderByDescending(s => s.OpenedAt)
                .ThenByDescending(s => s.Id)
                .Select(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (session.Status == SessionStatus.Open || latestSessionId == session.Id)
            {
                postCommitView = BuildSessionView(session, billingResult, isPaused, now);
            }

            if (!await TryCommitAsync(tx, stationId, cancellationToken).ConfigureAwait(false))
            {
                return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
            }

            SessionsLog.SessionGapResolved(_logger, session.Id, station.Number, gapEventId, billable, billingResult.UnresolvedGaps);
        }

        if (ownsTransaction)
        {
            if (postCommitView is not null)
            {
                await TrySendSessionUpdatedAsync(stationId, postCommitView, cancellationToken).ConfigureAwait(false);
            }

            foreach (var ack in acknowledgedAlerts)
            {
                await _panelNotifier.NotifyAlertAcknowledgedAsync(ack.AlertId, ack.AcknowledgedBy, ack.AcknowledgedAt, cancellationToken)
                    .ConfigureAwait(false);
            }

            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Ok(sessionId: sessionId, bill: billView);
    }

    public Task<BillView?> GetBillAsync(Guid sessionId, CancellationToken cancellationToken = default)
        => _billing.GetBillAsync(sessionId, cancellationToken);

    public async Task<SessionView?> GetOpenSessionAsync(Guid stationId, CancellationToken cancellationToken = default)
    {
        var session = await _db.Sessions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.StationId == stationId && s.Status == SessionStatus.Open, cancellationToken)
            .ConfigureAwait(false);
        if (session is null)
        {
            return null;
        }

        var (billingResult, isPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
        return BuildSessionView(session, billingResult, isPaused, _time.GetUtcNow());
    }

    async Task ISessionService.TryNotifySessionUpdatedAsync(
        Guid stationId,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        if (_presence.Get(stationId).Connectivity != ConnectivityState.Online)
        {
            return;
        }

        var session = await _db.Sessions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == sessionId && s.StationId == stationId, cancellationToken)
            .ConfigureAwait(false);
        if (session is null)
        {
            return;
        }

        if (session.Status == SessionStatus.Closed)
        {
            var latestSessionId = await _db.Sessions.AsNoTracking()
                .Where(s => s.StationId == stationId)
                .OrderByDescending(s => s.OpenedAt)
                .ThenByDescending(s => s.Id)
                .Select(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (latestSessionId != session.Id)
            {
                return;
            }
        }

        var now = _time.GetUtcNow();
        var (billingResult, isPaused) = await _billing.CalculateWithStateAsync(session, cancellationToken).ConfigureAwait(false);
        var view = BuildSessionView(session, billingResult, isPaused, now);
        await TrySendSessionUpdatedAsync(stationId, view, cancellationToken).ConfigureAwait(false);
    }

    private sealed record StationSummary(Guid Id, int Number, string DisplayName, int EnrollmentEpoch);

    private Task<StationSummary?> FindStationSummaryAsync(Guid stationId, CancellationToken cancellationToken) =>
        _db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => new StationSummary(s.Id, s.Number, s.DisplayName, s.EnrollmentEpoch))
            .SingleOrDefaultAsync(cancellationToken);

    private Task<long?> FindActiveRateCentsPerHourAsync(
        Guid stationId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        _db.StationRates.AsNoTracking()
            .Where(r => r.StationId == stationId && r.EffectiveFrom <= now)
            .OrderByDescending(r => r.EffectiveFrom)
            .ThenByDescending(r => r.Id)
            .Select(r => (long?)r.CentsPerHour)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<bool> IsDuplicateEventAsync(
        Guid eventId,
        Guid stationId,
        int enrollmentEpoch,
        long? sequence,
        CancellationToken cancellationToken)
    {
        var inLocal = _db.ChangeTracker.Entries<EntitySessionEvent>().Any(e =>
            e.State == EntityState.Added
            && (e.Entity.Id == eventId
                || (sequence.HasValue
                    && e.Entity.StationId == stationId
                    && e.Entity.EnrollmentEpoch == enrollmentEpoch
                    && e.Entity.AgentSequence == sequence.Value)));
        if (inLocal)
        {
            return true;
        }

        return await _db.SessionEvents.AsNoTracking()
            .AnyAsync(
                e => e.Id == eventId
                    || (sequence.HasValue
                        && e.StationId == stationId
                        && e.EnrollmentEpoch == enrollmentEpoch
                        && e.AgentSequence == sequence.Value),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<bool> HasFirstGameEventAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var inLocal = _db.ChangeTracker.Entries<EntitySessionEvent>().Any(e =>
            e.State == EntityState.Added
            && e.Entity.SessionId == sessionId
            && e.Entity.Type == SessionEventType.FirstGameStarted);
        if (inLocal)
        {
            return true;
        }

        return await _db.SessionEvents.AsNoTracking()
            .AnyAsync(e => e.SessionId == sessionId && e.Type == SessionEventType.FirstGameStarted, cancellationToken)
            .ConfigureAwait(false);
    }

    private static Session CreateNewSession(
        Guid stationId,
        DateTimeOffset now,
        SessionOpenedVia openedVia,
        Actor actor,
        long rateCentsPerHour,
        int minimumMinutes) =>
        new()
        {
            Id = Guid.CreateVersion7(now),
            StationId = stationId,
            OpenedAt = now,
            OpenedVia = openedVia,
            OpenedBy = actor.Id,
            RateCentsPerHourSnapshot = rateCentsPerHour,
            MinimumMinutesSnapshot = minimumMinutes,
            Status = SessionStatus.Open,
            PaymentStatus = PaymentStatus.Unpaid,
        };

    private static EntitySessionEvent CreateOpenedEvent(Session session, DateTimeOffset now, Actor actor) =>
        new()
        {
            Id = Guid.CreateVersion7(now),
            SessionId = session.Id,
            StationId = session.StationId,
            Type = SessionEventType.Opened,
            OccurredAt = now,
            Source = SessionEventSource.Server,
            AgentSequence = null,
            ActorId = actor.Id,
            PayloadJson = null,
            RecordedAt = now,
        };

    private void AddAuditEntry(
        DateTimeOffset now,
        Actor actor,
        string action,
        string targetType,
        string targetId,
        object details)
    {
        _db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.CreateVersion7(now),
            OccurredAt = now,
            ActorType = actor.Type,
            ActorId = actor.Id,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            DetailsJson = JsonDefaults.Serialize(details),
        });
    }

    private static SessionView BuildSessionView(
        Session session,
        BillingResult billing,
        bool isPaused,
        DateTimeOffset serverTime) =>
        new(
            SessionId: session.Id,
            Status: session.Status == SessionStatus.Open ? SessionStatusView.Open : SessionStatusView.Closed,
            OpenedAt: session.OpenedAt,
            TimeStartedAt: billing.TimeStartedAt,
            IsPaused: isPaused,
            EffectiveSeconds: billing.EffectiveSeconds,
            AmountCents: billing.AmountCents,
            PaymentStatus: session.PaymentStatus == PaymentStatus.Paid ? PaymentStatusView.Paid : PaymentStatusView.Unpaid,
            ServerTime: serverTime,
            RateCentsPerHourSnapshot: session.RateCentsPerHourSnapshot,
            MinimumMinutesSnapshot: session.MinimumMinutesSnapshot);

    private static async Task<SessionOperationResult> AbortAsync(
        IDbContextTransaction? tx,
        SessionOperationStatus status,
        CancellationToken cancellationToken)
    {
        if (tx is not null)
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }

        return SessionOperationResult.Fail(status);
    }

    private async Task<SessionOperationResult> HandleTransitionFailureAsync(
        IDbContextTransaction? tx,
        StationTransitionResult transition,
        CancellationToken cancellationToken)
    {
        if (transition.Error == StationTransitionError.StationNotFound)
        {
            return await AbortAsync(tx, SessionOperationStatus.NotFound, cancellationToken).ConfigureAwait(false);
        }

        // StationStateService ha accodato l'AuditEntry StateTransitionRejected: lo salviamo se la transazione e' nostra.
        if (tx is not null)
        {
            if (transition.Error is StationTransitionError.NotAllowed or StationTransitionError.SourceNotAllowed)
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return SessionOperationResult.Fail(SessionOperationStatus.InvalidState);
    }

    private async Task<bool> TryCommitAsync(
        IDbContextTransaction? tx,
        Guid stationId,
        CancellationToken cancellationToken)
    {
        if (tx is null)
        {
            return true;
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateConcurrencyException ex)
        {
            SessionsLog.SessionConcurrencyConflict(_logger, stationId, ex);
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: SqliteConstraintErrorCode })
        {
            SessionsLog.SessionConcurrencyConflict(_logger, stationId, ex);
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }
    }

    private async Task TrySendSessionUpdatedAsync(
        Guid stationId,
        SessionView view,
        CancellationToken cancellationToken)
    {
        if (_presence.Get(stationId).Connectivity != ConnectivityState.Online)
        {
            return;
        }

        try
        {
            await _hub.Clients.Group("station:" + stationId).SessionUpdated(view).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Errore di trasporto: la modifica sul database e' gia' committata.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            SessionsLog.SessionNotificationFailed(_logger, stationId, view.SessionId, ex);
        }
    }
}
