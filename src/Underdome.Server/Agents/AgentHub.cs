using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Agents.Ingestion;
using Underdome.Server.Catalog;
using Underdome.Server.Commands;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Wake;

namespace Underdome.Server.Agents;

/// <summary>
/// Hub <c>/hubs/agent</c> (piano 010, par. 5.5). L'identita' della postazione viene sempre dal claim del token,
/// mai da un parametro: nessun metodo accetta un id o un numero di postazione. Prima di <c>Hello</c> gli altri
/// metodi rispondono <c>hello-required</c>.
/// </summary>
// Req: SC-13, AG-02, AG-04, WL-01, NF-06
[Authorize(Policy = AgentAuthentication.PolicyName)]
public sealed class AgentHub : Hub<IAgentClient>
{
    private const string HelloDoneKey = "underdome.hello";
    private const string ClosingKey = "underdome.closing";

    private readonly UnderdomeDbContext _db;
    private readonly ISettingsStore _settings;
    private readonly IAuditWriter _audit;
    private readonly IAlertWriter _alerts;
    private readonly IAgentConnectionRegistry _connections;
    private readonly StationPresenceTracker _presence;
    private readonly StationPresenceService _presenceService;
    private readonly ICommandService _commands;
    private readonly IAgentEventIngestionService _eventIngestion;
    private readonly IAgentAlertIngestionService _alertIngestion;
    private readonly ICatalogService _catalog;
    private readonly IStationConfigBuilder _configBuilder;
    private readonly AgentOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AgentHub> _logger;
    private readonly IPanelNotifier _panelNotifier;
    private readonly ISessionService _sessions;

    public AgentHub(
        UnderdomeDbContext db,
        ISettingsStore settings,
        IAuditWriter audit,
        IAlertWriter alerts,
        IAgentConnectionRegistry connections,
        StationPresenceTracker presence,
        StationPresenceService presenceService,
        ICommandService commands,
        IAgentEventIngestionService eventIngestion,
        IAgentAlertIngestionService alertIngestion,
        ICatalogService catalog,
        IStationConfigBuilder configBuilder,
        ISessionService sessions,
        IOptions<AgentOptions> options,
        TimeProvider time,
        ILogger<AgentHub> logger,
        IPanelNotifier? panelNotifier = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _db = db;
        _settings = settings;
        _audit = audit;
        _alerts = alerts;
        _connections = connections;
        _presence = presence;
        _presenceService = presenceService;
        _commands = commands;
        _eventIngestion = eventIngestion;
        _alertIngestion = alertIngestion;
        _catalog = catalog;
        _configBuilder = configBuilder;
        _sessions = sessions;
        _options = options.Value;
        _time = time;
        _logger = logger;
        _panelNotifier = panelNotifier ?? NoOpPanelNotifier.Instance;
    }

    private Guid StationId => AgentAuthentication.StationId(Context.User);

    private int StationNumber => AgentAuthentication.StationNumber(Context.User);

    private string? RemoteIp => NetworkFormats.NormalizeIp(Context.GetHttpContext()?.Connection.RemoteIpAddress);

    public override async Task OnConnectedAsync()
    {
        var stationId = StationId;
        var tokenHash = Context.GetHttpContext()?.Features.Get<AgentTokenFeature>()?.TokenHash
            ?? throw new HubException(AgentProtocol.Errors.Malformed);
        var remoteIp = RemoteIp;

        // Q23: la nuova connessione sostituisce la vecchia, che si chiude; voce nel registro.
        var previous = _connections.Register(new AgentConnection(
            stationId,
            StationNumber,
            Context.ConnectionId,
            tokenHash,
            remoteIp,
            Context,
            _time.GetUtcNow()));
        if (previous is not null)
        {
            previous.Context.Abort();
            AgentsLog.AgentConnectionReplaced(_logger, StationNumber, remoteIp, previous.RemoteIp);
            await _audit.WriteAsync(Actor.Agent(stationId), AuditActions.AgentConnectionReplaced, "Station", stationId.ToString(),
                new { ip = remoteIp, previousIp = previous.RemoteIp }).ConfigureAwait(false);
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, "station:" + stationId).ConfigureAwait(false);
        AgentsLog.AgentConnected(_logger, StationNumber, remoteIp);
        await base.OnConnectedAsync().ConfigureAwait(false);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var stationId = StationId;
        if (_connections.Remove(stationId, Context.ConnectionId))
        {
            AgentsLog.AgentDisconnected(_logger, StationNumber);
            await _presenceService.GoOfflineAsync(stationId, "disconnected").ConfigureAwait(false);
        }

        await base.OnDisconnectedAsync(exception).ConfigureAwait(false);
    }

    /// <summary>Primo messaggio: registra MAC, IP, versione e restituisce ora e configurazione del server.</summary>
    // Req: AG-02, WL-01, NF-06, TR-07
    public async Task<HelloResponse> Hello(AgentHello hello)
    {
        var stationId = StationId;
        if (Context.Items.ContainsKey(ClosingKey))
        {
            Context.Abort();
            throw new HubException(AgentProtocol.Errors.UnsupportedProtocol);
        }

        // Piano 013 (sicurezza): Hello e' ammesso una sola volta per connessione.
        if (Context.Items.ContainsKey(HelloDoneKey))
        {
            throw Reject(nameof(Hello), AgentProtocol.Errors.Malformed);
        }

        if (hello is null)
        {
            throw Reject(nameof(Hello), AgentProtocol.Errors.Malformed);
        }

        if (hello.ProtocolVersion != AgentProtocol.Version)
        {
            AgentsLog.UnsupportedProtocol(_logger, StationNumber, hello.ProtocolVersion, AgentProtocol.Version);
            ScheduleAbortAfterResponse();
            throw new HubException(AgentProtocol.Errors.UnsupportedProtocol);
        }

        if (!NetworkFormats.TryNormalizeMac(hello.MacAddress, out var mac)
            || !NetworkFormats.IsValidAgentVersion(hello.AgentVersion)
            || !Enum.IsDefined(hello.LocalState)
            || hello.LastAckedSequence < 0)
        {
            throw Reject(nameof(Hello), AgentProtocol.Errors.Malformed);
        }

        var now = _time.GetUtcNow();
        var station = await _db.Stations.SingleAsync(s => s.Id == stationId).ConfigureAwait(false);
        var presenceBeforeHello = _presence.Get(stationId).LastMessageAt;
        DateTimeOffset? previousLastSeenAt = (station.LastSeenAt, presenceBeforeHello) switch
        {
            ({ } dbSeen, { } memSeen) => dbSeen >= memSeen ? dbSeen : memSeen,
            ({ } dbSeen, null) => dbSeen,
            (null, { } memSeen) => memSeen,
            _ => null,
        };

        var oldMac = station.MacAddress;
        station.MacAddress = mac;
        station.LastIp = RemoteIp ?? station.LastIp;
        station.AgentVersion = hello.AgentVersion;
        station.LastSeenAt = now;

        if (oldMac is not null && !string.Equals(oldMac, mac, StringComparison.Ordinal))
        {
            AgentsLog.MacChanged(_logger, station.Number, oldMac, mac);

            // L'AuditWriter salva anche le modifiche della postazione: stessa transazione.
            await _audit.WriteAsync(Actor.Agent(stationId), AuditActions.StationMacChanged, "Station", stationId.ToString(),
                new { oldMacAddress = oldMac, newMacAddress = mac }).ConfigureAwait(false);
        }
        else
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);
        }

        // Piano 013, par. 5.4: se LastAckedSequence > LastAgentSequence (es. DB ripristinato da backup),
        // registra Warning e crea avviso AgentError con codice "sequence-ahead" (senza duplicare un avviso aperto identico).
        if (hello.LastAckedSequence > station.LastAgentSequence)
        {
            AgentsLog.AgentSequenceAhead(_logger, station.Number, hello.LastAckedSequence, station.LastAgentSequence);
            var openAgentErrors = await _db.Alerts.AsNoTracking()
                .Where(a => a.StationId == stationId
                    && a.Type == AlertType.AgentError
                    && a.AcknowledgedAt == null
                    && a.DetailsJson != null)
                .Select(a => a.DetailsJson!)
                .ToListAsync()
                .ConfigureAwait(false);
            if (!openAgentErrors.Any(json => IsMatchingSequenceAheadAlert(json, hello.LastAckedSequence, station.LastAgentSequence)))
            {
                await _alerts.RaiseAsync(
                    AlertType.AgentError,
                    stationId: stationId,
                    details: new
                    {
                        stationId,
                        stationNumber = station.Number,
                        code = "sequence-ahead",
                        lastAckedSequence = hello.LastAckedSequence,
                        serverLastSequence = station.LastAgentSequence,
                    }).ConfigureAwait(false);
            }
        }

        var config = await _configBuilder.BuildAsync(stationId, station.ProfileId, station.Number, station.DisplayName, now)
            .ConfigureAwait(false);
        var catalogVersion = await _settings.GetIntAsync(SettingKeys.CatalogVersion).ConfigureAwait(false);

        var wakeDuration = _presence.MarkOnline(stationId, now);
        if (wakeDuration is { } elapsed)
        {
            var elapsedMs = elapsed.Ticks / TimeSpan.TicksPerMillisecond;
            var elapsedSeconds = elapsed.Ticks / TimeSpan.TicksPerSecond;
            await _audit.WriteAsync(
                Actor.Agent(stationId),
                AuditActions.WakeSucceeded,
                "Station",
                stationId.ToString(),
                new
                {
                    stationNumber = station.Number,
                    elapsedSeconds,
                    elapsedMs,
                }).ConfigureAwait(false);
            WakeLog.WakeSucceeded(_logger, station.Number, elapsedMs);
        }

        Context.Items[HelloDoneKey] = true;
        _connections.SetPreviousLastSeen(stationId, Context.ConnectionId, previousLastSeenAt);

        // Piano 011, par. 5.5: consegna i comandi Pending/Delivered non scaduti ignorando LastExecutedCommandId.
        var pendingCommands = await _commands.GetDeliverableAsync(stationId).ConfigureAwait(false);
        if (pendingCommands.Count > 0)
        {
            await _commands.MarkDeliveredAsync(pendingCommands.Select(c => c.CommandId).ToList()).ConfigureAwait(false);
        }

        // Piano 035, par. 5.2 (Q72): stato autorevole e sessione aperta, con il conto calcolato ora dal server.
        var openSession = await _sessions.GetOpenSessionAsync(stationId).ConfigureAwait(false);

        AgentsLog.HelloAccepted(_logger, station.Number, hello.AgentVersion, hello.LocalState, mac);
        await _panelNotifier.NotifyStationChangedAsync(stationId).ConfigureAwait(false);

        return new HelloResponse(
            now,
            config,
            catalogVersion,
            station.LastAgentSequence,
            pendingCommands,
            ServerState: station.CurrentState,
            OpenSession: openSession);
    }

    /// <summary>Stato periodico: aggiorna la presenza e, al piu' una volta per intervallo, <c>LastSeenAt</c>.</summary>
    // Req: AG-02, AG-04
    public async Task Heartbeat(StationStatus status)
    {
        RequireHello(nameof(Heartbeat));
        if (status is null || !Enum.IsDefined(status.State))
        {
            throw Reject(nameof(Heartbeat), AgentProtocol.Errors.Malformed);
        }

        var stationId = StationId;
        var now = _time.GetUtcNow();
        var previousStatus = _presence.Get(stationId).LastStatus;
        var foregroundChanged = !string.Equals(previousStatus?.ForegroundApp, status.ForegroundApp, StringComparison.Ordinal)
            || previousStatus?.RunningCatalogItemId != status.RunningCatalogItemId;

        _presence.Touch(stationId, now, status);
        if (_presence.TryReservePersist(stationId, now, TimeSpan.FromSeconds(_options.HeartbeatIntervalSeconds)))
        {
            await _db.Stations.Where(s => s.Id == stationId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now))
                .ConfigureAwait(false);

            // Il server e' l'autorita': uno stato diverso si riconcilia con gli eventi (piano 013), qui solo Debug.
            var serverState = await _db.Stations.AsNoTracking().Where(s => s.Id == stationId).Select(s => s.CurrentState)
                .SingleAsync().ConfigureAwait(false);
            if (serverState != status.State)
            {
                AgentsLog.StateMismatch(_logger, StationNumber, status.State, serverState);
            }
        }

        if (foregroundChanged)
        {
            await _panelNotifier.NotifyStationChangedAsync(stationId).ConfigureAwait(false);
        }
    }

    /// <summary>Ricezione ordinata e idempotente degli eventi dell'agente (piano 013, par. 5.1–5.2).</summary>
    // Req: TR-04, NF-04, AG-04, SC-13
    public async Task<EventAck> ReportEvents(EventBatch batch)
    {
        RequireHello(nameof(ReportEvents));
        if (batch is null || batch.Events is null)
        {
            throw Reject(nameof(ReportEvents), AgentProtocol.Errors.Malformed);
        }

        return await _eventIngestion.IngestBatchAsync(StationId, batch, Context.ConnectionAborted).ConfigureAwait(false);
    }

    /// <summary>Esito di un comando dichiarato dall'agente (piano 011, par. 5.6).</summary>
    // Req: AG-03, SC-13, NF-06
    public async Task CommandResult(CommandResultMessage result)
    {
        RequireHello(nameof(CommandResult));
        if (result is null || !Enum.IsDefined(result.Outcome))
        {
            throw Reject(nameof(CommandResult), AgentProtocol.Errors.Malformed);
        }

        await _commands.CompleteAsync(StationId, result).ConfigureAwait(false);
    }

    /// <summary>Segnalazione dell'agente idempotente con ripulitura dei testi (piano 013, par. 5.3).</summary>
    // Req: PN-05, AG-04, SC-13
    public async Task ReportAlert(AgentAlert alert)
    {
        RequireHello(nameof(ReportAlert));
        if (alert is null || alert.AlertId == Guid.Empty || !Enum.IsDefined(alert.Type))
        {
            throw Reject(nameof(ReportAlert), AgentProtocol.Errors.Malformed);
        }

        await _alertIngestion.ReportAlertAsync(StationId, alert, Context.ConnectionAborted).ConfigureAwait(false);
    }

    /// <summary>Stato di installazione delle voci del catalogo sulla postazione (piano 019, par. 5.5; FE-10, SC-13).</summary>
    // Req: FE-10, SC-13
    public async Task ReportInstalled(InstalledItems items)
    {
        RequireHello(nameof(ReportInstalled));
        if (items is null || items.Items is null)
        {
            throw Reject(nameof(ReportInstalled), AgentProtocol.Errors.Malformed);
        }

        if (items.Items.Count > CatalogService.MaxReportedInstalledItems)
        {
            throw Reject(nameof(ReportInstalled), AgentProtocol.Errors.BatchTooLarge);
        }

        await _catalog.ReportInstalledAsync(StationId, items.Items, Context.ConnectionAborted).ConfigureAwait(false);
    }

    private void RequireHello(string method)
    {
        if (Context.Items.ContainsKey(ClosingKey))
        {
            Context.Abort();
            throw new HubException(AgentProtocol.Errors.UnsupportedProtocol);
        }

        if (!Context.Items.ContainsKey(HelloDoneKey))
        {
            throw Reject(method, AgentProtocol.Errors.HelloRequired);
        }
    }

    private HubException Reject(string method, string error)
    {
        AgentsLog.MessageRejected(_logger, StationNumber, method, error);
        return new HubException(error);
    }

    private static bool IsMatchingSequenceAheadAlert(string detailsJson, long lastAckedSequence, long serverLastSequence)
    {
        try
        {
            using var doc = JsonDocument.Parse(detailsJson);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("code", out var codeProp)
                && string.Equals(codeProp.GetString(), "sequence-ahead", StringComparison.Ordinal)
                && root.TryGetProperty("lastAckedSequence", out var ackedProp)
                && ackedProp.TryGetInt64(out var storedAcked)
                && storedAcked == lastAckedSequence
                && root.TryGetProperty("serverLastSequence", out var serverProp)
                && serverProp.TryGetInt64(out var storedServer)
                && storedServer == serverLastSequence;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Chiude la connessione subito dopo che SignalR ha scritto il frame di errore HubException sul WebSocket:
    // un Context.Abort() sincrono interromperebbe il trasporto prima che il client riceva il codice di errore.
    private void ScheduleAbortAfterResponse()
    {
        Context.Items.Remove(HelloDoneKey);
        if (Context.Items.ContainsKey(ClosingKey))
        {
            Context.Abort();
            return;
        }

        Context.Items[ClosingKey] = true;
        var context = Context;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), context.ConnectionAborted).ConfigureAwait(false);
                if (!context.ConnectionAborted.IsCancellationRequested)
                {
                    context.Abort();
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // Connessione gia' chiusa o contesto gia' rilasciato.
            }
        });
    }
}
