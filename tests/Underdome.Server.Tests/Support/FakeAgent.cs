using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;

namespace Underdome.Server.Tests.Support;

/// <summary>
/// Agente finto per i test di integrazione (piano 010, par. 5.9): <c>HubConnection</c> collegato al <c>TestServer</c>
/// della fabbrica, solo WebSocket, token nell'intestazione <c>Authorization</c> (o, per i test negativi, solo nella
/// query string). Registra i messaggi del server in code osservabili. Lo useranno i piani 011-014.
/// </summary>
public sealed class FakeAgent : IAsyncDisposable
{
    public const string DefaultMac = "AA-BB-CC-DD-EE-01";

    private readonly TaskCompletionSource<Exception?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private FakeAgent(HubConnection connection)
    {
        Connection = connection;
        connection.Closed += error =>
        {
            _closed.TrySetResult(error);
            return Task.CompletedTask;
        };
        connection.On<CommandEnvelope>(AgentProtocol.ClientMethods.ExecuteCommand, c => Commands.Enqueue(c));
        connection.On<SessionView>(AgentProtocol.ClientMethods.SessionUpdated, s => Sessions.Enqueue(s));
        connection.On<StationConfig>(AgentProtocol.ClientMethods.ConfigChanged, c => Configs.Enqueue(c));
        connection.On<long>(AgentProtocol.ClientMethods.CatalogChanged, v => CatalogVersions.Enqueue(v));
    }

    public HubConnection Connection { get; }

    public ConcurrentQueue<CommandEnvelope> Commands { get; } = new();

    public ConcurrentQueue<SessionView> Sessions { get; } = new();

    public ConcurrentQueue<StationConfig> Configs { get; } = new();

    public ConcurrentQueue<long> CatalogVersions { get; } = new();

    /// <summary>Si completa quando la connessione si chiude.</summary>
    public Task<Exception?> Closed => _closed.Task;

    /// <summary>Crea (senza avviare) un agente collegato all'hub della fabbrica.</summary>
    /// <param name="token">Token; <c>null</c> = nessuna intestazione.</param>
    /// <param name="tokenInQueryOnly">Se vero il token va solo in <c>?access_token=</c> (deve essere ignorato).</param>
    /// <param name="remoteIp">IP remoto simulato della connessione.</param>
    public static FakeAgent Create(UnderdomeServerFactory factory, string? token, bool tokenInQueryOnly = false, string? remoteIp = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var server = factory.Server;
        var path = AgentProtocol.HubPath + (tokenInQueryOnly && token is not null ? "?access_token=" + Uri.EscapeDataString(token) : string.Empty);
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, path), o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.WebSocketFactory = async (context, cancellationToken) =>
                {
                    var client = server.CreateWebSocketClient();
                    client.ConfigureRequest = request =>
                    {
                        if (token is not null && !tokenInQueryOnly)
                        {
                            request.Headers.Authorization = "Bearer " + token;
                        }

                        if (remoteIp is not null)
                        {
                            request.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
                        }
                    };
                    return await client.ConnectAsync(context.Uri, cancellationToken);
                };
            })
            .Build();
        return new FakeAgent(connection);
    }

    /// <summary>Crea e avvia un agente.</summary>
    public static async Task<FakeAgent> ConnectAsync(UnderdomeServerFactory factory, string token, string? remoteIp = null)
    {
        var agent = Create(factory, token, remoteIp: remoteIp);
        await agent.Connection.StartAsync(TestContext.Current.CancellationToken);
        return agent;
    }

    /// <summary>Hello con valori di prova (sovrascrivibili).</summary>
    public Task<HelloResponse> HelloAsync(
        string mac = DefaultMac,
        int protocolVersion = AgentProtocol.Version,
        StationState localState = StationState.Ready,
        long lastAckedSequence = 0)
        => Connection.InvokeAsync<HelloResponse>(
            AgentProtocol.ServerMethods.Hello,
            new AgentHello(protocolVersion, "test-1.0", mac, localState, null, lastAckedSequence, null, 0, TestData.T0),
            TestContext.Current.CancellationToken);

    public Task HeartbeatAsync(StationState state = StationState.Ready)
        => Connection.InvokeAsync(
            AgentProtocol.ServerMethods.Heartbeat,
            new StationStatus(state, null, null, 1.5m, 1024),
            TestContext.Current.CancellationToken);

    public Task<EventAck> ReportEventsAsync(params AgentEvent[] events)
        => ReportEventsAsync(new EventBatch(events));

    public Task<EventAck> ReportEventsAsync(EventBatch batch)
        => Connection.InvokeAsync<EventAck>(
            AgentProtocol.ServerMethods.ReportEvents,
            batch,
            TestContext.Current.CancellationToken);

    public Task ReportAlertAsync(AgentAlert alert)
        => Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportAlert,
            alert,
            TestContext.Current.CancellationToken);

    public Task CommandResultAsync(Guid commandId, CommandOutcome outcome, string? errorCode = null)
        => Connection.InvokeAsync(
            AgentProtocol.ServerMethods.CommandResult,
            new CommandResultMessage(commandId, outcome, errorCode),
            TestContext.Current.CancellationToken);

    /// <summary>Attende la chiusura della connessione (al massimo <paramref name="seconds"/> secondi reali).</summary>
    public async Task<bool> WaitClosedAsync(int seconds = 10)
    {
        var finished = await Task.WhenAny(Closed, Task.Delay(TimeSpan.FromSeconds(seconds), TestContext.Current.CancellationToken));
        return finished == Closed;
    }

    /// <summary>Genera un codice con <see cref="AgentAdminService"/> e lo presenta a <c>POST /agent/enroll</c>.</summary>
    public static async Task<EnrollResponse> EnrollAsync(UnderdomeServerFactory factory, int stationNumber, string mac = DefaultMac, string remoteIp = "192.168.1.50")
    {
        var code = await CreateCodeAsync(factory, stationNumber);
        var (status, body, _) = await PostEnrollAsync(factory, new EnrollRequest(code, mac, "test-1.0"), remoteIp);
        Assert.Equal(StatusCodes.Status200OK, status);
        return JsonSerializer.Deserialize<EnrollResponse>(body, JsonDefaults.Options)!;
    }

    /// <summary>Codice di registrazione in chiaro generato come dalla riga di comando.</summary>
    public static async Task<string> CreateCodeAsync(UnderdomeServerFactory factory, int stationNumber)
    {
        ArgumentNullException.ThrowIfNull(factory);
        using var scope = factory.Services.CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<AgentAdminService>();
        var code = await admin.CreateEnrollmentCodeAsync(stationNumber, Actor.System, "test", TestContext.Current.CancellationToken);
        return code!.Code;
    }

    /// <summary><c>POST /agent/enroll</c> con un IP remoto scelto; restituisce stato, corpo e <c>Cache-Control</c>.</summary>
    public static async Task<(int Status, string Body, string CacheControl)> PostEnrollAsync(UnderdomeServerFactory factory, object request, string remoteIp = "192.168.1.50")
    {
        ArgumentNullException.ThrowIfNull(factory);
        var json = request as string ?? JsonSerializer.Serialize(request, JsonDefaults.Options);
        var context = await factory.Server.SendAsync(http =>
        {
            http.Request.Method = HttpMethods.Post;
            http.Request.Path = AgentProtocol.EnrollPath;
            http.Request.ContentType = "application/json";
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
            http.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        });
        using var reader = new StreamReader(context.Response.Body);
        var body = await reader.ReadToEndAsync();
        return (context.Response.StatusCode, body, context.Response.Headers.CacheControl.ToString());
    }

    public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}
