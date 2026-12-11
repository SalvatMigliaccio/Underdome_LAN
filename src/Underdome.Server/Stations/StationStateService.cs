using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Commands;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Stations;

/// <summary>Motivo del rifiuto di una transizione sul server (piano 011, par. 5.1).</summary>
// Req: CV-01
public enum StationTransitionError
{
    NotAllowed,
    SourceNotAllowed,
    StationNotFound,
    ConcurrencyConflict,
}

/// <summary>Esito di <see cref="IStationStateService.ApplyAsync"/>: mai eccezioni per i casi previsti.</summary>
// Req: CV-01
public readonly record struct StationTransitionResult(
    bool IsSuccess,
    StationState? State,
    StationTransitionError? Error)
{
    public static StationTransitionResult Success(StationState state) => new(true, state, null);

    public static StationTransitionResult Rejected(StationState current, TransitionError error) =>
        new(false, current, error switch
        {
            TransitionError.NotAllowed => StationTransitionError.NotAllowed,
            TransitionError.SourceNotAllowed => StationTransitionError.SourceNotAllowed,
            _ => StationTransitionError.NotAllowed,
        });

    public static StationTransitionResult NotFound() => new(false, null, StationTransitionError.StationNotFound);

    public static StationTransitionResult ConcurrencyConflict(StationState? current = null) =>
        new(false, current, StationTransitionError.ConcurrencyConflict);
}

/// <summary>Unica autorita' che modifica <c>Stations.CurrentState</c> nel codice applicativo (piano 011, par. 5.1 e 8).</summary>
// Req: CV-01, NF-06
public interface IStationStateService
{
    Task<StationTransitionResult> ApplyAsync(
        Guid stationId,
        StationTrigger trigger,
        Actor actor,
        string? reason = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Applica le transizioni della postazione tramite <see cref="StationStateMachine"/>, aggiorna stato e
/// <c>StateVersion</c> (concorrenza ottimistica con un tentativo di ripetizione) e registra lo
/// <see cref="StationStateEvent"/> o il rifiuto in <c>AuditEntries</c>.
/// Se il chiamante ha gia' una transazione aperta sul contesto condiviso, non chiama <c>SaveChangesAsync</c>
/// (il salvataggio resta atomico nella transazione del chiamante, piani 012/013).
/// </summary>
// Req: CV-01, NF-06
public sealed class StationStateService : IStationStateService
{
    private const int MaxAttempts = 2;

    private readonly UnderdomeDbContext _db;
    private readonly TimeProvider _time;
    private readonly ILogger<StationStateService> _logger;
    private readonly IPanelNotifier _panelNotifier;

    public StationStateService(
        UnderdomeDbContext db,
        TimeProvider time,
        ILogger<StationStateService> logger,
        IPanelNotifier? panelNotifier = null)
    {
        _db = db;
        _time = time;
        _logger = logger;
        _panelNotifier = panelNotifier ?? NoOpPanelNotifier.Instance;
    }

    public async Task<StationTransitionResult> ApplyAsync(
        Guid stationId,
        StationTrigger trigger,
        Actor actor,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var inOuterTransaction = _db.Database.CurrentTransaction is not null;
        var maxAttempts = inOuterTransaction ? 1 : MaxAttempts;

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var station = await _db.Stations
                .SingleOrDefaultAsync(s => s.Id == stationId, cancellationToken)
                .ConfigureAwait(false);
            if (station is null)
            {
                CommandsLog.StateTransitionStationNotFound(_logger, stationId, trigger);
                return StationTransitionResult.NotFound();
            }

            var currentState = station.CurrentState;
            var domainResult = StationStateMachine.Apply(currentState, trigger, actor.Type);
            if (!domainResult.IsSuccess)
            {
                var error = domainResult.Error!.Value;
                CommandsLog.StateTransitionRejected(_logger, station.Number, currentState, trigger, actor.Type, error);

                var now = _time.GetUtcNow();
                _db.AuditEntries.Add(new AuditEntry
                {
                    Id = Guid.CreateVersion7(now),
                    OccurredAt = now,
                    ActorType = actor.Type,
                    ActorId = actor.Id,
                    Action = AuditActions.StateTransitionRejected,
                    TargetType = "Station",
                    TargetId = stationId.ToString(),
                    DetailsJson = JsonDefaults.Serialize(new
                    {
                        stationNumber = station.Number,
                        state = currentState.ToString(),
                        trigger = trigger.ToString(),
                        source = actor.Type.ToString(),
                        error = error.ToString(),
                        reason,
                    }),
                });

                if (!inOuterTransaction)
                {
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }

                return StationTransitionResult.Rejected(currentState, error);
            }

            // Par. 5.1: Paused/Resumed sono eventi di sessione (piano 012), non cambi di stato:
            // valida con StationStateMachine e basta, senza StationStateEvent ne' modifica allo stato.
            if (trigger is StationTrigger.Paused or StationTrigger.Resumed)
            {
                return StationTransitionResult.Success(domainResult.State);
            }

            var occurredAt = _time.GetUtcNow();
            station.CurrentState = domainResult.State;
            station.StateVersion++;

            var stateEvent = new StationStateEvent
            {
                Id = Guid.CreateVersion7(occurredAt),
                StationId = stationId,
                FromState = currentState,
                ToState = domainResult.State,
                Trigger = trigger,
                OccurredAt = occurredAt,
                ActorType = actor.Type,
                ActorId = actor.Id,
                Reason = reason,
            };
            _db.StationStateEvents.Add(stateEvent);

            if (inOuterTransaction)
            {
                CommandsLog.StateTransitionApplied(_logger, station.Number, currentState, domainResult.State, trigger, actor.Type);
                return StationTransitionResult.Success(domainResult.State);
            }

            try
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                CommandsLog.StateTransitionApplied(_logger, station.Number, currentState, domainResult.State, trigger, actor.Type);
                await _panelNotifier.NotifyStationChangedAsync(stationId, cancellationToken).ConfigureAwait(false);
                return StationTransitionResult.Success(domainResult.State);
            }
            catch (DbUpdateConcurrencyException)
            {
                _db.Entry(stateEvent).State = EntityState.Detached;
                await _db.Entry(station).ReloadAsync(cancellationToken).ConfigureAwait(false);

                if (attempt == maxAttempts - 1)
                {
                    var latestState = _db.Entry(station).State == EntityState.Detached
                        ? (StationState?)null
                        : station.CurrentState;
                    CommandsLog.StateTransitionConcurrencyConflict(_logger, station.Number, trigger, actor.Type);
                    return StationTransitionResult.ConcurrencyConflict(latestState);
                }
            }
        }

        return StationTransitionResult.ConcurrencyConflict();
    }
}
