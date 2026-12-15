using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Agent.Lifecycle;

/// <summary>Fine della sequenza di avvio: prima i comandi non si eseguono (piano 037, par. 5.6).</summary>
internal interface IBootState
{
    bool IsCompleted { get; }

    Task Completion { get; }
}

/// <summary>Stato dell'avvio condiviso (separato da <see cref="BootSequence"/> per non creare dipendenze circolari).</summary>
internal sealed class BootState : IBootState
{
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsCompleted => _completion.Task.IsCompleted;

    public Task Completion => _completion.Task;

    public void MarkCompleted() => _completion.TrySetResult();
}

/// <summary>
/// Sequenza di avvio della postazione (piano 037, par. 5.6; D-26, TR-06, CV-02):
/// 1. <c>AgentStarted</c> dopo uno spegnimento ordinato o da <c>Off</c>, altrimenti <c>AgentRestarted</c>;
/// 2. con una sessione aperta e un silenzio oltre la soglia, <c>GapDetected(From = LastAliveAt, To = ora)</c>;
/// 3. attesa del primo <c>Hello</c> (al massimo <c>Agent:Boot:WaitForServerSeconds</c>), poi
///    <see cref="BootDecision.Decide"/> con i dati del server (o del journal se il server non risponde);
/// 4. esito Pulizia → <see cref="ICleanupRunner"/>; mai Pronta senza pulizia riuscita.
/// Un trigger d'avvio rifiutato dal server si riprova una volta con l'altro, poi si adotta lo stato del server.
/// </summary>
// Req: AG-01, D-26, TR-06, CV-02, D-21
internal sealed class BootSequence
{
    private readonly IAgentJournal _journal;
    private readonly ILocalStateStore _state;
    private readonly IServerLink _link;
    private readonly IEventDelivery _delivery;
    private readonly ICleanupRunner _cleanup;
    private readonly IAgentClock _clock;
    private readonly AgentOptions _options;
    private readonly ILogger<BootSequence> _logger;
    private readonly BootState _bootState;

    public BootSequence(
        IAgentJournal journal,
        ILocalStateStore state,
        IServerLink link,
        IEventDelivery delivery,
        ICleanupRunner cleanup,
        IAgentClock clock,
        IOptions<AgentOptions> options,
        BootState bootState,
        ILogger<BootSequence> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _bootState = bootState;
        _journal = journal;
        _state = state;
        _link = link;
        _delivery = delivery;
        _cleanup = cleanup;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    private TimeSpan WaitForServer => TimeSpan.FromSeconds(_options.Boot.WaitForServerSeconds);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RunCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _bootState.MarkCompleted();
        }
    }

    private async Task RunCoreAsync(CancellationToken cancellationToken)
    {
        var local = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        var boot = await _journal.GetBootInfoAsync(cancellationToken).ConfigureAwait(false);
        var now = _clock.UtcNow;

        // 1-2. Trigger d'avvio (D-26).
        var trigger = boot.CleanShutdown || local.State == StationState.Off ? AgentStateTrigger.AgentStarted : AgentStateTrigger.AgentRestarted;
        AgentLog.BootTrigger(_logger, trigger, boot.CleanShutdown);
        await _journal.ClearCleanShutdownAsync(now, cancellationToken).ConfigureAwait(false);
        var bootEvent = await AppendTriggerAsync(trigger, now, cancellationToken).ConfigureAwait(false);
        var applied = await _state.ApplyAsync(ToStationTrigger(trigger), ActorType.Agent, null, cancellationToken).ConfigureAwait(false);
        if (!applied.IsSuccess)
        {
            await _state.ForceAsync(StationState.Booting, ToStationTrigger(trigger), cancellationToken).ConfigureAwait(false);
        }

        // 3. Buco nella sessione (TR-06): silenzio oltre la soglia con una sessione aperta.
        if (local.OpenSessionId is { } sessionId
            && boot.LastAliveAt is { } lastAlive
            && now - lastAlive > TimeSpan.FromSeconds(_options.Journal.GapThresholdSeconds))
        {
            await _journal.AppendEventAsync(AgentEventType.GapDetected, new GapPayload(sessionId, lastAlive, now), now, cancellationToken)
                .ConfigureAwait(false);
            AgentLog.SessionGapDetected(_logger, sessionId, lastAlive, now);
        }

        await _journal.TouchAliveAsync(now, cancellationToken).ConfigureAwait(false);

        // 4. Primo Hello.
        var hello = await _link.WaitForFirstHelloAsync(WaitForServer, cancellationToken).ConfigureAwait(false);
        if (hello is not null)
        {
            var delivery = await _delivery.WaitAsync(bootEvent.Sequence, WaitForServer, cancellationToken).ConfigureAwait(false);
            if (delivery.Status == EventDeliveryStatus.Rejected)
            {
                // 7. Un solo tentativo con l'altro trigger, poi si adotta lo stato del server.
                var retry = trigger == AgentStateTrigger.AgentStarted ? AgentStateTrigger.AgentRestarted : AgentStateTrigger.AgentStarted;
                AgentLog.BootTriggerRetried(_logger, trigger, retry);
                var retryEvent = await AppendTriggerAsync(retry, _clock.UtcNow, cancellationToken).ConfigureAwait(false);
                var retried = await _delivery.WaitAsync(retryEvent.Sequence, WaitForServer, cancellationToken).ConfigureAwait(false);
                if (retried.Status == EventDeliveryStatus.Rejected)
                {
                    var latest = _link.LastHello ?? hello;
                    await _state.AdoptServerStateAsync(latest.ServerState, latest.OpenSession, cancellationToken).ConfigureAwait(false);
                    return;
                }
            }
        }

        // 5. Decisione di fine avvio (D-21, D-26).
        var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        var serverSession = hello?.OpenSession is { Status: SessionStatusView.Open } open ? open : null;
        var maintenanceRequested = hello?.PendingCommands.Any(c => c.Type == CommandType.EnterMaintenance) ?? false;
        // Piano 038, par. 5.4: con una pulizia a meta' (CleanupPending) la sessione e' gia' chiusa sul server: si ripete la pulizia.
        var hasOpenSession = hello is not null ? serverSession is not null : current.OpenSessionId is not null && !current.CleanupPending;
        var timeStarted = hello is not null ? serverSession?.TimeStartedAt is not null : current.TimeStartedAt is not null;
        var decision = BootDecision.Decide(maintenanceRequested, hasOpenSession, timeStarted);
        var decisionTrigger = ToAgentTrigger(decision);

        var completedEvent = await AppendTriggerAsync(decisionTrigger, _clock.UtcNow, cancellationToken).ConfigureAwait(false);
        var result = await _state.ApplyAsync(
            decision,
            ActorType.Agent,
            s =>
            {
                var withSession = hello is not null ? LocalStateStore.WithSession(s, serverSession) : s;
                return withSession with { MaintenanceRequested = maintenanceRequested };
            },
            cancellationToken).ConfigureAwait(false);
        AgentLog.BootCompleted(_logger, decisionTrigger, hello is not null);

        if (hello is not null)
        {
            // I comandi in attesa (es. EnterMaintenance) si eseguono solo dopo che il server ha registrato la fine avvio.
            await _delivery.WaitAsync(completedEvent.Sequence, WaitForServer, cancellationToken).ConfigureAwait(false);
        }

        // 6. Pulizia (CV-02): mai Pronta senza pulizia riuscita.
        if (result.IsSuccess && result.State.State == StationState.Cleaning)
        {
            await _cleanup.RunAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private Task<AgentEvent> AppendTriggerAsync(AgentStateTrigger trigger, DateTimeOffset at, CancellationToken cancellationToken) =>
        _journal.AppendEventAsync(AgentEventType.StateChanged, new StateChangedPayload(trigger), at, cancellationToken);

    internal static StationTrigger ToStationTrigger(AgentStateTrigger trigger) => trigger switch
    {
        AgentStateTrigger.AgentStarted => StationTrigger.AgentStarted,
        AgentStateTrigger.AgentRestarted => StationTrigger.AgentRestarted,
        AgentStateTrigger.BootCompletedNoSession => StationTrigger.BootCompletedNoSession,
        AgentStateTrigger.BootCompletedSessionOpen => StationTrigger.BootCompletedSessionOpen,
        AgentStateTrigger.BootCompletedInGame => StationTrigger.BootCompletedInGame,
        AgentStateTrigger.BootCompletedMaintenance => StationTrigger.BootCompletedMaintenance,
        _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
    };

    internal static AgentStateTrigger ToAgentTrigger(StationTrigger trigger) => trigger switch
    {
        StationTrigger.BootCompletedNoSession => AgentStateTrigger.BootCompletedNoSession,
        StationTrigger.BootCompletedSessionOpen => AgentStateTrigger.BootCompletedSessionOpen,
        StationTrigger.BootCompletedInGame => AgentStateTrigger.BootCompletedInGame,
        StationTrigger.BootCompletedMaintenance => AgentStateTrigger.BootCompletedMaintenance,
        _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
    };
}

/// <summary>
/// Servizio dell'avvio: carica i dati salvati (scarto dell'orologio, configurazione), esegue <see cref="BootSequence"/>
/// e poi aggiorna <c>LastAliveAt</c> ogni <c>Agent:Journal:LastAliveIntervalSeconds</c>.
/// </summary>
// Req: TR-06, NF-03
internal sealed class BootService : BackgroundService
{
    private readonly BootSequence _boot;
    private readonly IAgentJournal _journal;
    private readonly IAgentClock _clock;
    private readonly ServerDataStore _serverData;
    private readonly TimeProvider _time;
    private readonly AgentOptions _options;

    public BootService(
        BootSequence boot,
        IAgentJournal journal,
        IAgentClock clock,
        ServerDataStore serverData,
        TimeProvider time,
        IOptions<AgentOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _boot = boot;
        _journal = journal;
        _clock = clock;
        _serverData = serverData;
        _time = time;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var offset = await _journal.GetMetaAsync(JournalMetaKeys.ClockOffsetTicks, stoppingToken).ConfigureAwait(false);
            if (long.TryParse(offset, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var ticks))
            {
                _clock.SetOffset(TimeSpan.FromTicks(ticks));
            }

            await _serverData.EnsureLoadedAsync(stoppingToken).ConfigureAwait(false);
            await _boot.RunAsync(stoppingToken).ConfigureAwait(false);

            var interval = TimeSpan.FromSeconds(_options.Journal.LastAliveIntervalSeconds);
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(interval, _time, stoppingToken).ConfigureAwait(false);
                await _journal.TouchAliveAsync(_clock.UtcNow, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto del servizio.
        }
    }
}
