using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Session;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Agent.Processes;

/// <summary>
/// Riconoscimento dei processi del cliente (piano 044, par. 5.2). Ogni <c>Agent:Processes:ScanIntervalSeconds</c>, con una
/// sessione del cliente, legge l'elenco dei processi (nome e sessione, <b>senza aprirli</b>) e associa ogni processo della
/// sessione del cliente a una voce del catalogo con <see cref="CatalogProcessMatcher"/>. Il percorso dell'immagine si chiede
/// solo se un matcher di percorso o cartella può decidere, con il solo diritto <c>PROCESS_QUERY_LIMITED_INFORMATION</c> (Q64),
/// una volta per coppia (pid, nome). Mai memoria, moduli o thread dei processi (AG-11, AG-12).
/// <para>Eventi, solo in <c>SessionOpen</c>/<c>InGame</c>:</para>
/// <list type="bullet">
/// <item>una voce <c>Game</c> passa da nessun processo ad almeno uno → <c>FirstGameStarted</c> se il tempo della sessione non è
///   ancora partito (stato locale <c>InGame</c>, <c>TimeStartedAt</c> nel journal), altrimenti <c>GameStarted</c>;</item>
/// <item>una voce <c>Game</c> senza processi per due giri consecutivi → <c>GameStopped</c>;</item>
/// <item>launcher e app: nessun evento (TR-03, D-07).</item>
/// </list>
/// Gli eventi vanno nel journal: partono subito o alla riconnessione (TR-04).
/// </summary>
// Req: AG-09, TR-03, D-07, AG-11, AG-12, TR-04, NF-03
internal sealed class ProcessMonitor : BackgroundService
{
    /// <summary>Giri consecutivi senza processi dopo i quali un gioco è chiuso.</summary>
    public const int StoppedAfterRounds = 2;

    private readonly IClientSessionTracker _sessions;
    private readonly IProcessSnapshot _processes;
    private readonly ICatalogStore _catalog;
    private readonly ILocalStateStore _state;
    private readonly IAgentJournal _journal;
    private readonly IAgentClock _clock;
    private readonly RunningProcessView _view;
    private readonly ConnectedShellProcess _shell;
    private readonly TimeProvider _time;
    private readonly TimeSpan _interval;
    private readonly ILogger<ProcessMonitor> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly Dictionary<int, ClientProcess> _known = [];
    private readonly Dictionary<Guid, ActiveGame> _activeGames = [];
    private readonly HashSet<Guid> _warnedOutside = [];
    private readonly HashSet<Guid> _firstGameSessions = [];
    private IReadOnlyList<CachedCatalogItem>? _matcherSource;
    private CatalogProcessMatcher _matcher = CatalogProcessMatcher.Empty;
    private Dictionary<Guid, int> _catalogOrder = [];
    private Guid? _activeSessionId;

    public ProcessMonitor(
        IClientSessionTracker sessions,
        IProcessSnapshot processes,
        ICatalogStore catalog,
        ILocalStateStore state,
        IAgentJournal journal,
        IAgentClock clock,
        RunningProcessView view,
        ConnectedShellProcess shell,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<ProcessMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _sessions = sessions;
        _processes = processes;
        _catalog = catalog;
        _state = state;
        _journal = journal;
        _clock = clock;
        _view = view;
        _shell = shell;
        _time = time;
        _interval = TimeSpan.FromSeconds(options.Value.Processes.ScanIntervalSeconds);
        _logger = logger;
    }

    /// <summary>Aperture dei processi per il percorso (test e misure di NF-03).</summary>
    public int PathQueries { get; private set; }

    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }

    /// <summary>Un giro: elenco dei processi, associazione alle voci, eventi, fotografia pubblicata.</summary>
    public async Task ScanAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _catalog.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            RefreshMatcher();
            var snapshot = Capture();
            await RaiseEventsAsync(snapshot, cancellationToken).ConfigureAwait(false);
            _view.Publish(snapshot);
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ScanAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or Microsoft.Data.Sqlite.SqliteException)
                {
                    AgentLog.ProcessScanFailed(_logger, ex.GetType().Name, ex);
                }

                await Task.Delay(_interval, _time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto del servizio.
        }
    }

    private void RefreshMatcher()
    {
        var items = _catalog.Items;
        if (ReferenceEquals(items, _matcherSource))
        {
            return;
        }

        _matcherSource = items;
        _matcher = new CatalogProcessMatcher(items);
        _catalogOrder = items.Select((item, index) => (item.Item.Id, index)).ToDictionary(p => p.Id, p => p.index);

        // Catalogo cambiato: ogni processo si riassocia al prossimo giro.
        _known.Clear();
    }

    private RunningProcessSnapshot Capture()
    {
        if (_sessions.Current is not { } session)
        {
            _known.Clear();
            return RunningProcessSnapshot.Empty;
        }

        var self = Environment.ProcessId;
        var shell = _shell.ProcessId;
        var current = new Dictionary<int, ClientProcess>();
        foreach (var entry in _processes.Capture())
        {
            if (entry.SessionId != session.SessionId || entry.ProcessId == self || entry.ProcessId == shell)
            {
                continue;
            }

            if (!_known.TryGetValue(entry.ProcessId, out var process) || !string.Equals(process.ImageName, entry.ImageName, StringComparison.Ordinal))
            {
                var item = _matcher.Match(entry.ImageName, () => ReadPath(entry));
                process = new ClientProcess(entry.ProcessId, entry.ImageName, item);
            }

            current[entry.ProcessId] = process;
        }

        _known.Clear();
        foreach (var (pid, process) in current)
        {
            _known[pid] = process;
        }

        var running = current.Values
            .Where(p => p.Item is not null)
            .GroupBy(p => p.Item!.Item.Id)
            .Select(g =>
            {
                var first = g.OrderBy(p => p.ProcessId).First();
                return new RunningItem(first.Item!, first.ImageName, g.Count());
            })
            .OrderBy(r => _catalogOrder.GetValueOrDefault(r.Item.Item.Id, int.MaxValue))
            .ToList();
        return new RunningProcessSnapshot(current, running);
    }

    private string? ReadPath(ProcessEntry entry)
    {
        PathQueries++;
        var path = _processes.TryGetImagePath(entry.ProcessId);
        if (path is null)
        {
            AgentLog.ProcessPathDenied(_logger, entry.ProcessId, entry.ImageName);
        }

        return path;
    }

    private async Task RaiseEventsAsync(RunningProcessSnapshot snapshot, CancellationToken cancellationToken)
    {
        var games = snapshot.Running.Where(r => r.Item.Item.Kind == CatalogItemKind.Game).ToList();
        var local = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        if (local.State is not (StationState.SessionOpen or StationState.InGame) || local.OpenSessionId is not { } sessionId)
        {
            // Fuori sessione nessun evento; un gioco aperto in Pronta indica una pulizia incompleta.
            _activeGames.Clear();
            _activeSessionId = null;
            _warnedOutside.IntersectWith(games.Select(g => g.Item.Item.Id));
            if (local.State == StationState.Ready)
            {
                foreach (var game in games.Where(g => _warnedOutside.Add(g.Item.Item.Id)))
                {
                    AgentLog.GameOutsideSession(_logger, game.Item.Item.Id, game.ProcessName, local.State);
                }
            }

            return;
        }

        _warnedOutside.Clear();
        if (_activeSessionId != sessionId)
        {
            // Nuova sessione: un gioco già aperto conta come avviato in questa sessione.
            _activeGames.Clear();
            _activeSessionId = sessionId;
        }

        foreach (var game in games)
        {
            if (_activeGames.TryGetValue(game.Item.Item.Id, out var active))
            {
                active.MissingRounds = 0;
                continue;
            }

            _activeGames[game.Item.Item.Id] = new ActiveGame(game.ProcessName);
            await StartGameAsync(sessionId, local, game, cancellationToken).ConfigureAwait(false);
        }

        foreach (var (id, active) in _activeGames.ToList())
        {
            if (games.Any(g => g.Item.Item.Id == id) || ++active.MissingRounds < StoppedAfterRounds)
            {
                continue;
            }

            _activeGames.Remove(id);
            await _journal.AppendEventAsync(AgentEventType.GameStopped, new GamePayload(sessionId, id, active.ProcessName), _clock.UtcNow, cancellationToken)
                .ConfigureAwait(false);
            AgentLog.GameStopped(_logger, id, active.ProcessName);
        }
    }

    private async Task StartGameAsync(Guid sessionId, LocalStationState local, RunningItem game, CancellationToken cancellationToken)
    {
        var payload = new GamePayload(sessionId, game.Item.Item.Id, game.ProcessName);
        if (await IsTimeStartedAsync(sessionId, local, cancellationToken).ConfigureAwait(false))
        {
            await _journal.AppendEventAsync(AgentEventType.GameStarted, payload, _clock.UtcNow, cancellationToken).ConfigureAwait(false);
            AgentLog.GameDetected(_logger, game.Item.Item.Id, game.ProcessName, AgentEventType.GameStarted);
            return;
        }

        // Prima l'evento (nel journal, con la sessione: e' anche la prova del "primo gioco" dopo un riavvio), poi lo stato.
        var now = _clock.UtcNow;
        await _journal.AppendEventAsync(AgentEventType.FirstGameStarted, payload, now, cancellationToken).ConfigureAwait(false);
        _firstGameSessions.Add(sessionId);
        AgentLog.GameDetected(_logger, game.Item.Item.Id, game.ProcessName, AgentEventType.FirstGameStarted);
        await MarkInGameAsync(sessionId, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Vero se il tempo della sessione è già partito: <c>TimeStartedAt</c> locale, oppure un <c>FirstGameStarted</c> della sessione
    /// già nel journal (es. riavvio dell'agente tra l'evento e il cambio di stato: lo stato si ricompone qui).
    /// </summary>
    private async Task<bool> IsTimeStartedAsync(Guid sessionId, LocalStationState local, CancellationToken cancellationToken)
    {
        if (local.TimeStartedAt is not null || _firstGameSessions.Contains(sessionId))
        {
            return true;
        }

        var events = await _journal.GetLocalSessionEventsAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (events.FirstOrDefault(e => e.Type == (int)AgentEventType.FirstGameStarted) is not { } first)
        {
            return false;
        }

        _firstGameSessions.Add(sessionId);
        await MarkInGameAsync(sessionId, first.OccurredAt, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task MarkInGameAsync(Guid sessionId, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        var current = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        if (current.OpenSessionId != sessionId)
        {
            return;
        }

        if (current.State == StationState.SessionOpen)
        {
            var applied = await _state.ApplyAsync(
                StationTrigger.FirstGameStarted,
                ActorType.Agent,
                s => s with { TimeStartedAt = s.TimeStartedAt ?? startedAt },
                cancellationToken).ConfigureAwait(false);
            if (!applied.IsSuccess)
            {
                AgentLog.FirstGameStateFailed(_logger, sessionId, applied.State.State);
            }
        }
        else if (current.State == StationState.InGame && current.TimeStartedAt is null)
        {
            await _state.UpdateAsync(s => s with { TimeStartedAt = s.TimeStartedAt ?? startedAt }, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class ActiveGame(string processName)
    {
        public string ProcessName { get; } = processName;

        public int MissingRounds { get; set; }
    }
}
