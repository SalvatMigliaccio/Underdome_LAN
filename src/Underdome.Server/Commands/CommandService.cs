using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Stations;

namespace Underdome.Server.Commands;

/// <summary>Categoria di esito dell'emissione di un comando (piano 011, par. 5.2).</summary>
// Req: AG-03
public enum IssueOutcome
{
    Issued,
    Invalid,
    TransitionNotAllowed,
    StationNotFound,

    /// <summary>Stato ammesso ma manca una precondizione specifica del comando (piano 076: <c>skip-not-applicable</c>).</summary>
    PreconditionFailed,
}

/// <summary>Esito di <see cref="ICommandService.IssueAsync"/>: mai eccezioni per i casi previsti.</summary>
// Req: AG-03
public sealed record IssueResult(
    IssueOutcome Outcome,
    Guid? CommandId = null,
    string? Reason = null,
    StationState? CurrentState = null)
{
    public bool IsIssued => Outcome == IssueOutcome.Issued;

    public static IssueResult Issued(Guid commandId) => new(IssueOutcome.Issued, CommandId: commandId);

    public static IssueResult Invalid(string reason) => new(IssueOutcome.Invalid, Reason: reason);

    public static IssueResult TransitionNotAllowed(StationState state) => new(IssueOutcome.TransitionNotAllowed, CurrentState: state);

    public static IssueResult StationNotFound() => new(IssueOutcome.StationNotFound);

    public static IssueResult PreconditionFailed(string reason) => new(IssueOutcome.PreconditionFailed, Reason: reason);
}

/// <summary>Esito di <see cref="ICommandService.CompleteAsync"/> (piano 011, par. 5.6).</summary>
// Req: AG-03, SC-13
public enum CompleteOutcome
{
    Completed,
    AlreadyFinal,
    Foreign,
}

/// <summary>Emissione, consegna, completamento e scadenza dei comandi verso gli agenti (piano 011, par. 5.2–5.6).</summary>
// Req: AG-03, NF-02, NF-06, SC-13, WL-05
public interface ICommandService
{
    Task<IssueResult> IssueAsync(
        Guid stationId,
        CommandType type,
        CommandPayload? payload,
        Actor actor,
        CancellationToken cancellationToken = default);

    internal Task<IssueResult> IssueAsync(
        Guid stationId,
        CommandType type,
        CommandPayload? payload,
        Actor actor,
        bool issuedBySessionService,
        CancellationToken cancellationToken = default);

    internal Task<IssueResult> IssueAsync(
        Guid stationId,
        CommandType type,
        CommandPayload? payload,
        Actor actor,
        bool issuedBySessionService,
        string? via,
        CancellationToken cancellationToken = default);

    internal Task<bool> TryDispatchAsync(Guid commandId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CommandEnvelope>> GetDeliverableAsync(
        Guid stationId,
        CancellationToken cancellationToken = default);

    Task MarkDeliveredAsync(
        IReadOnlyCollection<Guid> commandIds,
        CancellationToken cancellationToken = default);

    Task<CompleteOutcome> CompleteAsync(
        Guid stationId,
        CommandResultMessage result,
        CancellationToken cancellationToken = default);

    Task<int> ExpireDueAsync(CancellationToken cancellationToken = default);
}

public sealed class CommandService : ICommandService
{
    /// <summary>Motivo di <see cref="IssueOutcome.PreconditionFailed"/> quando il salto del controllo dei reindirizzamenti
    /// non e' applicabile: l'ultimo avviso <c>CleanupFailed</c> della postazione non e' <c>profile-redirected</c> (piano 076).</summary>
    public const string SkipNotApplicableReason = "skip-not-applicable";

    /// <summary>Codice d'errore della pulizia che consente "Riprova pulizia" senza controllo dei reindirizzamenti (piano 076, I-3).</summary>
    internal const string ProfileRedirectedErrorCode = "profile-redirected";

    private const int MaxMessageLength = 500;
    private const int MaxErrorCodeLength = 64;

    private readonly UnderdomeDbContext _db;
    private readonly IStationStateService _stateService;
    private readonly StationPresenceTracker _presence;
    private readonly ICommandDispatcher _dispatcher;
    private readonly IOptions<CommandOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<CommandService> _logger;
    private readonly IPanelNotifier _panelNotifier;
    private readonly ForeignCommandResultLimiter _foreignLimiter;

    public CommandService(
        UnderdomeDbContext db,
        IStationStateService stateService,
        StationPresenceTracker presence,
        ICommandDispatcher dispatcher,
        IOptions<CommandOptions> options,
        TimeProvider time,
        ILogger<CommandService> logger,
        ForeignCommandResultLimiter foreignLimiter,
        IPanelNotifier? panelNotifier = null)
    {
        _foreignLimiter = foreignLimiter;
        _db = db;
        _stateService = stateService;
        _presence = presence;
        _dispatcher = dispatcher;
        _options = options;
        _time = time;
        _logger = logger;
        _panelNotifier = panelNotifier ?? NoOpPanelNotifier.Instance;
    }

    public Task<IssueResult> IssueAsync(
        Guid stationId,
        CommandType type,
        CommandPayload? payload,
        Actor actor,
        CancellationToken cancellationToken = default)
        => IssueInternalAsync(stationId, type, payload, actor, issuedBySessionService: false, via: null, cancellationToken);

    Task<IssueResult> ICommandService.IssueAsync(
        Guid stationId,
        CommandType type,
        CommandPayload? payload,
        Actor actor,
        bool issuedBySessionService,
        CancellationToken cancellationToken)
        => IssueInternalAsync(stationId, type, payload, actor, issuedBySessionService, via: null, cancellationToken);

    Task<IssueResult> ICommandService.IssueAsync(
        Guid stationId,
        CommandType type,
        CommandPayload? payload,
        Actor actor,
        bool issuedBySessionService,
        string? via,
        CancellationToken cancellationToken)
        => IssueInternalAsync(stationId, type, payload, actor, issuedBySessionService, via, cancellationToken);

    private async Task<IssueResult> IssueInternalAsync(
        Guid stationId,
        CommandType type,
        CommandPayload? payload,
        Actor actor,
        bool issuedBySessionService,
        string? via,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (!Enum.IsDefined(type))
        {
            return IssueResult.Invalid("Tipo di comando non valido.");
        }

        if (IsSessionServiceCommand(type) && !issuedBySessionService)
        {
            return IssueResult.Invalid("Il comando puo' essere emesso solo dal servizio di sessione.");
        }

        var payloadError = ValidatePayload(type, payload);
        if (payloadError is not null)
        {
            return IssueResult.Invalid(payloadError);
        }

        var station = await _db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => new { s.Id, s.Number, s.CurrentState })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (station is null)
        {
            return IssueResult.StationNotFound();
        }

        if (!issuedBySessionService && !IsStateAllowedForIssue(type, station.CurrentState))
        {
            return IssueResult.TransitionNotAllowed(station.CurrentState);
        }

        // Q26 / D-28: Lock in AccessRequested equivale ad AccessRejected, consentito solo alle fonti ammesse (Operator).
        if (!issuedBySessionService
            && type == CommandType.Lock
            && station.CurrentState == StationState.AccessRequested
            && !StationStateMachine.Apply(StationState.AccessRequested, StationTrigger.AccessRejected, actor.Type).IsSuccess)
        {
            return IssueResult.TransitionNotAllowed(station.CurrentState);
        }

        // Piano 076 (I-3, SC-06, SC-10): il salto del controllo dei reindirizzamenti vale solo se l'ultimo avviso
        // CleanupFailed della postazione (riconosciuto o no) riporta profile-redirected.
        var skipRedirectionCheck = type == CommandType.RetryCleanup && payload is RetryCleanupPayload { SkipRedirectionCheck: true };
        Guid? lastCleanupFailedAlertId = null;
        if (skipRedirectionCheck)
        {
            lastCleanupFailedAlertId = await FindLastProfileRedirectedAlertAsync(stationId, cancellationToken).ConfigureAwait(false);
            if (lastCleanupFailedAlertId is null)
            {
                return IssueResult.PreconditionFailed(SkipNotApplicableReason);
            }
        }

        var now = _time.GetUtcNow();
        var expiresAt = now + _options.Value.GetExpiry(type);
        var commandId = Guid.CreateVersion7(now);

        // Serializzazione esplicita con il tipo base CommandPayload per preservare il discriminatore polimorfico "kind".
        var payloadJson = payload is null
            ? null
            : JsonSerializer.Serialize<CommandPayload>(payload, JsonDefaults.Options);

        var command = new Command
        {
            Id = commandId,
            StationId = stationId,
            Type = type,
            PayloadJson = payloadJson,
            IssuedAt = now,
            ExpiresAt = expiresAt,
            IssuedBy = actor.Type == ActorType.Operator ? actor.Id : null,
            Status = CommandStatus.Pending,
        };
        _db.Commands.Add(command);

        _db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.CreateVersion7(now),
            OccurredAt = now,
            ActorType = actor.Type,
            ActorId = actor.Id,
            Action = AuditActions.CommandIssued,
            TargetType = "Command",
            TargetId = commandId.ToString(),
            DetailsJson = skipRedirectionCheck
                ? JsonDefaults.Serialize(new
                {
                    stationId,
                    stationNumber = station.Number,
                    type = type.ToString(),
                    expiresAt,
                    via,
                    skipRedirectionCheck = true,
                })
                : JsonDefaults.Serialize(new
                {
                    stationId,
                    stationNumber = station.Number,
                    type = type.ToString(),
                    expiresAt,
                    via,
                }),
        });

        if (skipRedirectionCheck)
        {
            // Req: NF-06, SC-10 - piano 076, par. 5.4: stessa unita' di lavoro del comando; nessun dato del cliente.
            _db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.CreateVersion7(now),
                OccurredAt = now,
                ActorType = actor.Type,
                ActorId = actor.Id,
                Action = AuditActions.RetryCleanupRedirectionCheckSkipped,
                TargetType = "Station",
                TargetId = stationId.ToString(),
                DetailsJson = JsonDefaults.Serialize(new
                {
                    stationId,
                    stationNumber = station.Number,
                    commandId,
                    lastCleanupFailedAlertId,
                }),
            });
        }

        // Se il chiamante ha gia' una transazione aperta (piano 012), non salva e non invia prima del commit.
        if (_db.Database.CurrentTransaction is not null)
        {
            return IssueResult.Issued(commandId);
        }

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        CommandsLog.CommandIssued(_logger, station.Number, commandId, type, expiresAt);

        var finalStatus = CommandStatus.Pending;
        if (_presence.Get(stationId).Connectivity == ConnectivityState.Online)
        {
            var envelope = new CommandEnvelope(commandId, type, payload, now, expiresAt);
            if (await _dispatcher.TrySendAsync(stationId, envelope, cancellationToken).ConfigureAwait(false))
            {
                await MarkDeliveredAsync([commandId], cancellationToken).ConfigureAwait(false);
                finalStatus = CommandStatus.Delivered;
            }
        }

        await _panelNotifier.NotifyCommandStatusChangedAsync(
            new CommandStatusView(commandId, stationId, type, finalStatus, now, expiresAt, null, null),
            cancellationToken).ConfigureAwait(false);

        return IssueResult.Issued(commandId);
    }

    async Task<bool> ICommandService.TryDispatchAsync(Guid commandId, CancellationToken cancellationToken)
    {
        var command = await _db.Commands.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == commandId, cancellationToken)
            .ConfigureAwait(false);
        if (command is null
            || (command.Status != CommandStatus.Pending && command.Status != CommandStatus.Delivered)
            || command.ExpiresAt <= _time.GetUtcNow()
            || _presence.Get(command.StationId).Connectivity != ConnectivityState.Online)
        {
            return false;
        }

        var envelope = ToEnvelope(command);
        if (!await _dispatcher.TrySendAsync(command.StationId, envelope, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await MarkDeliveredAsync([command.Id], cancellationToken).ConfigureAwait(false);
        await _panelNotifier.NotifyCommandStatusChangedAsync(
            new CommandStatusView(command.Id, command.StationId, command.Type, CommandStatus.Delivered, command.IssuedAt, command.ExpiresAt, null, null),
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<CommandEnvelope>> GetDeliverableAsync(
        Guid stationId,
        CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var commands = await _db.Commands.AsNoTracking()
            .Where(c => c.StationId == stationId
                && (c.Status == CommandStatus.Pending || c.Status == CommandStatus.Delivered)
                && c.ExpiresAt > now)
            .OrderBy(c => c.IssuedAt)
            .ThenBy(c => c.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return commands.Select(ToEnvelope).ToList();
    }

    public async Task MarkDeliveredAsync(
        IReadOnlyCollection<Guid> commandIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commandIds);
        if (commandIds.Count == 0)
        {
            return;
        }

        // Aggiornamento condizionale atomico: non sovrascrive mai uno stato gia' finale arrivato nel frattempo.
        // Piano 056 (Q95 = A): DeliveredAt registra la prima consegna riuscita e non cambia alle riconsegne.
        // Req: NF-06, TR-04, AG-03
        var now = _time.GetUtcNow();
        await _db.Commands
            .Where(c => commandIds.Contains(c.Id)
                && (c.Status == CommandStatus.Pending
                    || (c.Status == CommandStatus.Delivered && c.DeliveredAt == null)))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(c => c.Status, CommandStatus.Delivered)
                    .SetProperty(c => c.DeliveredAt, c => c.DeliveredAt ?? now),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<CompleteOutcome> CompleteAsync(
        Guid stationId,
        CommandResultMessage result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!Enum.IsDefined(result.Outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(result), result.Outcome, "Esito del comando non valido.");
        }

        var command = await _db.Commands.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == result.CommandId, cancellationToken)
            .ConfigureAwait(false);

        if (command is null || command.StationId != stationId)
        {
            var nowForeign = _time.GetUtcNow();
            var auditLimit = _options.Value.ForeignResultAuditLimit;
            var decision = _foreignLimiter.TryAcquire(stationId, nowForeign, auditLimit.PermitLimit, auditLimit.WindowSeconds);
            if (!decision.Allowed)
            {
                // Piano 030, par. 5.2: oltre il limite nessuna riga di audit ne' log per messaggio, un solo riepilogo per finestra.
                if (decision.FirstRejection)
                {
                    CommandsLog.CommandResultForeignSuppressed(_logger, stationId, auditLimit.PermitLimit, auditLimit.WindowSeconds);
                }

                return CompleteOutcome.Foreign;
            }

            CommandsLog.CommandResultForeign(_logger, stationId, result.CommandId, command?.StationId);
            _db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.CreateVersion7(nowForeign),
                OccurredAt = nowForeign,
                ActorType = ActorType.Agent,
                ActorId = stationId,
                Action = AuditActions.CommandResultForeign,
                TargetType = "Command",
                TargetId = result.CommandId.ToString(),
                DetailsJson = JsonDefaults.Serialize(new
                {
                    reportingStationId = stationId,
                    commandExists = command is not null,
                    ownerStationId = command?.StationId,
                }),
            });
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return CompleteOutcome.Foreign;
        }

        if (IsFinalStatus(command.Status))
        {
            return CompleteOutcome.AlreadyFinal;
        }

        var now = _time.GetUtcNow();
        var newStatus = MapOutcomeToStatus(result.Outcome);
        var sanitizedError = SanitizeErrorCode(result.ErrorCode);

        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var updated = await _db.Commands
            .Where(c => c.Id == command.Id
                && (c.Status == CommandStatus.Pending || c.Status == CommandStatus.Delivered))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(c => c.Status, newStatus)
                    .SetProperty(c => c.CompletedAt, now)
                    .SetProperty(c => c.ErrorCode, sanitizedError),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated == 0)
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return CompleteOutcome.AlreadyFinal;
        }

        _db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.CreateVersion7(now),
            OccurredAt = now,
            ActorType = ActorType.Agent,
            ActorId = stationId,
            Action = AuditActions.CommandCompleted,
            TargetType = "Command",
            TargetId = command.Id.ToString(),
            DetailsJson = JsonDefaults.Serialize(new
            {
                stationId,
                type = command.Type.ToString(),
                outcome = result.Outcome.ToString(),
                errorCode = sanitizedError,
            }),
        });

        var stateAffected = false;
        AccessRequestResolutionView? lockRejectedRequest = null;
        if (result.Outcome == CommandOutcome.Succeeded)
        {
            var issuer = command.IssuedBy is { } operatorId
                ? Actor.Operator(operatorId)
                : Actor.System;
            (stateAffected, lockRejectedRequest) = await ApplySuccessEffectAsync(stationId, command.Type, issuer, cancellationToken).ConfigureAwait(false);
        }

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

        CommandsLog.CommandCompleted(_logger, stationId, command.Id, command.Type, result.Outcome, sanitizedError);
        await _panelNotifier.NotifyCommandStatusChangedAsync(
            new CommandStatusView(command.Id, stationId, command.Type, newStatus, command.IssuedAt, command.ExpiresAt, now, sanitizedError),
            cancellationToken).ConfigureAwait(false);
        if (lockRejectedRequest is not null)
        {
            await _panelNotifier.NotifyAccessRequestResolvedAsync(lockRejectedRequest, cancellationToken).ConfigureAwait(false);
        }

        if (stateAffected)
        {
            await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
        }

        return CompleteOutcome.Completed;
    }

    public async Task<int> ExpireDueAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var due = await _db.Commands.AsNoTracking()
            .Where(c => (c.Status == CommandStatus.Pending || c.Status == CommandStatus.Delivered)
                && c.ExpiresAt <= now)
            .OrderBy(c => c.ExpiresAt)
            .ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.StationId, c.Type, c.IssuedAt, c.ExpiresAt })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (due.Count == 0)
        {
            return 0;
        }

        var expiredCount = 0;
        var expiredNotifications = new List<CommandStatusView>(due.Count);
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        foreach (var command in due)
        {
            var updated = await _db.Commands
                .Where(c => c.Id == command.Id
                    && (c.Status == CommandStatus.Pending || c.Status == CommandStatus.Delivered))
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(c => c.Status, CommandStatus.Expired)
                        .SetProperty(c => c.CompletedAt, now),
                    cancellationToken)
                .ConfigureAwait(false);

            if (updated == 0)
            {
                continue;
            }

            _db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.CreateVersion7(now),
                OccurredAt = now,
                ActorType = ActorType.System,
                ActorId = null,
                Action = AuditActions.CommandExpired,
                TargetType = "Command",
                TargetId = command.Id.ToString(),
                DetailsJson = JsonDefaults.Serialize(new
                {
                    stationId = command.StationId,
                    type = command.Type.ToString(),
                    issuedAt = command.IssuedAt,
                    expiresAt = command.ExpiresAt,
                }),
            });
            expiredCount++;
            expiredNotifications.Add(new CommandStatusView(
                command.Id,
                command.StationId,
                command.Type,
                CommandStatus.Expired,
                command.IssuedAt,
                command.ExpiresAt,
                now,
                null));
        }

        if (expiredCount > 0)
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

        if (expiredCount > 0)
        {
            CommandsLog.CommandsExpired(_logger, expiredCount);
            foreach (var notification in expiredNotifications)
            {
                await _panelNotifier.NotifyCommandStatusChangedAsync(notification, cancellationToken).ConfigureAwait(false);
            }
        }

        return expiredCount;
    }

    private async Task<(bool StateAffected, AccessRequestResolutionView? RejectedRequest)> ApplySuccessEffectAsync(
        Guid stationId,
        CommandType type,
        Actor issuer,
        CancellationToken cancellationToken)
    {
        switch (type)
        {
            case CommandType.Shutdown:
            {
                var r = await _stateService.ApplyAsync(stationId, StationTrigger.Shutdown, issuer, "command:Shutdown", cancellationToken)
                    .ConfigureAwait(false);
                return (r.IsSuccess, null);
            }

            case CommandType.RetryCleanup:
            {
                var r = await _stateService.ApplyAsync(stationId, StationTrigger.RetryCleanup, issuer, "command:RetryCleanup", cancellationToken)
                    .ConfigureAwait(false);
                return (r.IsSuccess, null);
            }

            case CommandType.EnterMaintenance:
            {
                // Par. 5.3: trigger EnterMaintenance se in Ready/Blocked; da Off lo stato cambia con BootCompletedMaintenance.
                // Se nel frattempo la postazione e' passata in uno stato incompatibile (es. SessionOpen), ApplyAsync la rifiuta e la registra.
                var currentState = await _db.Stations.AsNoTracking()
                    .Where(s => s.Id == stationId)
                    .Select(s => (StationState?)s.CurrentState)
                    .SingleOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (currentState is not (null or StationState.Off or StationState.Maintenance))
                {
                    var r = await _stateService.ApplyAsync(stationId, StationTrigger.EnterMaintenance, issuer, "command:EnterMaintenance", cancellationToken)
                        .ConfigureAwait(false);
                    return (r.IsSuccess, null);
                }

                return (false, null);
            }

            case CommandType.Lock:
            {
                // Q26 / D-28: in AccessRequested equivale a rifiutare la richiesta (-> Ready e chiude la AccessRequest Pending);
                // in Ready nessun cambio di stato.
                var station = await _db.Stations.AsNoTracking()
                    .Where(s => s.Id == stationId)
                    .Select(s => new { s.Number, s.CurrentState })
                    .SingleOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (station?.CurrentState == StationState.AccessRequested)
                {
                    var transition = await _stateService
                        .ApplyAsync(stationId, StationTrigger.AccessRejected, issuer, "command:Lock", cancellationToken)
                        .ConfigureAwait(false);
                    if (transition.IsSuccess)
                    {
                        var pending = await _db.AccessRequests
                            .SingleOrDefaultAsync(
                                r => r.StationId == stationId && r.Status == AccessRequestStatus.Pending,
                                cancellationToken)
                            .ConfigureAwait(false);
                        AccessRequestResolutionView? resolution = null;
                        if (pending is not null)
                        {
                            var now = _time.GetUtcNow();
                            pending.Status = AccessRequestStatus.Rejected;
                            pending.HandledBy = issuer.Id;
                            pending.HandledAt = now;

                            _db.AuditEntries.Add(new AuditEntry
                            {
                                Id = Guid.CreateVersion7(now),
                                OccurredAt = now,
                                ActorType = issuer.Type,
                                ActorId = issuer.Id,
                                Action = AuditActions.AccessRequestRejected,
                                TargetType = "AccessRequest",
                                TargetId = pending.Id.ToString(),
                                DetailsJson = JsonDefaults.Serialize(new
                                {
                                    stationId,
                                    stationNumber = station.Number,
                                    via = "command:Lock",
                                }),
                            });
                            resolution = new AccessRequestResolutionView(
                                pending.Id,
                                stationId,
                                station.Number,
                                AccessRequestStatus.Rejected,
                                issuer.Id,
                                now,
                                null);
                        }

                        return (true, resolution);
                    }
                }

                return (false, null);
            }

            default:
                return (false, null);
        }
    }

    /// <summary>Id dell'ultimo avviso <c>CleanupFailed</c> della postazione se il suo <c>errorCode</c> e'
    /// <c>profile-redirected</c>; altrimenti (nessun avviso o codice diverso) <c>null</c>. Piano 076, par. 5.3.</summary>
    private async Task<Guid?> FindLastProfileRedirectedAlertAsync(Guid stationId, CancellationToken cancellationToken)
    {
        var last = await _db.Alerts.AsNoTracking()
            .Where(a => a.StationId == stationId && a.Type == AlertType.CleanupFailed)
            .OrderByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.Id)
            .Select(a => new { a.Id, a.DetailsJson })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (last?.DetailsJson is null)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(last.DetailsJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("errorCode", out var code)
                && code.ValueKind == JsonValueKind.String
                && string.Equals(code.GetString(), ProfileRedirectedErrorCode, StringComparison.Ordinal)
                ? last.Id
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsSessionServiceCommand(CommandType type) => type is
        CommandType.GrantAccess
        or CommandType.DenyAccess
        or CommandType.OpenSession
        or CommandType.EndSession
        or CommandType.PauseSession
        or CommandType.ResumeSession
        or CommandType.BeginCleanup;

    private static string? ValidatePayload(CommandType type, CommandPayload? payload)
    {
        switch (type)
        {
            case CommandType.Shutdown:
            case CommandType.Restart:
            case CommandType.EnterMaintenance:
            case CommandType.ExitMaintenance:
            case CommandType.Lock:
                return payload is null ? null : $"Il comando {type} non accetta un payload.";

            case CommandType.RetryCleanup:
                // Piano 076, par. 5.3: nessun payload (controllo attivo) o RetryCleanupPayload con salto; una sola forma per
                // "controllo attivo", quindi RetryCleanupPayload(false) e' invalido.
                return payload is null or RetryCleanupPayload { SkipRedirectionCheck: true }
                    ? null
                    : "RetryCleanup accetta solo nessun payload o un RetryCleanupPayload con SkipRedirectionCheck = true.";

            case CommandType.ShowMessage:
                if (payload is not ShowMessagePayload message)
                {
                    return "ShowMessage richiede un ShowMessagePayload.";
                }

                if (string.IsNullOrWhiteSpace(message.Text) || message.Text.Length > MaxMessageLength)
                {
                    return $"Il testo di ShowMessage deve avere tra 1 e {MaxMessageLength} caratteri.";
                }

                foreach (var c in message.Text)
                {
                    if (char.IsControl(c))
                    {
                        return "Il testo di ShowMessage non puo' contenere caratteri di controllo.";
                    }
                }

                return null;

            case CommandType.CloseApp:
                return payload is CloseAppPayload close && close.CatalogItemId != Guid.Empty
                    ? null
                    : "CloseApp richiede un CloseAppPayload con CatalogItemId valido.";

            case CommandType.GrantAccess:
                return payload is GrantAccessPayload grant
                    && grant.AccessRequestId != Guid.Empty
                    && grant.SessionId != Guid.Empty
                    ? null
                    : "GrantAccess richiede un GrantAccessPayload valido.";

            case CommandType.DenyAccess:
                return payload is DenyAccessPayload deny
                    && deny.AccessRequestId != Guid.Empty
                    && Enum.IsDefined(deny.Reason)
                    ? null
                    : "DenyAccess richiede un DenyAccessPayload valido.";

            case CommandType.OpenSession:
            case CommandType.EndSession:
            case CommandType.PauseSession:
            case CommandType.ResumeSession:
            case CommandType.BeginCleanup:
                return payload is SessionPayload session && session.SessionId != Guid.Empty
                    ? null
                    : $"{type} richiede un SessionPayload con SessionId valido.";

            default:
                return "Tipo di comando non valido.";
        }
    }

    private static bool IsStateAllowedForIssue(CommandType type, StationState state) => type switch
    {
        CommandType.Shutdown or CommandType.Restart => StationStateMachine.Apply(state, StationTrigger.Shutdown).IsSuccess,
        CommandType.EnterMaintenance => state is StationState.Ready or StationState.Blocked or StationState.Off,
        CommandType.RetryCleanup => state == StationState.Blocked,
        CommandType.ExitMaintenance => state == StationState.Maintenance,
        CommandType.ShowMessage => state != StationState.Off,
        CommandType.CloseApp => state is StationState.SessionOpen or StationState.InGame or StationState.Maintenance,
        CommandType.Lock => state is StationState.Ready or StationState.AccessRequested,
        _ => false,
    };

    private static bool IsFinalStatus(CommandStatus status) => status is
        CommandStatus.Succeeded
        or CommandStatus.Failed
        or CommandStatus.Rejected
        or CommandStatus.Expired;

    private static CommandStatus MapOutcomeToStatus(CommandOutcome outcome) => outcome switch
    {
        CommandOutcome.Succeeded => CommandStatus.Succeeded,
        CommandOutcome.Failed => CommandStatus.Failed,
        CommandOutcome.Rejected => CommandStatus.Rejected,
        CommandOutcome.Expired => CommandStatus.Expired,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Esito del comando non valido."),
    };

    /// <summary>Par. 5.6: <c>ErrorCode</c> &lt;= 64 caratteri in <c>[A-Za-z0-9_.-]</c>, altrimenti <c>"invalid"</c>.</summary>
    internal static string? SanitizeErrorCode(string? errorCode)
    {
        if (errorCode is null)
        {
            return null;
        }

        if (errorCode.Length is 0 or > MaxErrorCodeLength)
        {
            return "invalid";
        }

        foreach (var c in errorCode)
        {
            var allowed = (c >= 'A' && c <= 'Z')
                || (c >= 'a' && c <= 'z')
                || (c >= '0' && c <= '9')
                || c is '_' or '.' or '-';
            if (!allowed)
            {
                return "invalid";
            }
        }

        return errorCode;
    }

    private static CommandEnvelope ToEnvelope(Command command)
    {
        var payload = command.PayloadJson is null
            ? null
            : JsonSerializer.Deserialize<CommandPayload>(command.PayloadJson, JsonDefaults.Options);
        return new CommandEnvelope(command.Id, command.Type, payload, command.IssuedAt, command.ExpiresAt);
    }
}
