using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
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
    private readonly IAgentConnectionRegistry _connections;
    private readonly StationPresenceTracker _presence;
    private readonly StationPresenceService _presenceService;
    private readonly ICommandService _commands;
    private readonly AgentOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AgentHub> _logger;

    public AgentHub(
        UnderdomeDbContext db,
        ISettingsStore settings,
        IAuditWriter audit,
        IAgentConnectionRegistry connections,
        StationPresenceTracker presence,
        StationPresenceService presenceService,
        ICommandService commands,
        IOptions<AgentOptions> options,
        TimeProvider time,
        ILogger<AgentHub> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _db = db;
        _settings = settings;
        _audit = audit;
        _connections = connections;
        _presence = presence;
        _presenceService = presenceService;
        _commands = commands;
        _options = options.Value;
        _time = time;
        _logger = logger;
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
        var previous = _connections.Register(new AgentConnection(stationId, StationNumber, Context.ConnectionId, tokenHash, remoteIp, Context));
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
            || !Enum.IsDefined(hello.LocalState))
        {
            throw Reject(nameof(Hello), AgentProtocol.Errors.Malformed);
        }

        var now = _time.GetUtcNow();
        var station = await _db.Stations.SingleAsync(s => s.Id == stationId).ConfigureAwait(false);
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

        var config = await BuildConfigAsync(station.ProfileId, station.Number, station.DisplayName, now).ConfigureAwait(false);
        var catalogVersion = await _settings.GetIntAsync(SettingKeys.CatalogVersion).ConfigureAwait(false);

        var wakeDuration = _presence.MarkOnline(stationId, now);
        if (wakeDuration is { } elapsed)
        {
            var elapsedMs = (long)Math.Round(elapsed.TotalMilliseconds, MidpointRounding.AwayFromZero);
            await _audit.WriteAsync(
                Actor.Agent(stationId),
                AuditActions.WakeSucceeded,
                "Station",
                stationId.ToString(),
                new
                {
                    stationNumber = station.Number,
                    elapsedSeconds = Math.Round(elapsed.TotalSeconds, 3),
                    elapsedMs,
                }).ConfigureAwait(false);
            WakeLog.WakeSucceeded(_logger, station.Number, elapsedMs);
        }

        Context.Items[HelloDoneKey] = true;

        // Piano 011, par. 5.5: consegna i comandi Pending/Delivered non scaduti ignorando LastExecutedCommandId.
        var pendingCommands = await _commands.GetDeliverableAsync(stationId).ConfigureAwait(false);
        if (pendingCommands.Count > 0)
        {
            await _commands.MarkDeliveredAsync(pendingCommands.Select(c => c.CommandId).ToList()).ConfigureAwait(false);
        }

        AgentsLog.HelloAccepted(_logger, station.Number, hello.AgentVersion, hello.LocalState, mac);

        return new HelloResponse(now, config, catalogVersion, station.LastAgentSequence, pendingCommands);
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
        _presence.Touch(stationId, now, status);
        if (!_presence.TryReservePersist(stationId, now, TimeSpan.FromSeconds(_options.HeartbeatIntervalSeconds)))
        {
            return;
        }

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

    /// <summary>Eventi dell'agente: piano 013.</summary>
    public Task<EventAck> ReportEvents(EventBatch batch)
    {
        RequireHello(nameof(ReportEvents));
        throw new HubException(AgentProtocol.Errors.NotImplemented);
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

    /// <summary>Segnalazione dell'agente: piani 011 e 013.</summary>
    public Task ReportAlert(AgentAlert alert)
    {
        RequireHello(nameof(ReportAlert));
        throw new HubException(AgentProtocol.Errors.NotImplemented);
    }

    /// <summary>Elenco delle voci installate: M3/M4.</summary>
    public Task ReportInstalled(InstalledItems items)
    {
        RequireHello(nameof(ReportInstalled));
        throw new HubException(AgentProtocol.Errors.NotImplemented);
    }

    private async Task<StationConfig> BuildConfigAsync(Guid profileId, int number, string displayName, DateTimeOffset now)
    {
        var stationId = StationId;
        var rate = await _db.StationRates.AsNoTracking()
            .Where(r => r.StationId == stationId && r.EffectiveFrom <= now)
            .OrderByDescending(r => r.EffectiveFrom)
            .Select(r => (long?)r.CentsPerHour)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"TR-01: nessuna tariffa in vigore per la postazione {number}.");
        var profile = await _db.StationProfiles.AsNoTracking().SingleAsync(p => p.Id == profileId).ConfigureAwait(false);
        var minimum = await _settings.GetIntAsync(SettingKeys.BillingMinimumMinutes).ConfigureAwait(false);
        return new StationConfig(number, displayName, profile.Name, profile.OverlayCombo, rate, minimum, _options.HeartbeatIntervalSeconds);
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
