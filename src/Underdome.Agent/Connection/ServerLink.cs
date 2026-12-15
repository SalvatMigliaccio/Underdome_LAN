using System.Net;
using System.Net.WebSockets;
using System.Security.Authentication;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Security;
using Underdome.Agent.Tls;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Connection;

/// <summary>
/// Collegamento in uscita all'hub <c>/hubs/agent</c> (piano 037, par. 5.2): un solo <see cref="HubConnection"/> alla
/// volta, nuovi tentativi con <see cref="ReconnectPolicy"/> anche per il primo collegamento, mai rinunciare; a ogni
/// collegamento <c>Hello</c> e riconciliazione. Token rifiutato o protocollo non supportato: errore registrato e
/// tentativi al ritmo piu' lento. Durante la disconnessione lo stato locale non cambia.
/// </summary>
// Req: AG-02, SC-13, NF-03
internal sealed class ServerLink : BackgroundService, IServerLink
{
    private readonly ServerTrust _trust;
    private readonly ITokenStore _tokens;
    private readonly IHubConnectionFactory _factory;
    private readonly HelloReconciler _reconciler;
    private readonly IMacAddressResolver _mac;
    private readonly ReconnectPolicy _policy;
    private readonly ServerDataStore _serverData;
    private readonly TimeProvider _time;
    private readonly ILogger<ServerLink> _logger;
    private readonly TaskCompletionSource<HelloResponse> _firstHello = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private volatile HubConnection? _online;
    private volatile HelloResponse? _lastHello;

    public ServerLink(
        ServerTrust trust,
        ITokenStore tokens,
        IHubConnectionFactory factory,
        HelloReconciler reconciler,
        IMacAddressResolver mac,
        ReconnectPolicy policy,
        ServerDataStore serverData,
        TimeProvider time,
        ILogger<ServerLink> logger)
    {
        _trust = trust;
        _tokens = tokens;
        _factory = factory;
        _reconciler = reconciler;
        _mac = mac;
        _policy = policy;
        _serverData = serverData;
        _time = time;
        _logger = logger;
    }

    public event EventHandler? ConnectivityChanged;

    public event EventHandler<HelloResponse>? HelloCompleted;

    public event EventHandler<CommandEnvelope>? CommandReceived;

    public bool IsOnline => _online is not null;

    public HelloResponse? LastHello => _lastHello;

    /// <summary>Numero di <c>Hello</c> riusciti dall'avvio (diagnostica e test).</summary>
    public int HelloCount { get; private set; }

    public async Task<HelloResponse?> WaitForFirstHelloAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_firstHello.Task.IsCompleted)
        {
            return await _firstHello.Task.ConfigureAwait(false);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = Task.Delay(timeout, _time, cts.Token);
        var finished = await Task.WhenAny(_firstHello.Task, delay).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return finished == _firstHello.Task ? await _firstHello.Task.ConfigureAwait(false) : null;
    }

    public Task<EventAck> ReportEventsAsync(EventBatch batch, CancellationToken cancellationToken) =>
        Online().InvokeAsync<EventAck>(AgentProtocol.ServerMethods.ReportEvents, batch, cancellationToken);

    public Task SendHeartbeatAsync(StationStatus status, CancellationToken cancellationToken) =>
        Online().InvokeAsync(AgentProtocol.ServerMethods.Heartbeat, status, cancellationToken);

    public Task SendAlertAsync(AgentAlert alert, CancellationToken cancellationToken) =>
        Online().InvokeAsync(AgentProtocol.ServerMethods.ReportAlert, alert, cancellationToken);

    public Task SendCommandResultAsync(CommandResultMessage result, CancellationToken cancellationToken) =>
        Online().InvokeAsync(AgentProtocol.ServerMethods.CommandResult, result, cancellationToken);

    public Task ReportInstalledAsync(InstalledItems items, CancellationToken cancellationToken) =>
        Online().InvokeAsync(AgentProtocol.ServerMethods.ReportInstalled, items, cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_trust.ServerUri is not { } server)
        {
            // Postazione non registrata: avviso gia' registrato all'avvio (AgentNotEnrolled).
            return;
        }

        var token = await _tokens.TryLoadAsync(stoppingToken).ConfigureAwait(false);
        if (token is null)
        {
            // Journal senza token (o non decifrabile su questo PC): serve una nuova registrazione.
            AgentLog.AgentNotEnrolled(_logger);
            return;
        }

        var hubUri = new Uri(server, AgentProtocol.HubPath);
        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                (delay, attempt) = await RunConnectionAsync(hubUri, token, attempt, stoppingToken).ConfigureAwait(false);
                await Task.Delay(delay, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>Un collegamento completo. Restituisce l'attesa prima del prossimo tentativo e il nuovo contatore.</summary>
    private async Task<(TimeSpan Delay, int Attempt)> RunConnectionAsync(Uri hubUri, string token, int attempt, CancellationToken stoppingToken)
    {
        var connection = _factory.Create(hubUri, () => Task.FromResult<string?>(token));
        await using (connection.ConfigureAwait(false))
        {
            var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Closed += error =>
            {
                closed.TrySetResult(error);
                return Task.CompletedTask;
            };
            RegisterHandlers(connection);

            try
            {
                await connection.StartAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                return OnConnectFailed(ex, attempt);
            }

            var authority = hubUri.GetLeftPart(UriPartial.Authority);
            AgentLog.ServerConnected(_logger, authority);
            HelloResponse response;
            try
            {
                var mac = await _mac.ResolveAsync(hubUri, stoppingToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("MAC non determinabile.");
                var hello = await _reconciler.BuildHelloAsync(mac, stoppingToken).ConfigureAwait(false);
                response = await connection.InvokeAsync<HelloResponse>(AgentProtocol.ServerMethods.Hello, hello, stoppingToken).ConfigureAwait(false);
                await _reconciler.ApplyAsync(response, stoppingToken).ConfigureAwait(false);
            }
            catch (HubException ex) when (string.Equals(ex.Message, AgentProtocol.Errors.UnsupportedProtocol, StringComparison.Ordinal))
            {
                AgentLog.UnsupportedProtocol(_logger, AgentProtocol.Version, (int)_policy.Slowest.TotalSeconds);
                return (_policy.Slowest, attempt);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                var delay = _policy.Delay(attempt);
                var kind = ex is HubException ? ex.Message : ex.GetType().Name;
                AgentLog.ServerConnectFailed(_logger, kind, (int)delay.TotalSeconds);
                return (delay, attempt + 1);
            }

            _lastHello = response;
            _online = connection;
            HelloCount++;
            var offsetMs = (long)(response.ServerTime - _time.GetUtcNow()).TotalMilliseconds;
            AgentLog.HelloCompleted(_logger, response.Config.StationNumber, response.ServerState, response.ServerLastSequence, response.PendingCommands.Count, offsetMs);
            _firstHello.TrySetResult(response);
            ConnectivityChanged?.Invoke(this, EventArgs.Empty);
            HelloCompleted?.Invoke(this, response);

            Exception? error;
            try
            {
                error = await closed.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
            finally
            {
                _online = null;
                ConnectivityChanged?.Invoke(this, EventArgs.Empty);
            }

            // Collegamento riuscito: si riparte dal primo intervallo.
            var next = _policy.Delay(0);
            var reason = error?.GetType().Name ?? "closed";
            AgentLog.ServerDisconnected(_logger, reason, (int)next.TotalSeconds);
            return (next, 1);
        }
    }

    private (TimeSpan Delay, int Attempt) OnConnectFailed(Exception exception, int attempt)
    {
        if (IsUnauthorized(exception))
        {
            // Token revocato o non valido: il gestore rifa' enroll; nessun ciclo stretto.
            AgentLog.TokenRejected(_logger, (int)_policy.Slowest.TotalSeconds);
            return (_policy.Slowest, attempt);
        }

        var delay = _policy.Delay(attempt);
        if (Find<AuthenticationException>(exception) is not null)
        {
            var host = _trust.ServerUri?.IdnHost ?? string.Empty;
            AgentLog.ServerCertificateRejected(_logger, host);
        }
        else
        {
            var kind = exception.GetType().Name;
            AgentLog.ServerConnectFailed(_logger, kind, (int)delay.TotalSeconds);
        }

        return (delay, attempt + 1);
    }

    private void RegisterHandlers(HubConnection connection)
    {
        connection.On<CommandEnvelope>(AgentProtocol.ClientMethods.ExecuteCommand, command =>
        {
            if (command is null)
            {
                AgentLog.ServerMessageIgnored(_logger, AgentProtocol.ClientMethods.ExecuteCommand);
                return;
            }

            CommandReceived?.Invoke(this, command);
        });
        connection.On<StationConfig>(AgentProtocol.ClientMethods.ConfigChanged, async config =>
        {
            if (config is null)
            {
                AgentLog.ServerMessageIgnored(_logger, AgentProtocol.ClientMethods.ConfigChanged);
                return;
            }

            await _serverData.SaveConfigAsync(config, CancellationToken.None).ConfigureAwait(false);
        });
        connection.On<SessionView>(AgentProtocol.ClientMethods.SessionUpdated, async session =>
        {
            if (session is null)
            {
                AgentLog.ServerMessageIgnored(_logger, AgentProtocol.ClientMethods.SessionUpdated);
                return;
            }

            await _serverData.SaveSessionAsync(session, CancellationToken.None).ConfigureAwait(false);
        });
        connection.On<long>(AgentProtocol.ClientMethods.CatalogChanged, version => _serverData.NotifyCatalogOutdated(version));
    }

    private HubConnection Online() => _online ?? throw new ServerOfflineException();

    internal static bool IsUnauthorized(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized })
            {
                return true;
            }

            // ClientWebSocket: "The server returned status code '401' when status code '101' was expected."
            if (current is WebSocketException && current.Message.Contains("'401'", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static T? Find<T>(Exception exception)
        where T : Exception
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }
}
