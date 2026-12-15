using Microsoft.Extensions.Logging;
using Underdome.Agent.Hosting;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Agent.Lifecycle;

/// <summary>Esito di una transizione locale.</summary>
internal readonly record struct LocalTransitionResult(bool IsSuccess, LocalStationState State, TransitionError? Error);

/// <summary>Esito di un allineamento a un comando gia' applicato dal server (piano 038, par. 5.2 famiglia A).</summary>
/// <param name="State">Stato salvato.</param>
/// <param name="Forced">Vero se la macchina a stati locale rifiutava il trigger e si e' adottato lo stato atteso.</param>
internal readonly record struct LocalAlignResult(LocalStationState State, bool Forced);

/// <summary>Cambio dello stato locale (per pipe 041 e processi 044).</summary>
internal sealed class LocalStateChangedEventArgs(LocalStationState previous, LocalStationState current) : EventArgs
{
    public LocalStationState Previous { get; } = previous;

    public LocalStationState Current { get; } = current;
}

/// <summary>
/// Unico punto che cambia lo stato locale (piano 037, par. 5.1): le transizioni passano da
/// <see cref="StationStateMachine"/> e si salvano nel journal; una transizione rifiutata non cambia nulla.
/// </summary>
// Req: AG-02, TR-04, CV-02
internal interface ILocalStateStore
{
    event EventHandler<LocalStateChangedEventArgs>? StateChanged;

    Task<LocalStationState> GetAsync(CancellationToken cancellationToken);

    /// <summary>Applica il trigger con la fonte indicata; <paramref name="update"/> cambia gli altri campi solo se riesce.</summary>
    Task<LocalTransitionResult> ApplyAsync(
        StationTrigger trigger,
        ActorType source,
        Func<LocalStationState, LocalStationState>? update,
        CancellationToken cancellationToken);

    /// <summary>Come <see cref="ApplyAsync(StationTrigger, ActorType, Func{LocalStationState, LocalStationState}?, CancellationToken)"/>;
    /// se riesce salva anche l'esito del comando nella stessa transazione (piano 038, par. 5.1 punto 6).</summary>
    Task<LocalTransitionResult> ApplyAsync(
        StationTrigger trigger,
        ActorType source,
        Func<LocalStationState, LocalStationState>? update,
        CommandOutcomeRecord? outcome,
        CancellationToken cancellationToken);

    /// <summary>
    /// Allineamento a un comando che il server ha gia' applicato (piano 038, par. 5.2 famiglia A): prova il trigger; se la
    /// macchina a stati locale lo rifiuta adotta comunque <paramref name="expected"/>, con un avviso nel log (il server e'
    /// l'autorita'). L'esito del comando, se c'e', e' salvato nella stessa transazione.
    /// </summary>
    Task<LocalAlignResult> AlignAsync(
        StationTrigger trigger,
        ActorType source,
        StationState expected,
        Func<LocalStationState, LocalStationState>? update,
        CommandOutcomeRecord? outcome,
        CancellationToken cancellationToken);

    /// <summary>Cambia i campi della sessione senza cambiare stato.</summary>
    Task<LocalStationState> UpdateAsync(Func<LocalStationState, LocalStationState> update, CancellationToken cancellationToken);

    /// <summary>Come <see cref="UpdateAsync(Func{LocalStationState, LocalStationState}, CancellationToken)"/>, con l'esito del
    /// comando nella stessa transazione.</summary>
    Task<LocalStationState> UpdateAsync(
        Func<LocalStationState, LocalStationState> update,
        CommandOutcomeRecord? outcome,
        CancellationToken cancellationToken);

    /// <summary>Allineamento all'autorita' del server dopo <c>Hello</c>.</summary>
    Task<LocalStationState> AdoptServerStateAsync(StationState state, SessionView? session, CancellationToken cancellationToken);

    /// <summary>Solo per la sequenza di avvio e per il ripristino dopo uno spegnimento fallito (piano 045): porta lo stato in
    /// <paramref name="state"/> anche se la macchina a stati locale non lo ammetterebbe, con un avviso.</summary>
    Task<LocalStationState> ForceAsync(StationState state, StationTrigger reason, CancellationToken cancellationToken);
}

/// <inheritdoc cref="ILocalStateStore"/>
internal sealed class LocalStateStore : ILocalStateStore, IDisposable
{
    private readonly IAgentJournal _journal;
    private readonly IAgentClock _clock;
    private readonly ILogger<LocalStateStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LocalStationState? _current;

    public LocalStateStore(IAgentJournal journal, IAgentClock clock, ILogger<LocalStateStore> logger)
    {
        _journal = journal;
        _clock = clock;
        _logger = logger;
    }

    public event EventHandler<LocalStateChangedEventArgs>? StateChanged;

    public async Task<LocalStationState> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<LocalTransitionResult> ApplyAsync(
        StationTrigger trigger,
        ActorType source,
        Func<LocalStationState, LocalStationState>? update,
        CancellationToken cancellationToken) =>
        ApplyAsync(trigger, source, update, null, cancellationToken);

    public async Task<LocalTransitionResult> ApplyAsync(
        StationTrigger trigger,
        ActorType source,
        Func<LocalStationState, LocalStationState>? update,
        CommandOutcomeRecord? outcome,
        CancellationToken cancellationToken)
    {
        LocalStationState previous;
        LocalStationState next;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            previous = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var result = StationStateMachine.Apply(previous.State, trigger, source);
            if (!result.IsSuccess)
            {
                AgentLog.LocalTransitionRejected(_logger, previous.State, trigger, result.Error);
                return new LocalTransitionResult(false, previous, result.Error);
            }

            next = (update?.Invoke(previous) ?? previous) with { State = result.State, UpdatedAt = _clock.UtcNow };
            await SaveAsync(next, outcome, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        AgentLog.LocalStateChanged(_logger, previous.State, next.State, trigger);
        StateChanged?.Invoke(this, new LocalStateChangedEventArgs(previous, next));
        return new LocalTransitionResult(true, next, null);
    }

    public async Task<LocalAlignResult> AlignAsync(
        StationTrigger trigger,
        ActorType source,
        StationState expected,
        Func<LocalStationState, LocalStationState>? update,
        CommandOutcomeRecord? outcome,
        CancellationToken cancellationToken)
    {
        LocalStationState previous;
        LocalStationState next;
        bool forced;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            previous = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var result = StationStateMachine.Apply(previous.State, trigger, source);
            var target = result.IsSuccess ? result.State : expected;
            forced = !result.IsSuccess && previous.State != expected;
            next = (update?.Invoke(previous) ?? previous) with { State = target, UpdatedAt = _clock.UtcNow };
            await SaveAsync(next, outcome, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        if (forced)
        {
            // Il server e' l'autorita': lo stato locale si allinea anche se la macchina a stati locale non lo ammette.
            AgentLog.CommandStateForced(_logger, previous.State, trigger, next.State);
        }

        if (previous.State != next.State)
        {
            AgentLog.LocalStateChanged(_logger, previous.State, next.State, trigger);
        }

        StateChanged?.Invoke(this, new LocalStateChangedEventArgs(previous, next));
        return new LocalAlignResult(next, forced);
    }

    public Task<LocalStationState> UpdateAsync(Func<LocalStationState, LocalStationState> update, CancellationToken cancellationToken) =>
        UpdateAsync(update, null, cancellationToken);

    public async Task<LocalStationState> UpdateAsync(
        Func<LocalStationState, LocalStationState> update,
        CommandOutcomeRecord? outcome,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        LocalStationState previous;
        LocalStationState next;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            previous = await LoadAsync(cancellationToken).ConfigureAwait(false);

            // Lo stato si cambia solo con un trigger: qui restano invariati.
            next = update(previous) with { State = previous.State, UpdatedAt = _clock.UtcNow };
            await SaveAsync(next, outcome, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        StateChanged?.Invoke(this, new LocalStateChangedEventArgs(previous, next));
        return next;
    }

    public async Task<LocalStationState> AdoptServerStateAsync(StationState state, SessionView? session, CancellationToken cancellationToken)
    {
        LocalStationState previous;
        LocalStationState next;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            previous = await LoadAsync(cancellationToken).ConfigureAwait(false);
            next = WithSession(previous, session is { Status: SessionStatusView.Open } ? session : null) with
            {
                State = state,
                UpdatedAt = _clock.UtcNow,
            };
            await SaveAsync(next, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        AgentLog.ServerStateAdopted(_logger, previous.State, next.State, next.OpenSessionId);
        StateChanged?.Invoke(this, new LocalStateChangedEventArgs(previous, next));
        return next;
    }

    public async Task<LocalStationState> ForceAsync(StationState state, StationTrigger reason, CancellationToken cancellationToken)
    {
        LocalStationState previous;
        LocalStationState next;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            previous = await LoadAsync(cancellationToken).ConfigureAwait(false);
            next = previous with { State = state, UpdatedAt = _clock.UtcNow };
            await SaveAsync(next, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        AgentLog.LocalTransitionRejected(_logger, previous.State, reason, TransitionError.NotAllowed);
        AgentLog.LocalStateChanged(_logger, previous.State, next.State, reason);
        StateChanged?.Invoke(this, new LocalStateChangedEventArgs(previous, next));
        return next;
    }

    /// <summary>Campi della sessione presi da una vista del server (o azzerati se non c'e' sessione aperta).</summary>
    internal static LocalStationState WithSession(LocalStationState state, SessionView? session) =>
        session is null
            ? state with { OpenSessionId = null, SessionOpenedAt = null, TimeStartedAt = null, IsPaused = false }
            : state with
            {
                OpenSessionId = session.SessionId,
                SessionOpenedAt = session.OpenedAt,
                TimeStartedAt = session.TimeStartedAt,
                IsPaused = session.IsPaused,
            };

    public void Dispose() => _gate.Dispose();

    private async Task<LocalStationState> LoadAsync(CancellationToken cancellationToken) =>
        _current ??= await _journal.GetStateAsync(cancellationToken).ConfigureAwait(false);

    private Task SaveAsync(LocalStationState state, CancellationToken cancellationToken) => SaveAsync(state, null, cancellationToken);

    private async Task SaveAsync(LocalStationState state, CommandOutcomeRecord? outcome, CancellationToken cancellationToken)
    {
        await _journal.SaveStateAsync(state, outcome, cancellationToken).ConfigureAwait(false);
        _current = state;
    }
}
