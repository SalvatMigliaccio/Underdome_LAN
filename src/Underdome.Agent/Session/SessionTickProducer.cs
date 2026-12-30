using Microsoft.Extensions.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Pipes;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;
using Underdome.Domain.Billing;

namespace Underdome.Agent.Session;

/// <summary>
/// Stima di tempo e importo per lo schermo del cliente (piano 041, par. 5.6; TR-07), ogni secondo solo con sessione aperta
/// <b>e</b> shell collegata (NF-03). Con la vista del server: suoi secondi effettivi, tariffa e minimo congelati (D-23).
/// Senza: secondi dagli eventi locali (primo gioco, pause) e tariffa dell'ultima vista nota o di <c>StationConfig</c>.
/// In <c>Closing</c> (piano 058): tick finale con i valori del conto chiuso dal server, oppure stima ferma; inviato solo
/// quando cambia. La stima non va mai al server né nel journal (TR-02, TR-04); nessun <c>double</c>.
/// </summary>
// Req: TR-07, TR-01, TR-02, PN-06, D-23, AG-02, NF-03
internal sealed class SessionTickProducer : BackgroundService
{
    private readonly ILocalStateStore _state;
    private readonly ServerDataStore _serverData;
    private readonly IAgentJournal _journal;
    private readonly IAgentClock _clock;
    private readonly ShellNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private int _computeCount;
    private SessionTick? _lastClosingTick;

    public SessionTickProducer(
        ILocalStateStore state,
        ServerDataStore serverData,
        IAgentJournal journal,
        IAgentClock clock,
        ShellNotifier notifier,
        TimeProvider time)
    {
        _state = state;
        _serverData = serverData;
        _journal = journal;
        _clock = clock;
        _notifier = notifier;
        _time = time;
    }

    /// <summary>Quante stime sono state calcolate (test di NF-03).</summary>
    public int ComputeCount => Volatile.Read(ref _computeCount);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _notifier.TickRequested += OnTickRequested;
        _serverData.SessionUpdated += OnSessionUpdated;
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _notifier.TickRequested -= OnTickRequested;
        _serverData.SessionUpdated -= OnSessionUpdated;
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }

    /// <summary>
    /// Stima corrente, o <see langword="null"/> senza sessione aperta. In <c>Closing</c> (piano 058, par. 5.2): con la vista
    /// chiusa del server il tick è finale e copia secondi e importo del server; altrimenti è la stima ferma all'ingresso in
    /// <c>Closing</c>, indicata come stima.
    /// </summary>
    public async Task<SessionTick?> ComputeAsync(CancellationToken cancellationToken) =>
        (await ComputeCoreAsync(cancellationToken).ConfigureAwait(false)).Tick;

    private async Task<(SessionTick? Tick, bool Closing)> ComputeCoreAsync(CancellationToken cancellationToken)
    {
        var local = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        if (local.OpenSessionId is not { } sessionId
            || local.State is not (StationState.SessionOpen or StationState.InGame or StationState.Closing))
        {
            return (null, false);
        }

        Interlocked.Increment(ref _computeCount);
        var now = _clock.UtcNow;
        var closing = local.State == StationState.Closing;
        var view = _serverData.LastSession is { } last && last.SessionId == sessionId ? last : null;
        if (closing && view is { Status: SessionStatusView.Closed })
        {
            // TR-02, PN-06: conto chiuso dal server, copiato senza nessun calcolo.
            return (new SessionTick(
                sessionId, view.TimeStartedAt is not null, view.IsPaused, view.EffectiveSeconds, view.AmountCents,
                IsEstimate: false, now, IsFinal: true), true);
        }

        // In Closing la stima si ferma all'ingresso nello stato (UpdatedAt), così non cresce mentre si attende il conto.
        var at = closing && local.UpdatedAt < now ? local.UpdatedAt : now;
        if (view is not null)
        {
            var running = view.Status == SessionStatusView.Open && view.TimeStartedAt is not null && !view.IsPaused;
            var estimate = SessionEstimator.Estimate(
                view.EffectiveSeconds, view.ServerTime, running, view.RateCentsPerHourSnapshot, view.MinimumMinutesSnapshot, at);
            return (new SessionTick(
                sessionId, view.TimeStartedAt is not null, view.IsPaused, estimate.EffectiveSeconds, estimate.AmountCents,
                IsEstimate: closing, now), closing);
        }

        var events = await _journal.GetLocalSessionEventsAsync(sessionId, cancellationToken).ConfigureAwait(false);
        var (seconds, started, paused) = LocalEffectiveSeconds(events, local.TimeStartedAt, at);
        var (rate, minimum) = Rates(sessionId);
        var offline = SessionEstimator.Estimate(seconds, at, running: false, rate, minimum, at);
        return (new SessionTick(sessionId, started, paused, offline.EffectiveSeconds, offline.AmountCents, IsEstimate: true, now), closing);
    }

    /// <summary>Tariffa e minimo per la sessione: quelli congelati della vista se nota, altrimenti la configurazione corrente.</summary>
    public (long RateCentsPerHour, int MinimumMinutes) Rates(Guid? sessionId)
    {
        if (sessionId is not null && _serverData.LastSession is { } view && view.SessionId == sessionId)
        {
            return (view.RateCentsPerHourSnapshot, view.MinimumMinutesSnapshot);
        }

        return _serverData.Config is { } config ? (config.RateCentsPerHour, config.MinimumMinutes) : (0, 0);
    }

    /// <summary>Un passo: calcola e invia solo se la shell è collegata. Vero se ha inviato un <c>sessionTick</c>.</summary>
    public async Task<bool> TickOnceAsync(CancellationToken cancellationToken)
    {
        if (!_notifier.IsShellConnected)
        {
            return false;
        }

        var (tick, closing) = await ComputeCoreAsync(cancellationToken).ConfigureAwait(false);
        if (tick is null)
        {
            _lastClosingTick = null;
            return false;
        }

        if (!closing)
        {
            _lastClosingTick = null;
        }
        else if (_lastClosingTick is { } previous && previous with { AsOf = tick.AsOf } == tick)
        {
            // NF-03: in Closing il tick si manda solo quando cambia (piano 058, par. 5.2).
            return false;
        }

        var sent = _notifier.Send(new SessionTickNotification(tick));
        if (closing && sent)
        {
            _lastClosingTick = tick;
        }

        return sent;
    }

    /// <summary>
    /// Secondi effettivi dagli eventi locali: il tempo corre dal primo gioco (evento <c>FirstGameStarted</c> o, se manca,
    /// <c>TimeStartedAt</c> dello stato locale), escluse le pause.
    /// </summary>
    internal static (long Seconds, bool Started, bool Paused) LocalEffectiveSeconds(
        IReadOnlyList<LocalSessionEventRecord> events, DateTimeOffset? timeStartedAt, DateTimeOffset now)
    {
        var start = events.FirstOrDefault(e => e.Type == (int)AgentEventType.FirstGameStarted)?.OccurredAt ?? timeStartedAt;
        var paused = false;
        var ordered = events.OrderBy(e => e.OccurredAt).ToList();
        if (start is null)
        {
            paused = ordered.LastOrDefault(IsPauseEvent) is { Type: (int)LocalSessionEventKind.Paused };
            return (0, false, paused);
        }

        foreach (var e in ordered.Where(e => e.OccurredAt <= start && IsPauseEvent(e)))
        {
            paused = e.Type == (int)LocalSessionEventKind.Paused;
        }

        long ticks = 0;
        DateTimeOffset? runningSince = paused ? null : start;
        foreach (var e in ordered.Where(e => e.OccurredAt > start && e.OccurredAt <= now && IsPauseEvent(e)))
        {
            if (e.Type == (int)LocalSessionEventKind.Paused && runningSince is { } since)
            {
                ticks += (e.OccurredAt - since).Ticks;
                runningSince = null;
                paused = true;
            }
            else if (e.Type == (int)LocalSessionEventKind.Resumed && runningSince is null)
            {
                runningSince = e.OccurredAt;
                paused = false;
            }
        }

        if (runningSince is { } open && now > open)
        {
            ticks += (now - open).Ticks;
        }

        return (ticks / TimeSpan.TicksPerSecond, true, paused);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _time);
            var tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
            var wake = _wake.WaitAsync(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var finished = await Task.WhenAny(tick, wake).ConfigureAwait(false);
                await finished.ConfigureAwait(false);
                if (finished == tick)
                {
                    tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
                }
                else
                {
                    wake = _wake.WaitAsync(stoppingToken);
                }

                await TickOnceAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto del servizio.
        }
    }

    private static bool IsPauseEvent(LocalSessionEventRecord e) =>
        e.Type is (int)LocalSessionEventKind.Paused or (int)LocalSessionEventKind.Resumed;

    /// <summary>Conto chiuso dal server: tick finale subito, senza aspettare il secondo successivo (piano 058).</summary>
    private void OnSessionUpdated(object? sender, SessionView session)
    {
        if (session.Status == SessionStatusView.Closed)
        {
            OnTickRequested(sender, EventArgs.Empty);
        }
    }

    private void OnTickRequested(object? sender, EventArgs e)
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Una stima è già richiesta.
        }
    }
}
