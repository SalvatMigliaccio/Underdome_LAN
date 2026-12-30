using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Pipes;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Catalog;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Support;

/// <summary>Azioni del cliente finte: esito scelto dal test, chiamate registrate.</summary>
internal sealed class RecordingClientActions : IClientActions
{
    public ConcurrentQueue<string> Calls { get; } = new();

    public ClientActionResult Result { get; set; } = ClientActionResult.Accepted;

    public Task<ClientActionResult> RequestAccessAsync(CancellationToken cancellationToken) => Record(nameof(RequestAccessAsync));

    public Task<ClientActionResult> CancelAccessRequestAsync(CancellationToken cancellationToken) => Record(nameof(CancelAccessRequestAsync));

    public Task<ClientActionResult> EndSessionAsync(CancellationToken cancellationToken) => Record(nameof(EndSessionAsync));

    public Task<ClientActionResult> CallStaffAsync(CancellationToken cancellationToken) => Record(nameof(CallStaffAsync));

    private Task<ClientActionResult> Record(string name)
    {
        Calls.Enqueue(name);
        return Task.FromResult(Result);
    }
}

/// <summary>Avvio finto: registra gli id, esito scelto dal test.</summary>
internal sealed class RecordingLaunchService : ILaunchService
{
    public ConcurrentQueue<Guid> Calls { get; } = new();

    public ClientActionResult Result { get; set; } = ClientActionResult.Accepted;

    public Task<ClientActionResult> LaunchAsync(Guid catalogItemId, CancellationToken cancellationToken)
    {
        Calls.Enqueue(catalogItemId);
        return Task.FromResult(Result);
    }
}

/// <summary>Chiusura finta (piano 045): registra id ed esiti della shell, esito scelto dal test.</summary>
internal sealed class RecordingAppCloseService : IAppCloseService
{
    public ConcurrentQueue<Guid> Calls { get; } = new();

    public ConcurrentQueue<(Guid OperationId, int WindowsSignalled)> Done { get; } = new();

    public ClientActionResult Result { get; set; } = ClientActionResult.Accepted;

    public Task<ClientActionResult> CloseItemAsync(Guid catalogItemId, CancellationToken cancellationToken)
    {
        Calls.Enqueue(catalogItemId);
        return Task.FromResult(Result);
    }

    public void OnCloseWindowsDone(Guid operationId, int windowsSignalled) => Done.Enqueue((operationId, windowsSignalled));
}

/// <summary>Primo piano finto: ultimo pid riportato.</summary>
internal sealed class RecordingForegroundTracker : IForegroundTracker
{
    private int _processId = -1;

    public int? LastProcessId => Volatile.Read(ref _processId) is var v && v >= 0 ? v : null;

    public void OnForegroundReport(int? processId) => Volatile.Write(ref _processId, processId ?? -1);
}

/// <summary>Identità finta del processo client della pipe.</summary>
internal sealed class FakePipeIdentity : IPipeClientIdentity
{
    public int? ProcessId { get; set; }

    public Dictionary<int, int> Sessions { get; } = [];

    public Dictionary<int, string> Sids { get; } = [];

    public int? GetClientProcessId(NamedPipeServerStream pipe) => ProcessId;

    public int? GetSessionId(int processId) => Sessions.TryGetValue(processId, out var s) ? s : null;

    public string? GetUserSid(int processId) => Sids.GetValueOrDefault(processId);
}

/// <summary>
/// Router della pipe con componenti reali (stato, journal, catalogo, stima) su una coppia di named pipe locali senza ACL:
/// il test fa la parte della shell sul lato client.
/// </summary>
internal sealed class PipeKit : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Task<ShellDisconnectReason>? _run;

    public PipeKit(Action<AgentOptions>? configure = null)
    {
        Catalog = new CatalogKit();
        Unit = Catalog.Unit;
        Options = AgentUnit.Options(o =>
        {
            o.CacheDirectory = Path.GetTempPath();
            configure?.Invoke(o);
        });
        Pending = new PendingMessageStore(Unit.Time, Options);
        Notifier = new ShellNotifier(Unit.Link, Catalog.Store, Unit.ServerData, NullLogger<ShellNotifier>.Instance);
        Ticks = new SessionTickProducer(Unit.State, Unit.ServerData, Unit.Journal, Unit.Clock, Notifier, Unit.Time);
        Snapshots = new SnapshotBuilder(
            Unit.State, Unit.ServerData, Unit.Link, Catalog.Store, new ShellCatalogBuilder(Catalog.Store, Catalog.Media), Ticks, Pending, Options);
        Router = new ShellRequestRouter(
            Actions, Snapshots, Launch, Close,
            Foreground, Notifier, Unit.State, Unit.Link, Pending, Unit.Time, Options, NullLogger<ShellRequestRouter>.Instance);
    }

    public CatalogKit Catalog { get; }

    public AgentUnit.Kit Unit { get; }

    public Microsoft.Extensions.Options.IOptions<AgentOptions> Options { get; }

    public RecordingClientActions Actions { get; } = new();

    public RecordingLaunchService Launch { get; } = new();

    public RecordingAppCloseService Close { get; } = new();

    public RecordingForegroundTracker Foreground { get; } = new();

    public PendingMessageStore Pending { get; }

    public ShellNotifier Notifier { get; }

    public SessionTickProducer Ticks { get; }

    public SnapshotBuilder Snapshots { get; }

    public ShellRequestRouter Router { get; }

    public NamedPipeClientStream? Client { get; private set; }

    public Task<ShellDisconnectReason> Run => _run ?? throw new InvalidOperationException("Non avviato.");

    public async Task InitializeAsync() => await Catalog.InitializeAsync();

    /// <summary>Collega un client a una pipe nuova e avvia il router sul lato server.</summary>
    public async Task ConnectAsync()
    {
        var name = "underdome-test-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var wait = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        await Client.ConnectAsync(5000, TestContext.Current.CancellationToken);
        await wait;
        _run = Task.Run(async () =>
        {
            await using (server)
            {
                return await Router.RunAsync(server, _stop.Token);
            }
        });
    }

    public async Task HelloAsync()
    {
        await SendAsync(new ShellHello(Guid.NewGuid(), ShellProtocol.Version, "1.0.0"));
        await Notifier.WaitAttachedAsync();
    }

    public Task SendAsync(ShellMessage message) => SendRawAsync(JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web));

    public Task SendJsonAsync(string json) => SendRawAsync(Encoding.UTF8.GetBytes(json));

    public async Task SendRawAsync(byte[] payload)
    {
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        payload.CopyTo(frame, 4);
        await Client!.WriteAsync(frame, TestContext.Current.CancellationToken);
        await Client.FlushAsync(TestContext.Current.CancellationToken);
    }

    public async Task SendLengthOnlyAsync(int length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        await Client!.WriteAsync(header, TestContext.Current.CancellationToken);
        await Client.FlushAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Prossimo messaggio dalla pipe come JSON (null se l'agente ha chiuso).</summary>
    public async Task<JsonElement?> ReceiveAsync(TimeSpan? timeout = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
        var header = new byte[4];
        if (await Client!.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false, cts.Token) < 4)
        {
            return null;
        }

        var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header)];
        await Client.ReadExactlyAsync(body, cts.Token);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    /// <summary>Legge fino al primo messaggio del tipo indicato.</summary>
    public async Task<JsonElement> ReceiveTypeAsync(string type)
    {
        for (var i = 0; i < 50; i++)
        {
            var message = await ReceiveAsync() ?? throw new InvalidOperationException("Pipe chiusa prima di " + type);
            if (message.GetProperty("type").GetString() == type)
            {
                return message;
            }
        }

        throw new InvalidOperationException("Messaggio non ricevuto: " + type);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (Client is not null)
        {
            await Client.DisposeAsync();
        }

        if (_run is not null)
        {
            try
            {
                await _run.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                // Chiusura.
            }
        }

        Ticks.Dispose();
        await Catalog.DisposeAsync();
        _stop.Dispose();
    }
}

internal static class ShellNotifierTestExtensions
{
    public static async Task WaitAttachedAsync(this ShellNotifier notifier)
    {
        for (var i = 0; i < 500 && !notifier.IsShellConnected; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(notifier.IsShellConnected, "Shell non collegata dopo shellHello.");
    }
}

/// <summary>Stato locale di prova, da scrivere nel journal prima della prima lettura dello stato.</summary>
internal static class PipeStates
{
    public static LocalStationState Session(Guid sessionId, DateTimeOffset openedAt, DateTimeOffset? timeStartedAt, bool paused = false) =>
        new(
            timeStartedAt is null ? StationState.SessionOpen : StationState.InGame,
            sessionId,
            openedAt,
            timeStartedAt,
            paused,
            false,
            false,
            LocalAccessRequestStatus.Accepted,
            openedAt);
}
