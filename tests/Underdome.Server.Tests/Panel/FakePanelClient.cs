using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

/// <summary>Client SignalR finto connesso a <c>/hubs/panel</c> con il cookie di sessione dell'operatore (piano 017).</summary>
internal sealed class FakePanelClient : IAsyncDisposable
{
    private readonly TaskCompletionSource<Exception?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private FakePanelClient(HubConnection connection)
    {
        Connection = connection;
        connection.Closed += error =>
        {
            _closed.TrySetResult(error);
            return Task.CompletedTask;
        };

        connection.On<PanelStationView>(nameof(IPanelClient.StationChanged), v => StationChanges.Enqueue(v));
        connection.On<AccessRequestView>(nameof(IPanelClient.AccessRequestCreated), v => AccessRequestsCreated.Enqueue(v));
        connection.On<AccessRequestResolutionView>(nameof(IPanelClient.AccessRequestResolved), v => AccessRequestsResolved.Enqueue(v));
        connection.On<BillView>(nameof(IPanelClient.SessionClosed), v => SessionsClosed.Enqueue(v));
        connection.On<AlertView>(nameof(IPanelClient.AlertRaised), v => AlertsRaised.Enqueue(v));
        connection.On<Guid, Guid, DateTimeOffset>(
            nameof(IPanelClient.AlertAcknowledged),
            (id, by, at) => AlertsAcknowledged.Enqueue((id, by, at)));
        connection.On<CommandStatusView>(nameof(IPanelClient.CommandStatusChanged), v => CommandStatuses.Enqueue(v));
        connection.On<long>(nameof(IPanelClient.CatalogUpdated), v => CatalogUpdates.Enqueue(v));
    }

    public HubConnection Connection { get; }

    public ConcurrentQueue<PanelStationView> StationChanges { get; } = new();

    public ConcurrentQueue<AccessRequestView> AccessRequestsCreated { get; } = new();

    public ConcurrentQueue<AccessRequestResolutionView> AccessRequestsResolved { get; } = new();

    public ConcurrentQueue<BillView> SessionsClosed { get; } = new();

    public ConcurrentQueue<AlertView> AlertsRaised { get; } = new();

    public ConcurrentQueue<(Guid AlertId, Guid AcknowledgedBy, DateTimeOffset AcknowledgedAt)> AlertsAcknowledged { get; } = new();

    public ConcurrentQueue<CommandStatusView> CommandStatuses { get; } = new();

    public ConcurrentQueue<long> CatalogUpdates { get; } = new();

    public Task<Exception?> Closed => _closed.Task;

    /// <summary>Effettua login dell'operatore, estrae il cookie e restituisce <c>(client, csrfToken, cookieHeader)</c>.</summary>
    public static async Task<(HttpClient Http, string CsrfToken, string CookieHeader)> LoginAsync(
        UnderdomeServerFactory factory,
        Guid operatorId,
        string pin)
    {
        var http = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: true);
        using var response = await http.PostAsJsonAsync(
            "/api/auth/login",
            new { operatorId, pin },
            TestContext.Current.CancellationToken).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken).ConfigureAwait(false),
            cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(false);
        var csrfToken = doc.RootElement.GetProperty("csrfToken").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(csrfToken));

        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join("; ", values.Select(v => v.Split(';', 2)[0]))
            : string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(cookies));

        return (http, csrfToken, cookies);
    }

    public static FakePanelClient Create(UnderdomeServerFactory factory, string? cookieHeader)
    {
        var server = factory.Server;
        var baseAddress = new Uri("https://localhost/");
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(baseAddress, PanelHub.HubPath), o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.WebSocketFactory = async (context, ct) =>
                {
                    var wsClient = server.CreateWebSocketClient();
                    wsClient.ConfigureRequest = request =>
                    {
                        request.Scheme = "https";
                        request.Host = new Microsoft.AspNetCore.Http.HostString("localhost");
                        if (!string.IsNullOrEmpty(cookieHeader))
                        {
                            request.Headers.Cookie = cookieHeader;
                        }
                    };
                    return await wsClient.ConnectAsync(context.Uri, ct).ConfigureAwait(false);
                };
            })
            .Build();
        return new FakePanelClient(connection);
    }

    public static async Task<FakePanelClient> ConnectAsync(UnderdomeServerFactory factory, string cookieHeader)
    {
        var client = Create(factory, cookieHeader);
        await client.Connection.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return client;
    }

    public static async Task<T> WaitForAsync<T>(
        ConcurrentQueue<T> queue,
        Func<T, bool> predicate,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            foreach (var item in queue)
            {
                if (predicate(item))
                {
                    return item;
                }
            }

            await Task.Delay(25, TestContext.Current.CancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException($"Nessun messaggio {typeof(T).Name} corrispondente ricevuto entro il timeout (ricevuti: {queue.Count}).");
    }

    public static HttpRequestMessage PostWithCsrf(string url, string csrfToken, object? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("X-CSRF-TOKEN", csrfToken);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    public async ValueTask DisposeAsync()
    {
        await Connection.DisposeAsync().ConfigureAwait(false);
    }
}
