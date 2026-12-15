using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.SignalR.Client;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Tools.FakeAgent;

/// <summary>
/// Stato locale simulato di una postazione per il simulatore interattivo (piano 021, par. 5.2).
/// Gestisce sequenza eventi monotona, macchina a stati <see cref="StationStateMachine"/>,
/// risposta automatica ai comandi del server, download catalogo e heartbeat coerente.
/// </summary>
// Req: CV-01, CV-02, CV-03, AG-02, AG-03, AG-04, FE-09, FE-10, TR-03, TR-04, TR-06, SC-10, SC-13
internal sealed class SimulatedStation : IAsyncDisposable
{
    private const string DefaultGameProcess = "FortniteClient-Win64-Shipping.exe";

    private readonly HubConnection _connection;
    private readonly HttpClient _httpClient;
    private readonly string _macAddress;
    private readonly bool _autoCleanup;
    private readonly TimeSpan _autoCleanupDelay;
    private readonly TimeSpan _restartDelay;
    private readonly TimeProvider _time;
    private readonly TextWriter _output;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifecycleCts = new();
    private readonly TaskCompletionSource<bool> _shutdownTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<CommandEnvelope> _receivedCommands = new();
    private readonly ConcurrentDictionary<int, Task> _backgroundTasks = new();
    private readonly List<IDisposable> _handlerSubscriptions = [];

    private int _nextBackgroundTaskId;
    private bool _handlersRegistered;
    private bool _disposed;

    private StationState _state = StationState.Off;
    private Guid? _openSessionId;
    private DateTimeOffset? _sessionOpenedAt;
    private bool _isPaused;
    private bool _hasStartedGameInSession;
    private string? _foregroundApp;
    private string? _runningProcessName;
    private Guid? _runningCatalogItemId;
    private long _lastSequence;
    private Guid? _lastExecutedCommandId;
    private long _catalogVersion;
    private StationConfig? _config;
    private SessionView? _lastSession;
    private IReadOnlyList<AgentCatalogItem> _catalog = [];
    private DateTimeOffset _bootedAt;

    public SimulatedStation(
        HubConnection connection,
        HttpClient httpClient,
        string macAddress,
        bool autoCleanup = true,
        TimeSpan? autoCleanupDelay = null,
        TimeSpan? restartDelay = null,
        TimeProvider? timeProvider = null,
        TextWriter? output = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(macAddress);

        _connection = connection;
        _httpClient = httpClient;
        _macAddress = macAddress;
        _autoCleanup = autoCleanup;
        _autoCleanupDelay = autoCleanupDelay ?? TimeSpan.FromSeconds(2);
        _restartDelay = restartDelay ?? TimeSpan.FromSeconds(3);
        _time = timeProvider ?? TimeProvider.System;
        _output = output ?? Console.Out;
        _bootedAt = _time.GetUtcNow();
    }

    public StationState State => _state;

    public Guid? OpenSessionId => _openSessionId;

    public DateTimeOffset? SessionOpenedAt => _sessionOpenedAt;

    public bool IsPaused => _isPaused;

    public string? ForegroundApp => _foregroundApp;

    public Guid? RunningCatalogItemId => _runningCatalogItemId;

    public long LastSequence => Interlocked.Read(ref _lastSequence);

    public long CatalogVersion => Interlocked.Read(ref _catalogVersion);

    public StationConfig? Config => _config;

    public SessionView? LastSession => _lastSession;

    public IReadOnlyList<AgentCatalogItem> Catalog => _catalog;

    public int StationNumber => _config?.StationNumber ?? 0;

    /// <summary>Si completa con <see langword="true"/> su <c>Restart</c> o <see langword="false"/> su <c>Shutdown</c>.</summary>
    public Task<bool> ShutdownRequested => _shutdownTcs.Task;

    public TimeSpan RestartDelay => _restartDelay;

    public IReadOnlyCollection<CommandEnvelope> ReceivedCommands => _receivedCommands.ToArray();

    /// <summary>Collega l'hub, invia <c>Hello</c>, scarica il catalogo ed esegue la sequenza di avvio fino a <c>Ready</c>.</summary>
    public async Task<HelloResponse> StartAsync(CancellationToken cancellationToken = default)
    {
        RegisterHandlers();

        if (_connection.State == HubConnectionState.Disconnected)
        {
            await _connection.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        _bootedAt = _time.GetUtcNow();
        var hello = await _connection.InvokeAsync<HelloResponse>(
            AgentProtocol.ServerMethods.Hello,
            new AgentHello(
                AgentProtocol.Version,
                FakeAgentOptions.AgentVersion,
                _macAddress,
                _state,
                _openSessionId,
                Interlocked.Read(ref _lastSequence),
                _lastExecutedCommandId,
                Interlocked.Read(ref _catalogVersion),
                _bootedAt),
            cancellationToken).ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _config = hello.Config;
            Interlocked.Exchange(ref _catalogVersion, hello.CatalogVersion);
            Interlocked.Exchange(ref _lastSequence, hello.ServerLastSequence);
        }
        finally
        {
            _gate.Release();
        }

        WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Online. {hello.Config.DisplayName} (profilo {hello.Config.ProfileName}), tariffa {FormatEuro(hello.Config.RateCentsPerHour)}/h, minimo {hello.Config.MinimumMinutes} min, ora del server {hello.ServerTime:O}."));

        await RefreshCatalogAndReportInstalledAsync(cancellationToken).ConfigureAwait(false);
        await RunBootSequenceAsync(cancellationToken).ConfigureAwait(false);

        if (hello.PendingCommands.Count > 0)
        {
            foreach (var pending in hello.PendingCommands)
            {
                await HandleCommandAsync(pending, cancellationToken).ConfigureAwait(false);
            }
        }

        await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        return hello;
    }

    /// <summary>Invia un singolo <c>Heartbeat</c> con stato locale e gioco corrente.</summary>
    public async Task SendHeartbeatAsync(CancellationToken cancellationToken = default)
    {
        if (_connection.State != HubConnectionState.Connected)
        {
            return;
        }

        StationStatus status;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            status = new StationStatus(_state, _foregroundApp, _runningCatalogItemId, 0.5m, Environment.WorkingSet);
        }
        finally
        {
            _gate.Release();
        }

        await _connection.InvokeAsync(AgentProtocol.ServerMethods.Heartbeat, status, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Esegue il ciclo periodico degli heartbeat finche' non viene cancellato.</summary>
    public async Task RunHeartbeatLoopAsync(CancellationToken cancellationToken)
    {
        var intervalSeconds = Math.Max(1, _config?.HeartbeatIntervalSeconds ?? 10);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_connection.State != HubConnectionState.Connected)
                {
                    break;
                }

                await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Chiusura richiesta o disconnessione.
        }
    }

    /// <summary>Comando console <c>req</c>: invia <c>AccessRequested</c>.</summary>
    public async Task<EventAck> RequestAccessAsync(CancellationToken cancellationToken = default)
    {
        var ack = await SendSingleEventAsync(AgentEventType.AccessRequested, payload: null, cancellationToken).ConfigureAwait(false);
        if (ack.Rejected.Count == 0)
        {
            await UpdateStateAsync(StationTrigger.AccessRequested, StationState.AccessRequested, cancellationToken).ConfigureAwait(false);
            WriteLine("Richiesta di accesso inviata (stato: AccessRequested).");
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            WriteRejection("AccessRequested", ack);
        }

        return ack;
    }

    /// <summary>Comando console <c>cancel</c>: invia <c>AccessCancelled</c>.</summary>
    public async Task<EventAck> CancelAccessAsync(CancellationToken cancellationToken = default)
    {
        var ack = await SendSingleEventAsync(AgentEventType.AccessCancelled, payload: null, cancellationToken).ConfigureAwait(false);
        if (ack.Rejected.Count == 0)
        {
            await UpdateStateAsync(StationTrigger.AccessCancelled, StationState.Ready, cancellationToken).ConfigureAwait(false);
            WriteLine("Richiesta di accesso annullata (stato: Ready).");
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            WriteRejection("AccessCancelled", ack);
        }

        return ack;
    }

    /// <summary>
    /// Comando console <c>game [nome o indice]</c>: avvia solo voci <c>Game</c> del catalogo e invia
    /// <c>FirstGameStarted</c> o <c>GameStarted</c> (piano 035, par. 5.5; TR-03).
    /// </summary>
    public Task<EventAck?> StartGameAsync(string? query = null, CancellationToken cancellationToken = default)
        => StartCatalogItemAsync(isGame: true, query, cancellationToken);

    /// <summary>
    /// Comando console <c>app [nome o indice]</c>: avvia una voce <c>Launcher</c>/<c>App</c> e invia <c>GameStarted</c>,
    /// che il server salva senza far partire il tempo (piano 035, par. 5.5; TR-03, Q74).
    /// </summary>
    public Task<EventAck?> StartAppAsync(string? query = null, CancellationToken cancellationToken = default)
        => StartCatalogItemAsync(isGame: false, query, cancellationToken);

    private async Task<EventAck?> StartCatalogItemAsync(bool isGame, string? query, CancellationToken cancellationToken)
    {
        Guid? sessionId;
        bool isFirstGame;
        IReadOnlyList<AgentCatalogItem> catalog;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            sessionId = _openSessionId;
            isFirstGame = !_hasStartedGameInSession;
            catalog = _catalog;
        }
        finally
        {
            _gate.Release();
        }

        if (sessionId is null)
        {
            WriteLine(isGame
                ? "Nessuna sessione aperta: impossibile avviare un gioco."
                : "Nessuna sessione aperta: impossibile avviare un'app.");
            return null;
        }

        var pool = catalog
            .Where(i => isGame ? i.Kind == CatalogItemKind.Game : i.Kind != CatalogItemKind.Game)
            .ToList();
        if (pool.Count == 0)
        {
            WriteLine(isGame
                ? "Nessun gioco nel catalogo: aggiungine uno dal pannello."
                : "Nessun launcher o app nel catalogo: aggiungine uno dal pannello.");
            return null;
        }

        var item = ResolveCatalogSelection(pool, query);
        if (item is null)
        {
            WriteLine(isGame
                ? $"Gioco non trovato nel catalogo: '{query}'. Usa 'catalog' per l'elenco."
                : $"Launcher o app non trovato nel catalogo: '{query}'. Usa 'catalog' per l'elenco.");
            return null;
        }

        var processName = ResolveProcessName(item);
        var eventType = isGame && isFirstGame ? AgentEventType.FirstGameStarted : AgentEventType.GameStarted;
        var payload = new GamePayload(sessionId.Value, item.Id, processName);

        var ack = await SendSingleEventAsync(eventType, payload, cancellationToken).ConfigureAwait(false);
        if (ack.Rejected.Count == 0)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _foregroundApp = item.Name;
                _runningProcessName = processName;
                _runningCatalogItemId = item.Id;
                if (isGame)
                {
                    _hasStartedGameInSession = true;
                    if (_state == StationState.SessionOpen)
                    {
                        var transition = StationStateMachine.Apply(_state, StationTrigger.FirstGameStarted);
                        _state = transition.IsSuccess ? transition.State : StationState.InGame;
                    }
                }
            }
            finally
            {
                _gate.Release();
            }

            WriteLine(isGame
                ? $"Gioco avviato: {item.Name} ({eventType}, processo: {processName}, stato: {_state})."
                : $"App avviata: {item.Name} ({item.Kind}, {eventType}, processo: {processName}, stato: {_state}; il tempo non parte).");
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            WriteRejection(eventType.ToString(), ack);
        }

        return ack;
    }

    /// <summary>Comando console <c>stop</c>: invia <c>GameStopped</c> e azzera <c>ForegroundApp</c>.</summary>
    public async Task<EventAck?> StopGameAsync(CancellationToken cancellationToken = default)
    {
        Guid? sessionId;
        Guid? itemId;
        string processName;
        string? appName;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            sessionId = _openSessionId;
            itemId = _runningCatalogItemId;
            appName = _foregroundApp;
            processName = _runningProcessName ?? (string.IsNullOrWhiteSpace(appName) ? DefaultGameProcess : appName + ".exe");
        }
        finally
        {
            _gate.Release();
        }

        if (sessionId is null)
        {
            WriteLine("Nessuna sessione aperta: impossibile fermare il gioco.");
            return null;
        }

        var ack = await SendSingleEventAsync(
            AgentEventType.GameStopped,
            new GamePayload(sessionId.Value, itemId, processName),
            cancellationToken).ConfigureAwait(false);

        if (ack.Rejected.Count == 0)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _foregroundApp = null;
                _runningProcessName = null;
                _runningCatalogItemId = null;
            }
            finally
            {
                _gate.Release();
            }

            WriteLine($"Gioco fermato ({appName ?? processName}).");
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            WriteRejection("GameStopped", ack);
        }

        return ack;
    }

    /// <summary>Comando console <c>end</c>: invia <c>CloseRequested</c> (chiusura lato cliente).</summary>
    public async Task<EventAck?> RequestCloseSessionAsync(CancellationToken cancellationToken = default)
    {
        Guid? sessionId;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            sessionId = _openSessionId;
        }
        finally
        {
            _gate.Release();
        }

        if (sessionId is null)
        {
            WriteLine("Nessuna sessione aperta da chiudere.");
            return null;
        }

        var ack = await SendSingleEventAsync(
            AgentEventType.CloseRequested,
            new SessionRefPayload(sessionId.Value),
            cancellationToken).ConfigureAwait(false);

        if (ack.Rejected.Count == 0)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _foregroundApp = null;
                _runningProcessName = null;
                _runningCatalogItemId = null;
                var transition = StationStateMachine.Apply(_state, StationTrigger.SessionEnded);
                _state = transition.IsSuccess ? transition.State : StationState.Closing;
            }
            finally
            {
                _gate.Release();
            }

            WriteLine("Richiesta di chiusura sessione inviata (stato: Closing).");
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            WriteRejection("CloseRequested", ack);
        }

        return ack;
    }

    /// <summary>Comando console <c>staff [nota]</c>: invia <c>ReportAlert(StaffCall)</c>.</summary>
    public async Task ReportStaffCallAsync(string? note = null, CancellationToken cancellationToken = default)
    {
        var message = string.IsNullOrWhiteSpace(note) ? "Chiamata staff dalla postazione" : note.Trim();
        var alert = new AgentAlert(Guid.NewGuid(), AgentAlertType.StaffCall, _time.GetUtcNow(), "staff-call", message);
        await _connection.InvokeAsync(AgentProtocol.ServerMethods.ReportAlert, alert, cancellationToken).ConfigureAwait(false);
        WriteLine($"Chiamata staff inviata: {message}");
    }

    /// <summary>Comando console <c>clean-ok</c>: invia <c>CleanupSucceeded</c>.</summary>
    public async Task<EventAck> ReportCleanupSucceededAsync(CancellationToken cancellationToken = default)
    {
        var ack = await SendSingleEventAsync(AgentEventType.CleanupSucceeded, payload: null, cancellationToken).ConfigureAwait(false);
        if (ack.Rejected.Count == 0)
        {
            await UpdateStateAsync(StationTrigger.CleanupSucceeded, StationState.Ready, cancellationToken).ConfigureAwait(false);
            WriteLine("Pulizia completata (stato: Ready).");
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            WriteRejection("CleanupSucceeded", ack);
        }

        return ack;
    }

    /// <summary>Comando console <c>clean-fail [codice]</c>: invia <c>CleanupFailed</c>.</summary>
    public async Task<EventAck> ReportCleanupFailedAsync(string? errorCode = null, CancellationToken cancellationToken = default)
    {
        var code = string.IsNullOrWhiteSpace(errorCode) ? "simulated-cleanup-error" : errorCode.Trim();
        var ack = await SendSingleEventAsync(
            AgentEventType.CleanupFailed,
            new CleanupFailedPayload(code),
            cancellationToken).ConfigureAwait(false);

        if (ack.Rejected.Count == 0)
        {
            await UpdateStateAsync(StationTrigger.CleanupFailed, StationState.Blocked, cancellationToken).ConfigureAwait(false);
            WriteLine($"Pulizia fallita ({code}) -> stato: Blocked.");
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            WriteRejection("CleanupFailed", ack);
        }

        return ack;
    }

    /// <summary>Comando console <c>gap &lt;minuti&gt;</c>: invia <c>GapDetected</c> retroattivo sulla sessione aperta.</summary>
    public async Task<EventAck?> ReportGapAsync(int minutes, CancellationToken cancellationToken = default)
    {
        if (minutes <= 0)
        {
            WriteLine("Specificare un numero di minuti positivo (es. gap 10).");
            return null;
        }

        Guid? sessionId;
        DateTimeOffset? openedAt;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            sessionId = _openSessionId;
            openedAt = _sessionOpenedAt;
        }
        finally
        {
            _gate.Release();
        }

        if (sessionId is null)
        {
            WriteLine("Nessuna sessione aperta: impossibile inviare GapDetected.");
            return null;
        }

        var to = _time.GetUtcNow();
        var desiredFrom = to - TimeSpan.FromMinutes(minutes);
        var from = openedAt is { } opened && desiredFrom < opened ? opened : desiredFrom;

        var ack = await SendSingleEventAsync(
            AgentEventType.GapDetected,
            new GapPayload(sessionId.Value, from, to),
            cancellationToken).ConfigureAwait(false);

        if (ack.Rejected.Count == 0)
        {
            WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"GapDetected inviato ({(int)(to - from).TotalSeconds} s: {from:HH:mm:ss}..{to:HH:mm:ss})."));
        }
        else
        {
            WriteRejection("GapDetected", ack);
        }

        return ack;
    }

    /// <summary>Scarica <c>GET /agent/catalog</c>, aggiorna la copia locale e invia <c>ReportInstalled</c>.</summary>
    public async Task<AgentCatalogResponse?> RefreshCatalogAndReportInstalledAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync(
            new Uri(AgentProtocol.CatalogPath, UriKind.Relative),
            cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Download catalogo fallito: {(int)response.StatusCode} {response.StatusCode}."));
            return null;
        }

        var catalog = await response.Content
            .ReadFromJsonAsync<AgentCatalogResponse>(cancellationToken)
            .ConfigureAwait(false);

        if (catalog is null)
        {
            WriteLine("Catalogo vuoto o non valido.");
            return null;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Interlocked.Exchange(ref _catalogVersion, catalog.CatalogVersion);
            _catalog = catalog.Items;
        }
        finally
        {
            _gate.Release();
        }

        WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Catalogo v{catalog.CatalogVersion} scaricato: {catalog.Items.Count} voci."));

        if (_connection.State == HubConnectionState.Connected)
        {
            var installed = catalog.Items.Select(item => new InstalledItem(item.Id, IsInstalled: true)).ToList();
            await _connection.InvokeAsync(
                AgentProtocol.ServerMethods.ReportInstalled,
                new InstalledItems(installed),
                cancellationToken).ConfigureAwait(false);
        }

        return catalog;
    }

    /// <summary>Restituisce il riepilogo leggibile dello stato locale (comando <c>status</c>).</summary>
    public string FormatStatus()
    {
        var sb = new StringBuilder();
        var cfg = _config;
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Postazione: {(cfg is null ? "?" : $"PC {cfg.StationNumber} ({cfg.DisplayName})")} | Stato: {_state} | Seq: {LastSequence}"));
        if (cfg is not null)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Tariffa: {FormatEuro(cfg.RateCentsPerHour)}/h | Minimo: {cfg.MinimumMinutes} min | Heartbeat: {cfg.HeartbeatIntervalSeconds} s"));
        }

        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Sessione: {(_openSessionId is { } sid ? sid.ToString("D") : "nessuna")} | Pausa: {(_isPaused ? "si" : "no")} | Gioco: {_foregroundApp ?? "nessuno"}"));

        if (_lastSession is { } sv)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Ultimo riepilogo server: {sv.Status}, tempo {sv.EffectiveSeconds} s, importo {FormatEuro(sv.AmountCents)}, pagamento {sv.PaymentStatus}"));
        }

        sb.Append(string.Create(
            CultureInfo.InvariantCulture,
            $"Catalogo: v{CatalogVersion}, {_catalog.Count} voci"));
        return sb.ToString();
    }

    /// <summary>Restituisce il prompt interattivo <c>PC &lt;N&gt; [&lt;Stato&gt;]&gt; </c>.</summary>
    public string FormatPrompt()
        => string.Create(CultureInfo.InvariantCulture, $"PC {StationNumber} [{_state}]> ");

    /// <summary>Formatta l'elenco delle voci del catalogo per il comando <c>catalog</c>.</summary>
    public string FormatCatalog()
    {
        var items = _catalog;
        if (items.Count == 0)
        {
            return "Catalogo vuoto.";
        }

        var sb = new StringBuilder();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Catalogo v{CatalogVersion} ({items.Count} voci):"));
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  [{i + 1}] {item.Name} ({item.Kind}, {item.Launcher}) - {item.Id:D}"));
        }

        return sb.ToString().TrimEnd();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _lifecycleCts.CancelAsync().ConfigureAwait(false);

        foreach (var sub in _handlerSubscriptions)
        {
            sub.Dispose();
        }

        _handlerSubscriptions.Clear();

        var pending = _backgroundTasks.Values.ToArray();
        if (pending.Length > 0)
        {
            try
            {
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
            catch
            {
                // Ignora cancellazioni/chiusure in fase di dispose.
            }
        }

        _lifecycleCts.Dispose();
        _gate.Dispose();
    }

    private void RegisterHandlers()
    {
        if (_handlersRegistered)
        {
            return;
        }

        _handlersRegistered = true;

        _handlerSubscriptions.Add(_connection.On<CommandEnvelope>(
            AgentProtocol.ClientMethods.ExecuteCommand,
            command =>
            {
                TrackBackgroundTask(() => HandleCommandAsync(command, _lifecycleCts.Token));
            }));

        _handlerSubscriptions.Add(_connection.On<long>(
            AgentProtocol.ClientMethods.CatalogChanged,
            version =>
            {
                WriteLine(string.Create(CultureInfo.InvariantCulture, $"[NOTIFICA] CatalogChanged -> versione {version}."));
                TrackBackgroundTask(() => RefreshCatalogAndReportInstalledAsync(_lifecycleCts.Token));
            }));

        _handlerSubscriptions.Add(_connection.On<StationConfig>(
            AgentProtocol.ClientMethods.ConfigChanged,
            config =>
            {
                _config = config;
                WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[NOTIFICA] ConfigChanged -> {config.DisplayName} ({config.ProfileName}), tariffa {FormatEuro(config.RateCentsPerHour)}/h, minimo {config.MinimumMinutes} min."));
            }));

        _handlerSubscriptions.Add(_connection.On<SessionView>(
            AgentProtocol.ClientMethods.SessionUpdated,
            session =>
            {
                _lastSession = session;
                if (session.Status == SessionStatusView.Open)
                {
                    if (_openSessionId != session.SessionId)
                    {
                        _openSessionId = session.SessionId;
                        _isPaused = session.IsPaused;
                    }

                    _sessionOpenedAt ??= session.OpenedAt;
                }

                WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[SESSIONE] {session.SessionId:D} {session.Status} | pausa: {(session.IsPaused ? "si" : "no")} | tempo: {session.EffectiveSeconds} s | importo: {FormatEuro(session.AmountCents)} | pagamento: {session.PaymentStatus}"));
            }));
    }

    private async Task RunBootSequenceAsync(CancellationToken cancellationToken)
    {
        // Se la postazione sul server e' in Off, invia AgentStarted -> BootCompletedNoSession -> auto-cleanup.
        // Se era gia' in Booting, AgentStarted verra' rifiutato e BootCompletedNoSession riuscira'.
        // Se era gia' in Ready (riconnessione), entrambi vengono rifiutati e lo stato locale si allinea a Ready.
        var startedAck = await SendSingleEventAsync(
            AgentEventType.StateChanged,
            new StateChangedPayload(AgentStateTrigger.AgentStarted),
            cancellationToken).ConfigureAwait(false);

        if (startedAck.Rejected.Count == 0)
        {
            await UpdateStateAsync(StationTrigger.AgentStarted, StationState.Booting, cancellationToken).ConfigureAwait(false);
        }

        var bootAck = await SendSingleEventAsync(
            AgentEventType.StateChanged,
            new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession),
            cancellationToken).ConfigureAwait(false);

        if (bootAck.Rejected.Count == 0)
        {
            await UpdateStateAsync(StationTrigger.BootCompletedNoSession, StationState.Cleaning, cancellationToken).ConfigureAwait(false);
            if (_autoCleanup)
            {
                await ExecuteAutoCleanupAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                WriteLine("Avvio completato in Cleaning (--auto-cleanup false): digitare clean-ok o clean-fail.");
            }
        }
        else if (_openSessionId is null)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _state = StationState.Ready;
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private async Task HandleCommandAsync(CommandEnvelope command, CancellationToken cancellationToken)
    {
        _receivedCommands.Enqueue(command);

        var scheduleCleanup = false;
        var sendMaintenanceCompleted = false;
        var sendGameStopped = false;
        var sendHeartbeat = false;
        var triggerShutdown = false;
        var isRestart = false;
        Guid? closedAppSessionId = null;
        Guid? closedAppCatalogId = null;
        string closedAppProcess = DefaultGameProcess;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _lastExecutedCommandId = command.CommandId;

            switch (command.Type)
            {
                case CommandType.GrantAccess:
                    if (command.Payload is GrantAccessPayload grant)
                    {
                        _openSessionId = grant.SessionId;
                        _sessionOpenedAt = _time.GetUtcNow();
                        _isPaused = false;
                        _hasStartedGameInSession = false;
                        _foregroundApp = null;
                        _runningProcessName = null;
                        _runningCatalogItemId = null;
                        ApplyLocalTransition(StationTrigger.AccessAccepted, StationState.SessionOpen);
                        sendHeartbeat = true;
                        WriteLine($"[COMANDO] GrantAccess -> sessione {grant.SessionId:D} aperta (stato: {_state}).");
                    }

                    break;

                case CommandType.DenyAccess:
                    var reason = (command.Payload as DenyAccessPayload)?.Reason ?? AccessDenialReason.Rejected;
                    ApplyLocalTransition(
                        reason == AccessDenialReason.Expired ? StationTrigger.AccessExpired : StationTrigger.AccessRejected,
                        StationState.Ready);
                    sendHeartbeat = true;
                    WriteLine($"[COMANDO] DenyAccess ({reason}) -> stato: {_state}.");
                    break;

                case CommandType.OpenSession:
                    if (command.Payload is SessionPayload open)
                    {
                        _openSessionId = open.SessionId;
                        _sessionOpenedAt = _time.GetUtcNow();
                        _isPaused = false;
                        _hasStartedGameInSession = false;
                        _foregroundApp = null;
                        _runningProcessName = null;
                        _runningCatalogItemId = null;
                        ApplyLocalTransition(StationTrigger.SessionOpened, StationState.SessionOpen);
                        sendHeartbeat = true;
                        WriteLine($"[COMANDO] OpenSession -> sessione {open.SessionId:D} aperta (stato: {_state}).");
                    }

                    break;

                case CommandType.EndSession:
                    _foregroundApp = null;
                    _runningProcessName = null;
                    _runningCatalogItemId = null;
                    ApplyLocalTransition(StationTrigger.SessionEnded, StationState.Closing);
                    sendHeartbeat = true;
                    WriteLine($"[COMANDO] EndSession -> stato: {_state}.");
                    break;

                case CommandType.PauseSession:
                    _isPaused = true;
                    ApplyLocalTransition(StationTrigger.Paused, _state);
                    WriteLine("[COMANDO] PauseSession -> sessione in pausa.");
                    break;

                case CommandType.ResumeSession:
                    _isPaused = false;
                    ApplyLocalTransition(StationTrigger.Resumed, _state);
                    WriteLine("[COMANDO] ResumeSession -> sessione ripresa.");
                    break;

                case CommandType.BeginCleanup:
                case CommandType.RetryCleanup:
                    _openSessionId = null;
                    _sessionOpenedAt = null;
                    _isPaused = false;
                    _hasStartedGameInSession = false;
                    _foregroundApp = null;
                    _runningProcessName = null;
                    _runningCatalogItemId = null;
                    ApplyLocalTransition(
                        command.Type == CommandType.BeginCleanup ? StationTrigger.BillSettled : StationTrigger.RetryCleanup,
                        StationState.Cleaning);
                    scheduleCleanup = _autoCleanup;
                    sendHeartbeat = true;
                    WriteLine($"[COMANDO] {command.Type} -> stato: {_state}{(_autoCleanup ? " (pulizia automatica attiva)" : " (manuale: clean-ok/clean-fail)")}.");
                    break;

                case CommandType.Lock:
                    _openSessionId = null;
                    _sessionOpenedAt = null;
                    _isPaused = false;
                    _hasStartedGameInSession = false;
                    _foregroundApp = null;
                    _runningProcessName = null;
                    _runningCatalogItemId = null;
                    _state = StationState.Ready;
                    sendHeartbeat = true;
                    WriteLine("[COMANDO] Lock -> stato: Ready.");
                    break;

                case CommandType.ShowMessage:
                    var text = (command.Payload as ShowMessagePayload)?.Text ?? string.Empty;
                    WriteLine($"[MESSAGGIO DAL GESTORE] {text}");
                    break;

                case CommandType.CloseApp:
                    closedAppSessionId = _openSessionId;
                    closedAppCatalogId = (command.Payload as CloseAppPayload)?.CatalogItemId ?? _runningCatalogItemId;
                    closedAppProcess = _runningProcessName ?? DefaultGameProcess;
                    _foregroundApp = null;
                    _runningProcessName = null;
                    _runningCatalogItemId = null;
                    sendGameStopped = closedAppSessionId is not null;
                    sendHeartbeat = true;
                    WriteLine("[COMANDO] CloseApp -> app in esecuzione chiusa.");
                    break;

                case CommandType.EnterMaintenance:
                    ApplyLocalTransition(StationTrigger.EnterMaintenance, StationState.Maintenance);
                    sendHeartbeat = true;
                    WriteLine($"[COMANDO] EnterMaintenance -> stato: {_state}.");
                    break;

                case CommandType.ExitMaintenance:
                    sendMaintenanceCompleted = true;
                    scheduleCleanup = _autoCleanup;
                    WriteLine("[COMANDO] ExitMaintenance -> uscita manutenzione.");
                    break;

                case CommandType.Shutdown:
                    _foregroundApp = null;
                    _runningProcessName = null;
                    _runningCatalogItemId = null;
                    _state = StationState.Off;
                    triggerShutdown = true;
                    isRestart = false;
                    WriteLine("[SPEGNIMENTO SIMULATO] Comando Shutdown ricevuto.");
                    break;

                case CommandType.Restart:
                    _foregroundApp = null;
                    _runningProcessName = null;
                    _runningCatalogItemId = null;
                    _state = StationState.Off;
                    triggerShutdown = true;
                    isRestart = true;
                    WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"[RIAVVIO SIMULATO] Comando Restart ricevuto (riconnessione tra {(int)_restartDelay.TotalSeconds} s)."));
                    break;

                default:
                    WriteLine($"[COMANDO] Tipo non gestito: {command.Type}.");
                    break;
            }
        }
        finally
        {
            _gate.Release();
        }

        // Risponde sempre CommandResult(Succeeded) sull'hub.
        if (_connection.State == HubConnectionState.Connected)
        {
            await _connection.InvokeAsync(
                AgentProtocol.ServerMethods.CommandResult,
                new CommandResultMessage(command.CommandId, CommandOutcome.Succeeded, ErrorCode: null),
                cancellationToken).ConfigureAwait(false);
        }

        if (sendGameStopped && closedAppSessionId is { } sid)
        {
            await SendSingleEventAsync(
                AgentEventType.GameStopped,
                new GamePayload(sid, closedAppCatalogId, closedAppProcess),
                cancellationToken).ConfigureAwait(false);
        }

        if (sendMaintenanceCompleted)
        {
            var maintAck = await SendSingleEventAsync(
                AgentEventType.MaintenanceCompleted,
                payload: null,
                cancellationToken).ConfigureAwait(false);

            if (maintAck.Rejected.Count == 0)
            {
                await UpdateStateAsync(StationTrigger.MaintenanceCompleted, StationState.Cleaning, cancellationToken).ConfigureAwait(false);
                sendHeartbeat = true;
            }
        }

        if (sendHeartbeat)
        {
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        }

        if (scheduleCleanup)
        {
            TrackBackgroundTask(() => ExecuteAutoCleanupAsync(_lifecycleCts.Token));
        }

        if (triggerShutdown)
        {
            _shutdownTcs.TrySetResult(isRestart);
        }
    }

    private async Task ExecuteAutoCleanupAsync(CancellationToken cancellationToken)
    {
        if (_autoCleanupDelay > TimeSpan.Zero)
        {
            await Task.Delay(_autoCleanupDelay, cancellationToken).ConfigureAwait(false);
        }

        if (_state != StationState.Cleaning)
        {
            return;
        }

        await SendSingleEventAsync(AgentEventType.CleanupStarted, payload: null, cancellationToken).ConfigureAwait(false);
        var ack = await SendSingleEventAsync(AgentEventType.CleanupSucceeded, payload: null, cancellationToken).ConfigureAwait(false);
        if (ack.Rejected.Count == 0)
        {
            await UpdateStateAsync(StationTrigger.CleanupSucceeded, StationState.Ready, cancellationToken).ConfigureAwait(false);
            WriteLine("Pulizia automatica completata (stato: Ready).");
            await SendHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            WriteRejection("CleanupSucceeded", ack);
        }
    }

    private async Task<EventAck> SendSingleEventAsync(
        AgentEventType type,
        AgentEventPayload? payload,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var nextSeq = Interlocked.Read(ref _lastSequence) + 1;
            var ev = new AgentEvent(Guid.NewGuid(), nextSeq, type, _time.GetUtcNow(), payload);
            var ack = await _connection.InvokeAsync<EventAck>(
                AgentProtocol.ServerMethods.ReportEvents,
                new EventBatch([ev]),
                cancellationToken).ConfigureAwait(false);

            if (ack.LastSequence > Interlocked.Read(ref _lastSequence))
            {
                Interlocked.Exchange(ref _lastSequence, ack.LastSequence);
            }
            else if (ack.Rejected.Count == 0)
            {
                Interlocked.Exchange(ref _lastSequence, nextSeq);
            }

            return ack;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task UpdateStateAsync(StationTrigger trigger, StationState fallbackState, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ApplyLocalTransition(trigger, fallbackState);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ApplyLocalTransition(StationTrigger trigger, StationState fallbackState)
    {
        var transition = StationStateMachine.Apply(_state, trigger);
        _state = transition.IsSuccess ? transition.State : fallbackState;
    }

    private void TrackBackgroundTask(Func<Task> work)
    {
        if (_disposed)
        {
            return;
        }

        var id = Interlocked.Increment(ref _nextBackgroundTaskId);
        var task = Task.Run(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Normale in fase di chiusura.
            }
            catch (ObjectDisposedException)
            {
                // Normale in fase di chiusura.
            }
            catch (Exception ex)
            {
                WriteLine($"[ERRORE] Operazione asincrona fallita: {ex.Message}");
            }
            finally
            {
                _backgroundTasks.TryRemove(id, out _);
            }
        });

        _backgroundTasks[id] = task;
    }

    /// <summary>Senza argomento la prima voce; altrimenti per indice (da 1) o per parte del nome; null se non trovata.</summary>
    private static AgentCatalogItem? ResolveCatalogSelection(List<AgentCatalogItem> pool, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return pool[0];
        }

        var trimmed = query.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
            && index >= 1
            && index <= pool.Count)
        {
            return pool[index - 1];
        }

        return pool.FirstOrDefault(i => i.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Nome del processo simulato: dal primo matcher (nome del file o percorso completo), altrimenti dal nome della voce.</summary>
    private static string ResolveProcessName(AgentCatalogItem item)
    {
        var first = item.ExecutableMatchers.Count > 0 ? item.ExecutableMatchers[0] : null;
        if (string.IsNullOrWhiteSpace(first) || first.EndsWith('\\'))
        {
            return item.Name + ".exe";
        }

        var lastSeparator = first.LastIndexOf('\\');
        return lastSeparator >= 0 ? first[(lastSeparator + 1)..] : first;
    }

    private static string FormatEuro(long cents)
        => string.Create(CultureInfo.InvariantCulture, $"{cents / 100m:0.00} EUR");

    private void WriteRejection(string eventName, EventAck ack)
    {
        var reasons = string.Join(", ", ack.Rejected.Select(r => $"{r.Reason} (seq {r.Sequence})"));
        WriteLine($"Evento {eventName} rifiutato dal server: {reasons}");
    }

    private void WriteLine(string message)
    {
        lock (_output)
        {
            _output.WriteLine(message);
        }
    }
}
