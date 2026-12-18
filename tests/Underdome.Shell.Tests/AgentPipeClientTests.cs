using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Contracts.Shell;
using Underdome.Shell.Pipes;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: SC-01, AG-07 - piano 042, par. 5.4, criterio 4: verifica del server prima di ogni messaggio, poi shellHello.
public sealed class AgentPipeClientTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task VerifiedServer_ReceivesHelloFirst_ThenMessagesFlowBothWays()
    {
        var name = "Underdome.Shell.Tests." + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var identity = new FakePipeServerIdentity { Session = 0 };
        await using var client = NewClient(name, identity);
        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource<ShellMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ConnectionChanged += (_, c) => { if (c) { connected.TrySetResult(true); } };
        client.MessageReceived += (_, m) => received.TrySetResult(m);

        client.Start();
        await server.WaitForConnectionAsync(Ct).WaitAsync(Wait, Ct);

        var hello = await ReadAsync(server);
        Assert.Equal("shellHello", hello.GetProperty("type").GetString());
        Assert.Equal(ShellProtocol.Version, hello.GetProperty("protocolVersion").GetInt32());

        // Un messaggio nella direzione sbagliata si scarta; lo stato passa.
        await WriteAsync(server, new ForegroundReport(1));
        await WriteAsync(server, new StateChanged(Underdome.Contracts.Stations.StationState.Ready, null));
        Assert.True(await connected.Task.WaitAsync(Wait, Ct));
        Assert.IsType<StateChanged>(await received.Task.WaitAsync(Wait, Ct));
        Assert.True(client.IsConnected);

        // Il flush della pipe aspetta che l'altra parte legga: la lettura parte prima dell'invio.
        var request = Guid.NewGuid();
        var reading = ReadAsync(server);
        Assert.True(await client.SendAsync(new CallStaff(request), Ct).WaitAsync(Wait, Ct));
        var sent = await reading;
        Assert.Equal("callStaff", sent.GetProperty("type").GetString());
        Assert.Equal(request, sent.GetProperty("requestId").GetGuid());
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task UnverifiedServer_NothingSent()
    {
        var name = "Underdome.Shell.Tests." + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var identity = new FakePipeServerIdentity { Session = 1 };
        await using var client = NewClient(name, identity);

        // qa: l'attesa della connessione parte prima del client. Il client rifiuta il server e chiude subito: se chiudeva prima
        // di ConnectNamedPipe, il server riceveva "pipe in chiusura" (IOException, ERROR_NO_DATA) e il test falliva a caso.
        var connecting = server.WaitForConnectionAsync(Ct);
        client.Start();
        await connecting.WaitAsync(Wait, Ct);

        var buffer = new byte[4];
        var read = await server.ReadAtLeastAsync(buffer, 4, throwOnEndOfStream: false, Ct).AsTask().WaitAsync(Wait, Ct);
        Assert.Equal(0, read);
        Assert.True(client.RejectedServers >= 1);
        Assert.False(client.IsConnected);
        Assert.False(await client.SendAsync(new CallStaff(Guid.NewGuid()), Ct));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task HelloRejected_NotConnected()
    {
        var name = "Underdome.Shell.Tests." + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await using var client = NewClient(name, new FakePipeServerIdentity { Session = 0 });
        var changes = new List<bool>();
        client.ConnectionChanged += (_, c) => changes.Add(c);

        client.Start();
        await server.WaitForConnectionAsync(Ct).WaitAsync(Wait, Ct);
        var hello = await ReadAsync(server);
        await WriteAsync(server, new RequestResult(hello.GetProperty("requestId").GetGuid(), ShellRequestOutcome.Rejected, ShellProtocol.ErrorCodes.ProtocolMismatch));

        var buffer = new byte[4];
        Assert.Equal(0, await server.ReadAtLeastAsync(buffer, 4, throwOnEndOfStream: false, Ct).AsTask().WaitAsync(Wait, Ct));
        Assert.Empty(changes);
        Assert.False(client.IsConnected);
    }

    private static AgentPipeClient NewClient(string name, FakePipeServerIdentity identity) =>
        new(name, TimeSpan.FromMilliseconds(100), identity, new PipeServerVerifier(identity, string.Empty, isDevelopment: false), "1.0.0", NullLogger.Instance);

    private static async Task<JsonElement> ReadAsync(Stream stream)
    {
        var frame = await PipeFraming.ReadFrameAsync(stream, Ct).WaitAsync(Wait, Ct);
        Assert.NotNull(frame);
        using var document = JsonDocument.Parse(frame);
        return document.RootElement.Clone();
    }

    private static Task WriteAsync(Stream stream, ShellMessage message) =>
        PipeFraming.WriteFrameAsync(stream, ShellMessageCodec.Encode(message), Ct);
}
