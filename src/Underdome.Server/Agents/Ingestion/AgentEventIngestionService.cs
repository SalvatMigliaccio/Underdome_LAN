using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Sessions;
using Underdome.Domain.Stations;
using Underdome.Server.Commands;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using EntitySessionEvent = Underdome.Server.Persistence.Entities.SessionEvent;

namespace Underdome.Server.Agents.Ingestion;

/// <summary>
/// Ricezione ordinata e idempotente dei lotti di eventi dell'agente (<c>ReportEvents</c>, piano 013 par. 5.1–5.2).
/// Applica ogni evento in una transazione dedicata che avanza <c>Stations.LastAgentSequence</c>.
/// </summary>
// Req: TR-04, NF-04, AG-02, AG-04, CV-01, CV-02, SC-10, TR-06, SC-13
public interface IAgentEventIngestionService
{
    Task<EventAck> IngestBatchAsync(
        Guid stationId,
        EventBatch batch,
        CancellationToken cancellationToken = default);
}

public sealed class AgentEventIngestionService : IAgentEventIngestionService
{
    private const int MaxProcessNameLength = 260;
    private const int MaxEventAttempts = 2;
    private const int SqliteConstraintErrorCode = 19;

    private readonly UnderdomeDbContext _db;
    private readonly IStationStateService _stateService;
    private readonly ISessionService _sessions;
    private readonly ISessionBilling _billing;
    private readonly ICommandService _commands;
    private readonly IAgentConnectionRegistry _connections;
    private readonly AgentOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AgentEventIngestionService> _logger;
    private readonly IPanelNotifier _panelNotifier;

    public AgentEventIngestionService(
        UnderdomeDbContext db,
        IStationStateService stateService,
        ISessionService sessions,
        ISessionBilling billing,
        ICommandService commands,
        IAgentConnectionRegistry connections,
        IOptions<AgentOptions> options,
        TimeProvider time,
        ILogger<AgentEventIngestionService> logger,
        IPanelNotifier? panelNotifier = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _db = db;
        _stateService = stateService;
        _sessions = sessions;
        _billing = billing;
        _commands = commands;
        _connections = connections;
        _options = options.Value;
        _time = time;
        _logger = logger;
        _panelNotifier = panelNotifier ?? NoOpPanelNotifier.Instance;
    }

    public async Task<EventAck> IngestBatchAsync(
        Guid stationId,
        EventBatch batch,
        CancellationToken cancellationToken = default)
    {
        if (batch is null || batch.Events is null)
        {
            throw new HubException(AgentProtocol.Errors.Malformed);
        }

        var stationInfo = await _db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => new { s.Number, s.LastAgentSequence })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false)
            ?? throw new HubException(AgentProtocol.Errors.Malformed);

        if (batch.Events.Count > _options.MaxEventsPerBatch)
        {
            AgentsLog.EventBatchTooLarge(_logger, stationInfo.Number, batch.Events.Count, _options.MaxEventsPerBatch);
            throw new HubException(AgentProtocol.Errors.BatchTooLarge);
        }

        foreach (var item in batch.Events)
        {
            if (item is null)
            {
                throw new HubException(AgentProtocol.Errors.Malformed);
            }
        }

        var lastSequence = stationInfo.LastAgentSequence;
        if (batch.Events.Count == 0)
        {
            return new EventAck(lastSequence, []);
        }

        var ordered = batch.Events.OrderBy(e => e.Sequence).ToList();
        var rejected = new List<RejectedEvent>();
        var clockSkewAlertRaised = false;

        foreach (var ev in ordered)
        {
            if (ev.Sequence <= 0)
            {
                rejected.Add(new RejectedEvent(ev.EventId, ev.Sequence, EventRejectionReason.Malformed));
                AgentsLog.EventRejected(_logger, stationInfo.Number, ev.EventId, ev.Sequence, ev.Type, EventRejectionReason.Malformed);
                continue;
            }

            var expected = lastSequence + 1;
            if (ev.Sequence < expected)
            {
                // Duplicato gia' confermato (o sequenza ripetuta nel lotto): non si riapplica e non va in Rejected.
                continue;
            }

            if (ev.Sequence > expected)
            {
                // Buco nella numerazione: ci si ferma prima del buco; l'agente rimandera' il resto.
                AgentsLog.EventSequenceGap(_logger, stationInfo.Number, ev.Sequence, expected);
                break;
            }

            var outcome = await ProcessSingleEventAsync(
                stationId,
                stationInfo.Number,
                ev,
                clockSkewAlertRaised,
                cancellationToken).ConfigureAwait(false);

            if (outcome.StopBatch)
            {
                break;
            }

            lastSequence = outcome.LastSequence;
            if (outcome.ClockSkewAlertRaised)
            {
                clockSkewAlertRaised = true;
            }

            if (outcome.Rejection is { } reason)
            {
                rejected.Add(new RejectedEvent(ev.EventId, ev.Sequence, reason));
                AgentsLog.EventRejected(_logger, stationInfo.Number, ev.EventId, ev.Sequence, ev.Type, reason);
            }

            // Comandi e notifiche SessionUpdated / pannello si inviano solo dopo il commit della transazione dell'evento.
            if (outcome.CommandIdToDispatch is { } commandId)
            {
                await _commands.TryDispatchAsync(commandId, cancellationToken).ConfigureAwait(false);
            }

            if (outcome.SessionIdToNotify is { } sessionIdToNotify)
            {
                await _sessions.TryNotifySessionUpdatedAsync(stationId, sessionIdToNotify, cancellationToken).ConfigureAwait(false);
            }

            if (outcome.CreatedAccessRequest is { } createdReq)
            {
                await _panelNotifier.NotifyAccessRequestCreatedAsync(createdReq, cancellationToken).ConfigureAwait(false);
            }

            if (outcome.ResolvedAccessRequest is { } resolvedReq)
            {
                await _panelNotifier.NotifyAccessRequestResolvedAsync(resolvedReq, cancellationToken).ConfigureAwait(false);
            }

            if (outcome.ClosedSessionBill is { } closedBill)
            {
                await _panelNotifier.NotifySessionClosedAsync(closedBill, cancellationToken).ConfigureAwait(false);
            }

            if (outcome.RaisedAlerts is { Count: > 0 } raisedAlerts)
            {
                foreach (var alertView in raisedAlerts)
                {
                    await _panelNotifier.NotifyAlertRaisedAsync(alertView, cancellationToken).ConfigureAwait(false);
                }
            }

            if (outcome.CommandStatusToNotify is { } commandStatus)
            {
                await _panelNotifier.NotifyCommandStatusChangedAsync(commandStatus, cancellationToken).ConfigureAwait(false);
            }

            if (outcome.NotifyStationChanged)
            {
                await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
            }
        }

        return new EventAck(lastSequence, rejected);
    }

    private async Task<SingleEventOutcome> ProcessSingleEventAsync(
        Guid stationId,
        int stationNumber,
        AgentEvent ev,
        bool clockSkewAlertAlreadyRaised,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxEventAttempts; attempt++)
        {
            _db.ChangeTracker.Clear();
            await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var station = await _db.Stations
                .SingleOrDefaultAsync(s => s.Id == stationId, cancellationToken)
                .ConfigureAwait(false);
            if (station is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw new HubException(AgentProtocol.Errors.Malformed);
            }

            if (station.LastAgentSequence >= ev.Sequence)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return SingleEventOutcome.AlreadyApplied(station.LastAgentSequence);
            }

            if (station.LastAgentSequence != ev.Sequence - 1)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return SingleEventOutcome.Stop(station.LastAgentSequence);
            }

            var now = _time.GetUtcNow();
            EventApplyOutcome applyOutcome;
            try
            {
                applyOutcome = await EvaluateAndStageEventAsync(
                    station,
                    stationNumber,
                    ev,
                    now,
                    clockSkewAlertAlreadyRaised,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (ConcurrencyRetryException)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                _db.ChangeTracker.Clear();
                if (attempt == MaxEventAttempts - 1)
                {
                    AgentsLog.EventConcurrencyConflict(_logger, stationNumber, ev.Sequence);
                    return SingleEventOutcome.Stop(station.LastAgentSequence);
                }

                continue;
            }

            station.LastAgentSequence = ev.Sequence;

            var stagedAlerts = _db.ChangeTracker.Entries<Alert>()
                .Where(e => e.State == EntityState.Added)
                .Select(e => new AlertView(
                    e.Entity.Id,
                    e.Entity.Type,
                    e.Entity.StationId,
                    e.Entity.StationId == stationId ? stationNumber : null,
                    e.Entity.SessionId,
                    e.Entity.CreatedAt,
                    e.Entity.AcknowledgedBy,
                    e.Entity.AcknowledgedAt,
                    e.Entity.DetailsJson))
                .ToList();

            try
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                _db.ChangeTracker.Clear();
                if (attempt == MaxEventAttempts - 1)
                {
                    AgentsLog.EventConcurrencyConflict(_logger, stationNumber, ev.Sequence);
                    return SingleEventOutcome.Stop(station.LastAgentSequence);
                }

                continue;
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: SqliteConstraintErrorCode })
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                _db.ChangeTracker.Clear();
                AgentsLog.EventConstraintViolation(_logger, stationNumber, ev.Sequence, ex);
                return SingleEventOutcome.Stop(ev.Sequence - 1);
            }

            var notifyStation = applyOutcome.Rejection is null || stagedAlerts.Count > 0;
            return new SingleEventOutcome(
                LastSequence: ev.Sequence,
                StopBatch: false,
                Rejection: applyOutcome.Rejection,
                ClockSkewAlertRaised: applyOutcome.ClockSkewAlertRaised,
                CommandIdToDispatch: applyOutcome.CommandIdToDispatch,
                SessionIdToNotify: applyOutcome.SessionIdToNotify,
                CreatedAccessRequest: applyOutcome.CreatedAccessRequest,
                ResolvedAccessRequest: applyOutcome.ResolvedAccessRequest,
                ClosedSessionBill: applyOutcome.ClosedSessionBill,
                RaisedAlerts: stagedAlerts.Count > 0 ? stagedAlerts : null,
                NotifyStationChanged: notifyStation,
                CommandStatusToNotify: applyOutcome.CommandStatusToNotify);
        }

        return SingleEventOutcome.Stop(ev.Sequence - 1);
    }

    private async Task<EventApplyOutcome> EvaluateAndStageEventAsync(
        Station station,
        int stationNumber,
        AgentEvent ev,
        DateTimeOffset now,
        bool clockSkewAlertAlreadyRaised,
        CancellationToken cancellationToken)
    {
        var stationId = station.Id;
        var enrollmentEpoch = station.EnrollmentEpoch;

        if (ev.EventId == Guid.Empty || !Enum.IsDefined(ev.Type))
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        // Par. 5.1: stesso EventId gia' presente in SessionEvents (es. dopo ripristino journal/DB) -> Duplicate.
        var eventIdExists = await _db.SessionEvents.AsNoTracking()
            .AnyAsync(e => e.Id == ev.EventId, cancellationToken)
            .ConfigureAwait(false);
        if (eventIdExists)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Duplicate);
        }

        // Par. 5.2: OccurredAt non oltre ora del server + MaxClockSkewSeconds (al piu' un avviso per lotto).
        var skew = TimeSpan.FromSeconds(_options.MaxClockSkewSeconds);
        if (ev.OccurredAt > now + skew)
        {
            return RejectClockSkew(stationId, stationNumber, ev, now, clockSkewAlertAlreadyRaised, "future");
        }

        return ev.Type switch
        {
            AgentEventType.StateChanged =>
                await HandleStateChangedAsync(stationId, ev, now, cancellationToken).ConfigureAwait(false),
            AgentEventType.AccessRequested =>
                await HandleAccessRequestedAsync(station, ev, cancellationToken).ConfigureAwait(false),
            AgentEventType.AccessCancelled =>
                await HandleAccessCancelledAsync(station, ev, cancellationToken).ConfigureAwait(false),
            AgentEventType.FirstGameStarted or AgentEventType.GameStarted =>
                await HandleGameStartedAsync(stationId, stationNumber, enrollmentEpoch, ev, now, skew, clockSkewAlertAlreadyRaised, cancellationToken).ConfigureAwait(false),
            AgentEventType.GameStopped =>
                await HandleGameStoppedAsync(stationId, stationNumber, enrollmentEpoch, ev, now, skew, clockSkewAlertAlreadyRaised, cancellationToken).ConfigureAwait(false),
            AgentEventType.CloseRequested =>
                await HandleCloseRequestedAsync(stationId, stationNumber, ev, now, skew, clockSkewAlertAlreadyRaised, cancellationToken).ConfigureAwait(false),
            AgentEventType.CleanupStarted =>
                await HandleCleanupStartedAsync(station, stationNumber, ev, now, skew, cancellationToken).ConfigureAwait(false),
            AgentEventType.CleanupSucceeded =>
                await HandleCleanupSucceededAsync(station, ev, cancellationToken).ConfigureAwait(false),
            AgentEventType.CleanupFailed =>
                await HandleCleanupFailedAsync(station, stationNumber, ev, now, cancellationToken).ConfigureAwait(false),
            AgentEventType.GapDetected =>
                await HandleGapDetectedAsync(stationId, stationNumber, enrollmentEpoch, ev, now, skew, clockSkewAlertAlreadyRaised, cancellationToken).ConfigureAwait(false),
            AgentEventType.MaintenanceCompleted =>
                await HandleSimpleStationTriggerAsync(stationId, ev, StationTrigger.MaintenanceCompleted, "event:MaintenanceCompleted", cancellationToken).ConfigureAwait(false),
            _ => EventApplyOutcome.Rejected(EventRejectionReason.Malformed),
        };
    }

    private EventApplyOutcome RejectClockSkew(
        Guid stationId,
        int stationNumber,
        AgentEvent ev,
        DateTimeOffset now,
        bool clockSkewAlertAlreadyRaised,
        string reason)
    {
        AgentsLog.EventClockSkew(_logger, stationNumber, ev.EventId, ev.Sequence, ev.OccurredAt, now);
        var raiseAlert = !clockSkewAlertAlreadyRaised;
        if (raiseAlert)
        {
            var skewSeconds = (ev.OccurredAt - now).Ticks / TimeSpan.TicksPerSecond;
            AddAlert(
                now,
                AlertType.ClockSkew,
                stationId,
                sessionId: null,
                new
                {
                    stationId,
                    stationNumber,
                    eventId = ev.EventId,
                    sequence = ev.Sequence,
                    occurredAt = ev.OccurredAt,
                    serverTime = now,
                    skewSeconds,
                    maxClockSkewSeconds = _options.MaxClockSkewSeconds,
                    reason,
                });
        }

        return EventApplyOutcome.Rejected(EventRejectionReason.ClockSkew, clockSkewAlertRaised: raiseAlert);
    }

    private async Task<EventApplyOutcome> HandleStateChangedAsync(
        Guid stationId,
        AgentEvent ev,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not StateChangedPayload statePayload || !Enum.IsDefined(statePayload.Trigger))
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var trigger = statePayload.Trigger switch
        {
            AgentStateTrigger.AgentStarted => StationTrigger.AgentStarted,
            AgentStateTrigger.AgentRestarted => StationTrigger.AgentRestarted,
            AgentStateTrigger.BootCompletedNoSession => StationTrigger.BootCompletedNoSession,
            AgentStateTrigger.BootCompletedSessionOpen => StationTrigger.BootCompletedSessionOpen,
            AgentStateTrigger.BootCompletedInGame => StationTrigger.BootCompletedInGame,
            AgentStateTrigger.BootCompletedMaintenance => StationTrigger.BootCompletedMaintenance,
            _ => (StationTrigger?)null,
        };

        if (trigger is null)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        // SC-13 / D-26 / CV-02: il server verifica in modo autorevole la coerenza di BootCompleted* con sessione e comandi.
        if (statePayload.Trigger is AgentStateTrigger.BootCompletedNoSession
            or AgentStateTrigger.BootCompletedSessionOpen
            or AgentStateTrigger.BootCompletedInGame
            or AgentStateTrigger.BootCompletedMaintenance)
        {
            var allowed = await ValidateBootCompletedAuthorityAsync(stationId, statePayload.Trigger, now, cancellationToken)
                .ConfigureAwait(false);
            if (!allowed)
            {
                return EventApplyOutcome.Rejected(EventRejectionReason.TransitionNotAllowed);
            }
        }

        var result = await _stateService
            .ApplyAsync(stationId, trigger.Value, Actor.Agent(stationId), $"event:StateChanged:{statePayload.Trigger}", cancellationToken)
            .ConfigureAwait(false);
        return FromTransitionResult(result);
    }

    private async Task<bool> ValidateBootCompletedAuthorityAsync(
        Guid stationId,
        AgentStateTrigger trigger,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var openSessionId = await _db.Sessions.AsNoTracking()
            .Where(s => s.StationId == stationId && s.Status == SessionStatus.Open)
            .Select(s => (Guid?)s.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        switch (trigger)
        {
            case AgentStateTrigger.BootCompletedNoSession:
                return openSessionId is null;

            case AgentStateTrigger.BootCompletedSessionOpen:
                if (openSessionId is null)
                {
                    return false;
                }

                return !await _db.SessionEvents.AsNoTracking()
                    .AnyAsync(e => e.SessionId == openSessionId.Value && e.Type == SessionEventType.FirstGameStarted, cancellationToken)
                    .ConfigureAwait(false);

            case AgentStateTrigger.BootCompletedInGame:
                if (openSessionId is null)
                {
                    return false;
                }

                return await _db.SessionEvents.AsNoTracking()
                    .AnyAsync(e => e.SessionId == openSessionId.Value && e.Type == SessionEventType.FirstGameStarted, cancellationToken)
                    .ConfigureAwait(false);

            case AgentStateTrigger.BootCompletedMaintenance:
                if (openSessionId is not null)
                {
                    return false;
                }

                return await _db.Commands.AsNoTracking()
                    .AnyAsync(
                        c => c.StationId == stationId
                            && c.Type == CommandType.EnterMaintenance
                            && (c.Status == CommandStatus.Pending || c.Status == CommandStatus.Delivered)
                            && c.ExpiresAt > now,
                        cancellationToken)
                    .ConfigureAwait(false);

            default:
                return true;
        }
    }

    private async Task<EventApplyOutcome> HandleAccessRequestedAsync(
        Station station,
        AgentEvent ev,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not null)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var result = await _sessions
            .CreateAccessRequestAsync(station.Id, ev.OccurredAt, cancellationToken)
            .ConfigureAwait(false);
        if (!result.IsOk)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.TransitionNotAllowed);
        }

        var created = _db.ChangeTracker.Entries<AccessRequest>()
            .FirstOrDefault(e => e.State == EntityState.Added && e.Entity.Id == result.AccessRequestId)?.Entity;
        var view = created is not null
            ? new AccessRequestView(
                created.Id,
                station.Id,
                station.Number,
                station.DisplayName,
                created.RequestedAt,
                created.ExpiresAt,
                created.Status,
                created.HandledBy,
                created.HandledAt,
                created.SessionId)
            : null;
        return EventApplyOutcome.Applied(createdAccessRequest: view);
    }

    private async Task<EventApplyOutcome> HandleAccessCancelledAsync(
        Station station,
        AgentEvent ev,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not null)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var result = await _sessions
            .CancelAccessRequestAsync(station.Id, ev.OccurredAt, cancellationToken)
            .ConfigureAwait(false);
        if (!result.IsOk)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.TransitionNotAllowed);
        }

        var resolution = result.AccessRequestId is { } reqId
            ? new AccessRequestResolutionView(reqId, station.Id, station.Number, AccessRequestStatus.Cancelled, null, ev.OccurredAt, null)
            : null;
        return EventApplyOutcome.Applied(resolvedAccessRequest: resolution);
    }

    private async Task<EventApplyOutcome> HandleGameStartedAsync(
        Guid stationId,
        int stationNumber,
        int enrollmentEpoch,
        AgentEvent ev,
        DateTimeOffset now,
        TimeSpan skew,
        bool clockSkewAlertAlreadyRaised,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not GamePayload gamePayload || gamePayload.SessionId == Guid.Empty)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var processName = ValidateProcessName(gamePayload.ProcessName);
        if (processName is null)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var session = await _db.Sessions
            .SingleOrDefaultAsync(s => s.Id == gamePayload.SessionId, cancellationToken)
            .ConfigureAwait(false);
        if (session is null || session.StationId != stationId)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.UnknownSession);
        }

        if (ev.OccurredAt < session.OpenedAt - skew)
        {
            return RejectClockSkew(stationId, stationNumber, ev, now, clockSkewAlertAlreadyRaised, "before-session-open");
        }

        var sanitizedPayload = new GamePayload(gamePayload.SessionId, gamePayload.CatalogItemId, processName);

        if (session.Status == SessionStatus.Open)
        {
            var result = await _sessions
                .RecordGameStartedAsync(session.Id, ev.EventId, ev.OccurredAt, ev.Sequence, sanitizedPayload, cancellationToken)
                .ConfigureAwait(false);
            return result.IsOk
                ? EventApplyOutcome.Applied(sessionIdToNotify: session.Id)
                : EventApplyOutcome.Rejected(EventRejectionReason.TransitionNotAllowed);
        }

        return await HandleLateGameEventAsync(
            session,
            stationNumber,
            enrollmentEpoch,
            ev,
            now,
            isStart: true,
            sanitizedPayload,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<EventApplyOutcome> HandleGameStoppedAsync(
        Guid stationId,
        int stationNumber,
        int enrollmentEpoch,
        AgentEvent ev,
        DateTimeOffset now,
        TimeSpan skew,
        bool clockSkewAlertAlreadyRaised,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not GamePayload gamePayload || gamePayload.SessionId == Guid.Empty)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var processName = ValidateProcessName(gamePayload.ProcessName);
        if (processName is null)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var session = await _db.Sessions
            .SingleOrDefaultAsync(s => s.Id == gamePayload.SessionId, cancellationToken)
            .ConfigureAwait(false);
        if (session is null || session.StationId != stationId)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.UnknownSession);
        }

        if (ev.OccurredAt < session.OpenedAt - skew)
        {
            return RejectClockSkew(stationId, stationNumber, ev, now, clockSkewAlertAlreadyRaised, "before-session-open");
        }

        var sanitizedPayload = new GamePayload(gamePayload.SessionId, gamePayload.CatalogItemId, processName);

        if (session.Status == SessionStatus.Open)
        {
            var result = await _sessions
                .RecordGameStoppedAsync(session.Id, ev.EventId, ev.OccurredAt, ev.Sequence, sanitizedPayload, cancellationToken)
                .ConfigureAwait(false);
            return result.IsOk
                ? EventApplyOutcome.Applied(sessionIdToNotify: session.Id)
                : EventApplyOutcome.Rejected(EventRejectionReason.TransitionNotAllowed);
        }

        return await HandleLateGameEventAsync(
            session,
            stationNumber,
            enrollmentEpoch,
            ev,
            now,
            isStart: false,
            sanitizedPayload,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<EventApplyOutcome> HandleLateGameEventAsync(
        Session session,
        int stationNumber,
        int enrollmentEpoch,
        AgentEvent ev,
        DateTimeOffset now,
        bool isStart,
        GamePayload payload,
        CancellationToken cancellationToken)
    {
        if (session.ClosedAt is not { } closedAt || ev.OccurredAt > closedAt)
        {
            RaiseEventAfterCloseAlert(session, stationNumber, ev, now, applied: false, previousAmountCents: null, recalculatedAmountCents: null);
            return EventApplyOutcome.Rejected(EventRejectionReason.SessionClosed);
        }

        SessionEventType eventType;
        string auditAction;
        string? notBillableReason = null;
        if (isStart)
        {
            // Piano 035, par. 5.1 e 8: anche gli eventi tardivi si classificano con il catalogo attuale (TR-03).
            notBillableReason = await GameBillability
                .GetNotBillableReasonAsync(_db, session.StationId, payload.CatalogItemId, cancellationToken)
                .ConfigureAwait(false);
            var hasFirstGame = notBillableReason is not null || await _db.SessionEvents.AsNoTracking()
                .AnyAsync(e => e.SessionId == session.Id && e.Type == SessionEventType.FirstGameStarted, cancellationToken)
                .ConfigureAwait(false);
            eventType = hasFirstGame ? SessionEventType.GameStarted : SessionEventType.FirstGameStarted;
            auditAction = notBillableReason is not null
                ? AuditActions.SessionGameStartedNotBillable
                : hasFirstGame ? AuditActions.SessionGameStarted : AuditActions.SessionFirstGameStarted;
        }
        else
        {
            eventType = SessionEventType.GameStopped;
            auditAction = AuditActions.SessionGameStopped;
        }

        _db.SessionEvents.Add(new EntitySessionEvent
        {
            Id = ev.EventId,
            SessionId = session.Id,
            StationId = session.StationId,
            Type = eventType,
            OccurredAt = ev.OccurredAt,
            Source = SessionEventSource.Agent,
            EnrollmentEpoch = enrollmentEpoch,
            AgentSequence = ev.Sequence,
            ActorId = session.StationId,
            PayloadJson = JsonDefaults.Serialize(new GameData(payload.CatalogItemId, payload.ProcessName)),
            RecordedAt = now,
        });

        AddAuditEntry(
            now,
            Actor.Agent(session.StationId),
            auditAction,
            "Session",
            session.Id.ToString(),
            new
            {
                stationId = session.StationId,
                stationNumber,
                eventId = ev.EventId,
                catalogItemId = payload.CatalogItemId,
                processName = payload.ProcessName,
                occurredAt = ev.OccurredAt,
                lateEvent = true,
                reason = notBillableReason,
            });

        await RecalculateClosedSessionAsync(session, stationNumber, ev, closedAt, now, cancellationToken).ConfigureAwait(false);
        return EventApplyOutcome.Applied(sessionIdToNotify: session.Id);
    }

    private async Task<EventApplyOutcome> HandleCloseRequestedAsync(
        Guid stationId,
        int stationNumber,
        AgentEvent ev,
        DateTimeOffset now,
        TimeSpan skew,
        bool clockSkewAlertAlreadyRaised,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not SessionRefPayload refPayload || refPayload.SessionId == Guid.Empty)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var session = await _db.Sessions
            .SingleOrDefaultAsync(s => s.Id == refPayload.SessionId, cancellationToken)
            .ConfigureAwait(false);
        if (session is null || session.StationId != stationId)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.UnknownSession);
        }

        if (ev.OccurredAt < session.OpenedAt - skew)
        {
            return RejectClockSkew(stationId, stationNumber, ev, now, clockSkewAlertAlreadyRaised, "before-session-open");
        }

        if (session.Status != SessionStatus.Open)
        {
            if (session.ClosedAt is null || ev.OccurredAt > session.ClosedAt.Value)
            {
                RaiseEventAfterCloseAlert(session, stationNumber, ev, now, applied: false, previousAmountCents: null, recalculatedAmountCents: null);
            }

            return EventApplyOutcome.Rejected(EventRejectionReason.SessionClosed);
        }

        // SC-13 / TR-02 / TR-04: CloseRequested non puo' retrodatare la chiusura prima di eventi gia' registrati nella sessione.
        var latestEventOccurredAt = await _db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == session.Id)
            .MaxAsync(e => (DateTimeOffset?)e.OccurredAt, cancellationToken)
            .ConfigureAwait(false);
        if (latestEventOccurredAt is { } latest && ev.OccurredAt < latest - skew)
        {
            return RejectClockSkew(stationId, stationNumber, ev, now, clockSkewAlertAlreadyRaised, "before-latest-session-event");
        }

        // SC-13: anti-retrodatazione su CloseRequested: blocca sia la retrodatazione su connessione continua
        // sia il bypass tramite riconnessione/sostituzione dopo contatti/heartbeat piu' recenti.
        var connection = _connections.Find(stationId);
        if (ev.OccurredAt < now - skew && connection is not null)
        {
            if (connection.ConnectedAt <= ev.OccurredAt + skew)
            {
                return RejectClockSkew(stationId, stationNumber, ev, now, clockSkewAlertAlreadyRaised, "backdated-while-connected");
            }

            if (connection.PreviousLastSeenAt is { } prevSeen && ev.OccurredAt < prevSeen - skew)
            {
                return RejectClockSkew(stationId, stationNumber, ev, now, clockSkewAlertAlreadyRaised, "backdated-before-last-contact");
            }
        }

        var result = await _sessions
            .EndSessionFromAgentAsync(session.Id, stationId, ev.EventId, ev.Sequence, ev.OccurredAt, cancellationToken)
            .ConfigureAwait(false);
        return result.IsOk
            ? EventApplyOutcome.Applied(commandIdToDispatch: result.CommandId, sessionIdToNotify: session.Id, closedSessionBill: result.Bill)
            : EventApplyOutcome.Rejected(EventRejectionReason.TransitionNotAllowed);
    }

    private async Task<EventApplyOutcome> HandleCleanupStartedAsync(
        Station station,
        int stationNumber,
        AgentEvent ev,
        DateTimeOffset now,
        TimeSpan skew,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not null)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var stationId = station.Id;
        AddAuditEntry(
            now,
            Actor.Agent(stationId),
            AuditActions.CleanupStarted,
            "Station",
            stationId.ToString(),
            new
            {
                stationId,
                stationNumber,
                eventId = ev.EventId,
                sequence = ev.Sequence,
                occurredAt = ev.OccurredAt,
            });

        if (station.CurrentState != StationState.Blocked)
        {
            return EventApplyOutcome.Applied();
        }

        return await CorrelateRetryCleanupAsync(station, stationNumber, ev, now, skew, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Piano 050, par. 5.3 (Q85 = A, Q86 = A): <c>CleanupStarted</c> con la postazione <c>Bloccata</c> sul server.
    /// Se esiste un "Riprova pulizia" del gestore emesso dopo l'ingresso in <c>Bloccata</c> (esito perso), si applica qui
    /// la transizione <c>RetryCleanup</c> attribuita a quel gestore e si chiude il comando, nella stessa unita' di lavoro
    /// dell'evento. Senza comando nessuna transizione: la postazione resta <c>Bloccata</c> (D-22).
    /// </summary>
    // Req: SC-10, CV-01, CV-02, D-22, AG-03, TR-04, NF-04
    private async Task<EventApplyOutcome> CorrelateRetryCleanupAsync(
        Station station,
        int stationNumber,
        AgentEvent ev,
        DateTimeOffset now,
        TimeSpan skew,
        CancellationToken cancellationToken)
    {
        var stationId = station.Id;
        var blockedSince = await _db.StationStateEvents.AsNoTracking()
            .Where(e => e.StationId == stationId && e.ToState == StationState.Blocked)
            .MaxAsync(e => (DateTimeOffset?)e.OccurredAt, cancellationToken)
            .ConfigureAwait(false);

        RetryCleanupCandidate? selected = null;
        var reason = RetryCleanupCorrelation.ReasonNoCandidate;
        if (blockedSince is { } since)
        {
            // Piano 056: ExpiresAt e DeliveredAt per ammettere solo i comandi scaduti che erano stati consegnati.
            var expiredGrace = TimeSpan.FromSeconds(_options.RetryCleanupExpiredGraceSeconds);
            var candidates = await _db.Commands.AsNoTracking()
                .Where(c => c.StationId == stationId
                    && c.Type == CommandType.RetryCleanup
                    && c.IssuedAt >= since)
                .Select(c => new RetryCleanupCandidate(c.Id, c.IssuedAt, c.ExpiresAt, c.DeliveredAt, c.Status, c.IssuedBy))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            // Piano 074: now (ora del server) per trattare come scaduti i Pending/Delivered oltre ExpiresAt.
            selected = RetryCleanupCorrelation.Select(candidates, since, ev.OccurredAt, now, skew, expiredGrace);
            if (selected is null)
            {
                reason = RetryCleanupCorrelation.Explain(candidates, since, ev.OccurredAt, now, skew, expiredGrace)
                    ?? RetryCleanupCorrelation.ReasonNoCandidate;
            }
        }

        if (selected is null || selected.IssuedBy is not { } issuedBy)
        {
            AgentsLog.CleanupStartedWhileBlocked(_logger, stationNumber, ev.EventId, ev.Sequence, reason);
            return EventApplyOutcome.Applied();
        }

        var result = await _stateService
            .ApplyAsync(stationId, StationTrigger.RetryCleanup, Actor.Operator(issuedBy), "event:CleanupStarted:retry-correlated", cancellationToken)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return FromTransitionResult(result);
        }

        var command = await _db.Commands
            .SingleAsync(c => c.Id == selected.CommandId, cancellationToken)
            .ConfigureAwait(false);

        // Piano 074: un Pending/Delivered gia' oltre ExpiresAt e' scaduto di fatto; non si chiude come Succeeded e lo stato
        // salvato non cambia qui (lo porta a Expired ExpireDueAsync): il collegamento si registra con RetryCleanupReconciled.
        if (RetryCleanupCorrelation.EffectiveStatus(command.Status, command.ExpiresAt, now) is CommandStatus.Pending or CommandStatus.Delivered)
        {
            command.Status = CommandStatus.Succeeded;
            command.CompletedAt = now;
            command.ErrorCode = null;
            AddAuditEntry(
                now,
                Actor.Agent(stationId),
                AuditActions.CommandCompleted,
                "Command",
                command.Id.ToString(),
                new
                {
                    stationId,
                    type = command.Type.ToString(),
                    outcome = CommandOutcome.Succeeded.ToString(),
                    via = "event:CleanupStarted",
                    eventId = ev.EventId,
                    sequence = ev.Sequence,
                });

            return EventApplyOutcome.Applied(commandStatusToNotify: new CommandStatusView(
                command.Id,
                stationId,
                command.Type,
                CommandStatus.Succeeded,
                command.IssuedAt,
                command.ExpiresAt,
                now,
                null));
        }

        // Q86 = A: il comando scaduto resta Expired (uno stato finale resta finale); il collegamento si registra a parte.
        // Piano 074: anche per un Pending/Delivered oltre la scadenza (commandStatus = stato salvato).
        AddAuditEntry(
            now,
            Actor.Agent(stationId),
            AuditActions.RetryCleanupReconciled,
            "Station",
            stationId.ToString(),
            new
            {
                stationId,
                commandId = command.Id,
                commandStatus = command.Status.ToString(),
                eventId = ev.EventId,
                sequence = ev.Sequence,
            });
        return EventApplyOutcome.Applied();
    }

    private async Task<EventApplyOutcome> HandleSimpleStationTriggerAsync(
        Guid stationId,
        AgentEvent ev,
        StationTrigger trigger,
        string reason,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not null)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var result = await _stateService
            .ApplyAsync(stationId, trigger, Actor.Agent(stationId), reason, cancellationToken)
            .ConfigureAwait(false);
        return FromTransitionResult(result);
    }

    private async Task<EventApplyOutcome> HandleCleanupSucceededAsync(
        Station station,
        AgentEvent ev,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not null)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var result = await _stateService
            .ApplyAsync(station.Id, StationTrigger.CleanupSucceeded, Actor.Agent(station.Id), "event:CleanupSucceeded", cancellationToken)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return FromTransitionResult(result);
        }

        // D-20 / Q46: se era stato richiesto "Termina sessione e spegni", azzera il flag ed emette Shutdown.
        Guid? shutdownCommandId = null;
        if (station.PendingShutdownAfterCleanup)
        {
            station.PendingShutdownAfterCleanup = false;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var issued = await _commands
                .IssueAsync(
                    station.Id,
                    CommandType.Shutdown,
                    payload: null,
                    Actor.System,
                    issuedBySessionService: false,
                    via: "end-and-shutdown",
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (issued.IsIssued)
            {
                shutdownCommandId = issued.CommandId;
            }
        }

        return EventApplyOutcome.Applied(commandIdToDispatch: shutdownCommandId);
    }

    private async Task<EventApplyOutcome> HandleCleanupFailedAsync(
        Station station,
        int stationNumber,
        AgentEvent ev,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not CleanupFailedPayload cleanupPayload || cleanupPayload.ErrorCode is null)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var stationId = station.Id;
        var errorCode = CommandService.SanitizeErrorCode(cleanupPayload.ErrorCode) ?? "invalid";
        var result = await _stateService
            .ApplyAsync(stationId, StationTrigger.CleanupFailed, Actor.Agent(stationId), errorCode, cancellationToken)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return FromTransitionResult(result);
        }

        // D-20 / CV-02: se la pulizia fallisce la postazione resta Blocked e lo spegnimento pendente viene annullato.
        station.PendingShutdownAfterCleanup = false;

        AddAlert(
            now,
            AlertType.CleanupFailed,
            stationId,
            sessionId: null,
            new
            {
                stationId,
                stationNumber,
                eventId = ev.EventId,
                sequence = ev.Sequence,
                errorCode,
                occurredAt = ev.OccurredAt,
            });

        AgentsLog.CleanupFailed(_logger, stationNumber, errorCode);
        return EventApplyOutcome.Applied();
    }

    private async Task<EventApplyOutcome> HandleGapDetectedAsync(
        Guid stationId,
        int stationNumber,
        int enrollmentEpoch,
        AgentEvent ev,
        DateTimeOffset now,
        TimeSpan skew,
        bool clockSkewAlertAlreadyRaised,
        CancellationToken cancellationToken)
    {
        if (ev.Payload is not GapPayload gapPayload
            || gapPayload.SessionId == Guid.Empty
            || gapPayload.To < gapPayload.From)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.Malformed);
        }

        var session = await _db.Sessions
            .SingleOrDefaultAsync(s => s.Id == gapPayload.SessionId, cancellationToken)
            .ConfigureAwait(false);
        if (session is null || session.StationId != stationId)
        {
            return EventApplyOutcome.Rejected(EventRejectionReason.UnknownSession);
        }

        if (ev.OccurredAt < session.OpenedAt - skew)
        {
            return RejectClockSkew(stationId, stationNumber, ev, now, clockSkewAlertAlreadyRaised, "before-session-open");
        }

        var isClosed = session.Status == SessionStatus.Closed;
        if (isClosed && (session.ClosedAt is null || ev.OccurredAt > session.ClosedAt.Value))
        {
            RaiseEventAfterCloseAlert(session, stationNumber, ev, now, applied: false, previousAmountCents: null, recalculatedAmountCents: null);
            return EventApplyOutcome.Rejected(EventRejectionReason.SessionClosed);
        }

        // SC-13 / TR-06: l'intervallo del buco deve restare entro i confini temporali della sessione (+ tolleranza).
        var lowerBound = session.OpenedAt - skew;
        var upperBound = (isClosed ? session.ClosedAt!.Value : now) + skew;
        if (gapPayload.From < lowerBound || gapPayload.To > upperBound)
        {
            return RejectClockSkew(stationId, stationNumber, ev, now, clockSkewAlertAlreadyRaised, "gap-out-of-bounds");
        }

        var durationSeconds = (gapPayload.To - gapPayload.From).Ticks / TimeSpan.TicksPerSecond;

        _db.SessionEvents.Add(new EntitySessionEvent
        {
            Id = ev.EventId,
            SessionId = session.Id,
            StationId = stationId,
            Type = SessionEventType.GapDetected,
            OccurredAt = ev.OccurredAt,
            Source = SessionEventSource.Agent,
            EnrollmentEpoch = enrollmentEpoch,
            AgentSequence = ev.Sequence,
            ActorId = stationId,
            PayloadJson = JsonDefaults.Serialize(new GapDetectedData(gapPayload.From, gapPayload.To)),
            RecordedAt = now,
        });

        AddAlert(
            now,
            AlertType.SessionGap,
            stationId,
            session.Id,
            new
            {
                stationId,
                stationNumber,
                sessionId = session.Id,
                eventId = ev.EventId,
                sequence = ev.Sequence,
                from = gapPayload.From,
                to = gapPayload.To,
                durationSeconds,
            });

        AddAuditEntry(
            now,
            Actor.Agent(stationId),
            AuditActions.SessionGapDetected,
            "Session",
            session.Id.ToString(),
            new
            {
                stationId,
                stationNumber,
                eventId = ev.EventId,
                sequence = ev.Sequence,
                from = gapPayload.From,
                to = gapPayload.To,
                durationSeconds,
                lateEvent = isClosed,
            });

        AgentsLog.SessionGapDetected(_logger, stationNumber, session.Id, gapPayload.From, gapPayload.To);

        if (isClosed && session.ClosedAt is { } closedAt)
        {
            await RecalculateClosedSessionAsync(session, stationNumber, ev, closedAt, now, cancellationToken).ConfigureAwait(false);
        }

        return EventApplyOutcome.Applied(sessionIdToNotify: session.Id);
    }

    private async Task RecalculateClosedSessionAsync(
        Session session,
        int stationNumber,
        AgentEvent ev,
        DateTimeOffset closedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var previousAmount = session.AmountCents;
        var recalculated = await _billing.CalculateAsync(session, cancellationToken).ConfigureAwait(false);
        session.AmountCents = recalculated.AmountCents;

        AgentsLog.LateEventApplied(_logger, stationNumber, session.Id, ev.EventId, ev.Type, ev.OccurredAt, closedAt);

        if (previousAmount != recalculated.AmountCents)
        {
            SessionsLog.BillRecalculated(_logger, session.Id, stationNumber, previousAmount ?? 0L, recalculated.AmountCents);
            AddAuditEntry(
                now,
                Actor.System,
                AuditActions.BillRecalculated,
                "Session",
                session.Id.ToString(),
                new
                {
                    stationId = session.StationId,
                    stationNumber,
                    cachedAmountCents = previousAmount,
                    recalculatedAmountCents = recalculated.AmountCents,
                    triggerEventId = ev.EventId,
                });
        }

        if (session.PaymentStatus == PaymentStatus.Paid)
        {
            RaiseEventAfterCloseAlert(
                session,
                stationNumber,
                ev,
                now,
                applied: true,
                previousAmountCents: previousAmount,
                recalculatedAmountCents: recalculated.AmountCents);
        }
    }

    private void RaiseEventAfterCloseAlert(
        Session session,
        int stationNumber,
        AgentEvent ev,
        DateTimeOffset now,
        bool applied,
        long? previousAmountCents,
        long? recalculatedAmountCents)
    {
        AgentsLog.EventAfterClose(_logger, stationNumber, session.Id, ev.EventId, ev.Type, ev.OccurredAt, session.ClosedAt);
        AddAlert(
            now,
            AlertType.EventAfterClose,
            session.StationId,
            session.Id,
            new
            {
                stationId = session.StationId,
                stationNumber,
                sessionId = session.Id,
                eventId = ev.EventId,
                sequence = ev.Sequence,
                eventType = ev.Type.ToString(),
                occurredAt = ev.OccurredAt,
                closedAt = session.ClosedAt,
                applied,
                paymentStatus = session.PaymentStatus.ToString(),
                previousAmountCents,
                recalculatedAmountCents,
            });
    }

    private static EventApplyOutcome FromTransitionResult(StationTransitionResult result)
    {
        if (result.IsSuccess)
        {
            return EventApplyOutcome.Applied();
        }

        if (result.Error == StationTransitionError.ConcurrencyConflict)
        {
            throw new ConcurrencyRetryException();
        }

        return EventApplyOutcome.Rejected(EventRejectionReason.TransitionNotAllowed);
    }

    private static string? ValidateProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        var trimmed = processName.Trim();
        if (trimmed.Length > MaxProcessNameLength)
        {
            return null;
        }

        foreach (var c in trimmed)
        {
            if (char.IsControl(c))
            {
                return null;
            }
        }

        return trimmed;
    }

    private void AddAlert(
        DateTimeOffset now,
        AlertType type,
        Guid stationId,
        Guid? sessionId,
        object details)
    {
        _db.Alerts.Add(new Alert
        {
            Id = Guid.CreateVersion7(now),
            Type = type,
            StationId = stationId,
            SessionId = sessionId,
            CreatedAt = now,
            DetailsJson = JsonDefaults.Serialize(details),
        });
    }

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

    private sealed class ConcurrencyRetryException : Exception;

    private readonly record struct EventApplyOutcome(
        EventRejectionReason? Rejection,
        bool ClockSkewAlertRaised,
        Guid? CommandIdToDispatch,
        Guid? SessionIdToNotify,
        AccessRequestView? CreatedAccessRequest,
        AccessRequestResolutionView? ResolvedAccessRequest,
        BillView? ClosedSessionBill,
        CommandStatusView? CommandStatusToNotify)
    {
        public static EventApplyOutcome Applied(
            Guid? commandIdToDispatch = null,
            Guid? sessionIdToNotify = null,
            AccessRequestView? createdAccessRequest = null,
            AccessRequestResolutionView? resolvedAccessRequest = null,
            BillView? closedSessionBill = null,
            CommandStatusView? commandStatusToNotify = null) =>
            new(null, false, commandIdToDispatch, sessionIdToNotify, createdAccessRequest, resolvedAccessRequest, closedSessionBill, commandStatusToNotify);

        public static EventApplyOutcome Rejected(EventRejectionReason reason, bool clockSkewAlertRaised = false) =>
            new(reason, clockSkewAlertRaised, null, null, null, null, null, null);
    }

    private readonly record struct SingleEventOutcome(
        long LastSequence,
        bool StopBatch,
        EventRejectionReason? Rejection,
        bool ClockSkewAlertRaised,
        Guid? CommandIdToDispatch,
        Guid? SessionIdToNotify,
        AccessRequestView? CreatedAccessRequest,
        AccessRequestResolutionView? ResolvedAccessRequest,
        BillView? ClosedSessionBill,
        IReadOnlyList<AlertView>? RaisedAlerts,
        bool NotifyStationChanged,
        CommandStatusView? CommandStatusToNotify)
    {
        public static SingleEventOutcome AlreadyApplied(long lastSequence) =>
            new(lastSequence, false, null, false, null, null, null, null, null, null, false, null);

        public static SingleEventOutcome Stop(long lastSequence) =>
            new(lastSequence, true, null, false, null, null, null, null, null, null, false, null);
    }
}
