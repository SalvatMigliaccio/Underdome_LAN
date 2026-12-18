using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Connection;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Agent.Tls;
using Underdome.Contracts.Agents;
using Underdome.Server.Tests.Support;

namespace Underdome.Agent.IntegrationTests.Support;

/// <summary>
/// Agente vero (servizi di <see cref="AgentHostBuilder"/>) collegato al server di prova (piano 037, par. 5.9).
/// Modalita' <c>CurrentUser</c> in <c>Development</c>, cartella dati temporanea, MAC fisso; trasporto verso il
/// <c>TestServer</c> della fabbrica (con un "cancello" per simulare il server irraggiungibile) oppure il trasporto
/// reale verso Kestrel HTTPS.
/// </summary>
internal sealed class AgentHarness : IAsyncDisposable
{
    public const string Mac = "02-AA-BB-CC-DD-01";

    private readonly string _root;
    private bool _started;

    private readonly FakeLogCollector _logs;

    private AgentHarness(IHost host, string root, TestServerHubConnectionFactory? transport, FakeLogCollector logs)
    {
        Host = host;
        _root = root;
        Transport = transport;
        _logs = logs;
    }

    public IHost Host { get; }

    /// <summary>Cartella dei dati e della cache: riusabile da un nuovo agente (riavvio, piano 045).</summary>
    public string Root => _root;

    /// <summary>Se vero, il Dispose non cancella <see cref="Root"/> (la cancella l'ultimo agente che la usa).</summary>
    public bool KeepRoot { get; set; }

    public TestServerHubConnectionFactory? Transport { get; }

    /// <summary>Eventi rifiutati dal server (registrati da un <see cref="IEventRejectionHandler"/> di prova).</summary>
    public IReadOnlyList<(AgentEvent Event, RejectedEvent Rejection)> Rejections =>
        [.. Services.GetRequiredService<RecordingRejections>().Items];

    /// <summary>Log dell'agente.</summary>
    public IReadOnlyList<FakeLogRecord> LogRecords => _logs.GetSnapshot();

    public IServiceProvider Services => Host.Services;

    public ServerLink Link => Services.GetRequiredService<ServerLink>();

    public IAgentJournal Journal => Services.GetRequiredService<IAgentJournal>();

    public ILocalStateStore State => Services.GetRequiredService<ILocalStateStore>();

    public IBootState Boot => Services.GetRequiredService<IBootState>();

    /// <summary>Agente verso il <c>TestServer</c> della fabbrica, con orologio condiviso.</summary>
    public static AgentHarness ForTestServer(
        UnderdomeServerFactory server,
        TimeProvider time,
        IDictionary<string, string?>? extra = null,
        Action<IServiceCollection>? configure = null,
        string? root = null)
    {
        root ??= NewRoot();
        var transport = new TestServerHubConnectionFactory(server);
        var settings = BaseSettings(root);
        settings["Agent:Server:Url"] = "https://localhost";
        settings["Agent:Tls:TrustDevelopmentCertificate"] = "true";
        Merge(settings, extra);
        return Build(settings, time, root, transport, services =>
        {
            services.AddSingleton<IHubConnectionFactory>(transport);
            services.AddSingleton<IAgentHttpHandlerFactory>(new TestServerHttpHandlerFactory(server));
            configure?.Invoke(services);
        });
    }

    /// <summary>Agente con il trasporto vero (SocketsHttpHandler e ClientWebSocket) e la CA fissata.</summary>
    public static AgentHarness ForRealServer(Uri server, string caFile, string caSha256)
    {
        var root = NewRoot();
        var settings = BaseSettings(root);
        settings["Agent:Server:Url"] = server.GetLeftPart(UriPartial.Authority);
        settings["Agent:Server:CaCertificateFile"] = caFile;
        settings["Agent:Server:CaSha256"] = caSha256;
        return Build(settings, TimeProvider.System, root, null, _ => { });
    }

    public async Task<int> EnrollAsync(string code, string server = "https://localhost", string? caFile = null, string? caSha = null)
    {
        var args = new List<string> { "--server", server, "--code", code };
        if (caFile is not null)
        {
            args.AddRange(["--ca-file", caFile, "--ca-sha256", caSha!]);
        }

        return await Services.GetRequiredService<EnrollCommand>().RunAsync(args, TestContext.Current.CancellationToken);
    }

    public async Task StartAsync()
    {
        await Host.StartAsync(TestContext.Current.CancellationToken);
        _started = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (_started)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Host.StopAsync(stop.Token);
        }

        if (Host is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
        else
        {
            Host.Dispose();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        for (var attempt = 0; attempt < 5 && !KeepRoot && Directory.Exists(_root); attempt++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                await Task.Delay(100);
            }
        }
    }

    private static AgentHarness Build(
        Dictionary<string, string?> settings,
        TimeProvider time,
        string root,
        TestServerHubConnectionFactory? transport,
        Action<IServiceCollection> configure)
    {
        var logs = new FakeLogCollector();
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = Environments.Development,
            ContentRootPath = root,
        });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Logging.AddProvider(new FakeLoggerProvider(logs));
        AgentHostBuilder.AddAgentCore(builder.Services, builder.Configuration);
        AgentHostBuilder.AddAgentRuntime(builder.Services);
        builder.Services.AddSingleton(time);
        builder.Services.AddSingleton<IMacAddressResolver>(new FixedMac());
        builder.Services.AddSingleton<RecordingRejections>();
        builder.Services.AddSingleton<IEventRejectionHandler>(sp => sp.GetRequiredService<RecordingRejections>());
        configure(builder.Services);
        return new AgentHarness(builder.Build(), root, transport, logs);
    }

    private static Dictionary<string, string?> BaseSettings(string root) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Agent:ServiceName"] = "Underdome.Agent.IntegrationTest",
        ["Agent:DataDirectory"] = Path.Combine(root, "data"),
        ["Agent:CacheDirectory"] = Path.Combine(root, "cache"),
        ["Agent:SessionMode"] = "CurrentUser",
        ["Agent:Journal:LastAliveIntervalSeconds"] = "30",
        ["Agent:Journal:ExecutedCommandsRetention"] = "500",
        ["Agent:Journal:GapThresholdSeconds"] = "30",
        ["Agent:Reconnect:DelaysSeconds:0"] = "1",
        ["Agent:Reconnect:DelaysSeconds:1"] = "2",
        ["Agent:Reconnect:DelaysSeconds:2"] = "5",
        ["Agent:Reconnect:DelaysSeconds:3"] = "10",
        ["Agent:Reconnect:DelaysSeconds:4"] = "30",
        ["Agent:Clock:WarnSkewSeconds"] = "60",
        ["Agent:Boot:WaitForServerSeconds"] = "20",
        ["Agent:Outbox:MaxBatchSize"] = "100",
        ["Agent:Outbox:RetryIntervalSeconds"] = "5",
        ["Agent:Alerts:MaxQueuedOffline"] = "50",
        ["Agent:Cleanup:StepTimeoutSeconds"] = "60",
        ["Agent:Cleanup:PartialCleanupAcknowledged"] = "false",
        ["Agent:Messages:PendingTtlMinutes"] = "5",
        ["Agent:StaffCall:MinIntervalSeconds"] = "30",
        ["Agent:Shell:ExecutablePath"] = "",
        ["Agent:Shell:RestartDelayMilliseconds"] = "500",
        ["Agent:Shell:CrashLoopThreshold"] = "5",
        ["Agent:Shell:CrashLoopWindowSeconds"] = "60",
        ["Agent:Shell:CrashLoopDelayMilliseconds"] = "2000",
        ["Agent:Shell:StartRetryDelayMilliseconds"] = "2000",
        ["Agent:Shell:ForeignShellExitTimeoutMilliseconds"] = "2000",
        ["Agent:Session:PollIntervalMilliseconds"] = "1000",
        ["Agent:Catalog:MaxItems"] = "500",
        ["Agent:Media:MaxBytes"] = "5242880",
        ["Agent:Installed:ScanIntervalMinutes"] = "10",
        ["Agent:Pipe:Name"] = "Underdome.Shell.Test." + Guid.NewGuid().ToString("N"),
        ["Agent:Pipe:HelloTimeoutSeconds"] = "5",
        ["Agent:Pipe:MaxRequestsPerSecond"] = "20",
        ["Agent:Pipe:SupervisedShellWaitMilliseconds"] = "2000",
        ["Agent:Launch:DebounceSeconds"] = "10",
        ["Agent:Launch:TimeoutSeconds"] = "900",
        ["Agent:Launch:AllowedSchemes:0"] = "steam",
        ["Agent:Launch:AllowedSchemes:1"] = "com.epicgames.launcher",
        ["Agent:Launch:AllowedSchemes:2"] = "battlenet",
        ["Agent:Launch:AllowedSchemes:3"] = "riotclient",
        ["Agent:Launch:ForbiddenHandlerExecutables:0"] = "cmd.exe",
        ["Agent:Launch:ForbiddenHandlerExecutables:1"] = "powershell.exe",
        ["Agent:Launch:ForbiddenHandlerExecutables:2"] = "rundll32.exe",
        // Piano 045: nomi finti, perche' "chiudi tutto" in CurrentUser non tocchi i launcher veri dello sviluppatore.
        ["Agent:Launch:LauncherProcessNames:Steam:0"] = "Underdome.Test.SteamLauncher.exe",
        ["Agent:Launch:LauncherProcessNames:Epic:0"] = "Underdome.Test.EpicLauncher.exe",
        ["Agent:Processes:ScanIntervalSeconds"] = "2",
        ["Agent:Close:GraceSeconds"] = "10",
        ["Agent:Close:ShellAckTimeoutSeconds"] = "2",
        ["Agent:Close:PollIntervalMilliseconds"] = "500",
        ["Agent:Shutdown:DelaySeconds"] = "5",
        ["Agent:ChildEnvironment:UserVariables:0"] = "USERNAME",
        ["Agent:ChildEnvironment:UserVariables:1"] = "USERPROFILE",
        ["Agent:ChildEnvironment:UserVariables:2"] = "APPDATA",
        ["Agent:ChildEnvironment:UserVariables:3"] = "LOCALAPPDATA",
        ["Agent:ChildEnvironment:UserVariables:4"] = "TEMP",
        ["Agent:ChildEnvironment:UserVariables:5"] = "TMP",
    };

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "underdome-tests", "agent-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Merge(Dictionary<string, string?> settings, IDictionary<string, string?>? extra)
    {
        if (extra is null)
        {
            return;
        }

        foreach (var (key, value) in extra)
        {
            settings[key] = value;
        }
    }

    internal sealed class RecordingRejections : IEventRejectionHandler
    {
        public ConcurrentQueue<(AgentEvent Event, RejectedEvent Rejection)> Items { get; } = new();

        public void OnRejected(AgentEvent agentEvent, RejectedEvent rejection) => Items.Enqueue((agentEvent, rejection));
    }

    private sealed class FixedMac : IMacAddressResolver
    {
        public Task<string?> ResolveAsync(Uri server, CancellationToken cancellationToken) => Task.FromResult<string?>(Mac);
    }
}

/// <summary>
/// Trasporto di <c>TestServer</c> per <see cref="HubConnectionFactory"/>: stesse opzioni (solo WebSocket, nessuna
/// negoziazione, token da <c>AccessTokenProvider</c>) e un cancello per simulare il server irraggiungibile.
/// Registra l'URL e l'intestazione di ogni handshake.
/// </summary>
internal sealed class TestServerHubConnectionFactory(UnderdomeServerFactory server) : IHubConnectionFactory
{
    public volatile bool Open = true;

    public ConcurrentQueue<(Uri Uri, string? Authorization)> Handshakes { get; } = new();

    public HubConnection Create(Uri hubUri, Func<Task<string?>> accessTokenProvider)
    {
        var testServer = server.Server;
        return new HubConnectionBuilder()
            .WithUrl(new Uri(testServer.BaseAddress, hubUri.PathAndQuery), o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.AccessTokenProvider = accessTokenProvider;
                o.HttpMessageHandlerFactory = _ => testServer.CreateHandler();
                o.WebSocketFactory = async (context, cancellationToken) =>
                {
                    if (!Open)
                    {
                        throw new HttpRequestException("Server di prova irraggiungibile (cancello chiuso).");
                    }

                    // Come il trasporto WebSocket del client .NET: token dal provider nell'intestazione.
                    var token = context.Options.AccessTokenProvider is { } provider ? await provider() : null;
                    var authorization = token is null ? null : "Bearer " + token;
                    Handshakes.Enqueue((context.Uri, authorization));
                    var client = testServer.CreateWebSocketClient();
                    client.ConfigureRequest = request =>
                    {
                        if (authorization is not null)
                        {
                            request.Headers.Authorization = authorization;
                        }

                        request.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.61");
                    };
                    return await client.ConnectAsync(context.Uri, cancellationToken);
                };
            })
            .Build();
    }
}

/// <summary><c>POST /agent/enroll</c> verso il <c>TestServer</c> con un IP remoto di prova.</summary>
internal sealed class TestServerHttpHandlerFactory(UnderdomeServerFactory server) : IAgentHttpHandlerFactory
{
    public HttpMessageHandler Create(ServerCertificateValidator validator) =>
        server.Server.CreateHandler(context => context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.61"));
}
