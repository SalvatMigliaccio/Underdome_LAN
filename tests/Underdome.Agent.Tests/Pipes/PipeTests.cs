using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Pipes;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Pipes;

// Req: SC-01 - piano 041, criteri 1 e 8.
public sealed class ShellPipeServerTests
{
    private static SecurityIdentifier CurrentUser => WindowsIdentity.GetCurrent().User!;

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task CreatedPipe_HasExactlyTheAcl_SingleInstance_ClientCanConnect()
    {
        var name = "underdome-acl-" + Guid.NewGuid().ToString("N");
        await using var pipe = ShellPipeSecurity.Create(name, CurrentUser);

        var rules = pipe.GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToList();

        Assert.True(pipe.GetAccessControl().AreAccessRulesProtected);
        Assert.Equal(3, rules.Count);
        var system = Assert.Single(rules, r => r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)));
        Assert.Equal((AccessControlType.Allow, PipeAccessRights.FullControl), (system.AccessControlType, system.PipeAccessRights));
        var client = Assert.Single(rules, r => r.IdentityReference.Equals(CurrentUser));
        Assert.Equal(AccessControlType.Allow, client.AccessControlType);
        Assert.Equal(PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, client.PipeAccessRights);
        Assert.Equal((PipeAccessRights)0, client.PipeAccessRights & PipeAccessRights.CreateNewInstance);
        var network = Assert.Single(rules, r => r.IdentityReference.Equals(ShellPipeSecurity.NetworkSid));
        Assert.Equal((AccessControlType.Deny, PipeAccessRights.FullControl), (network.AccessControlType, network.PipeAccessRights));

        // Una sola istanza: una seconda creazione con lo stesso nome fallisce.
        Assert.ThrowsAny<Exception>(() => ShellPipeSecurity.Create(name, CurrentUser).Dispose());

        // I diritti del cliente bastano per collegarsi in lettura/scrittura.
        await using var connecting = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var wait = pipe.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        await connecting.ConnectAsync(5000, TestContext.Current.CancellationToken);
        await wait;
        Assert.True(pipe.IsConnected);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task NameAlreadyTaken_PipeSquattedAlert_NoUnhandledException()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var name = kit.Options.Value.Pipe.Name;
        await using var squatter = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var server = NewServer(kit, new FakePipeIdentity(), new FakeSessionTracker(null));

        await server.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitAsync(() => kit.Catalog.Alerts().Any(a => a.Code == "pipe-squatted"), "avviso pipe-squatted");
            Assert.False(server.IsListening);
            Assert.False(server.ExecuteTask!.IsFaulted);
        }
        finally
        {
            await server.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task WrongProcess_DisconnectedBeforeReading_AlertOnceInTwoAttempts()
    {
        await using var kit = new PipeKit(o => o.Shell.ExecutablePath = @"C:\Underdome\Shell\Underdome.Shell.exe");
        await kit.InitializeAsync();
        var processes = new FakeProcesses(kit.Unit.Time);
        var pid = processes.AddRunning(@"C:\Users\Cliente\evil.exe", 1);
        var identity = new FakePipeIdentity { ProcessId = pid, Sessions = { [pid] = 1 }, Sids = { [pid] = "S-1-5-21-1" } };
        var supervised = new SupervisedShellProcess();
        supervised.Set(pid); // stesso PID: il rifiuto viene dal percorso (piano 041)
        var server = NewServer(kit, identity, new FakeSessionTracker(new ClientSession(1, "S-1-5-21-1", "Cliente")), processes, supervised);

        await server.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitAsync(() => server.IsListening, "pipe in ascolto");
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await using var client = new NamedPipeClientStream(".", kit.Options.Value.Pipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(5000, TestContext.Current.CancellationToken);
                var buffer = new byte[4];
                Assert.Equal(0, await client.ReadAtLeastAsync(buffer, 4, throwOnEndOfStream: false, TestContext.Current.CancellationToken));
            }

            await WaitAsync(() => server.RejectedCount == 2, "due rifiuti");
            Assert.Single(kit.Catalog.Alerts(), a => a.Code == "pipe-client-rejected");
        }
        finally
        {
            await server.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    private static ShellPipeServer NewServer(
        PipeKit kit,
        FakePipeIdentity identity,
        FakeSessionTracker sessions,
        FakeProcesses? processes = null,
        SupervisedShellProcess? supervised = null,
        Microsoft.Extensions.Logging.ILogger<ShellPipeServer>? logger = null)
    {
        supervised ??= new SupervisedShellProcess();
        return new(
            new FakeAccounts(CurrentUser),
            identity,
            new PipeClientVerifier(identity, processes ?? new FakeProcesses(kit.Unit.Time), sessions, supervised, kit.Options),
            kit.Router,
            new Underdome.Agent.Processes.ConnectedShellProcess(),
            supervised,
            kit.Unit.Alerts,
            kit.Unit.Time,
            kit.Options,
            logger ?? NullLogger<ShellPipeServer>.Instance);
    }

    // Req: AG-08, SC-01 - piano 054, par. 5.2, criterio 7: corsa al riavvio e shell sorvegliata sostituita.
    private sealed class SupervisedRig : IAsyncDisposable
    {
        public const string ShellPath = @"C:\Underdome\Shell\Underdome.Shell.exe";

        private SupervisedRig(PipeKit kit)
        {
            Kit = kit;
            Pid = Processes.AddRunning(ShellPath, 1);
            Other = Processes.AddRunning(ShellPath, 1);
            Identity = new FakePipeIdentity { ProcessId = Pid, Sessions = { [Pid] = 1, [Other] = 1 }, Sids = { [Pid] = "S-1-5-21-1", [Other] = "S-1-5-21-1" } };
            Server = NewServer(kit, Identity, new FakeSessionTracker(new ClientSession(1, "S-1-5-21-1", "Cliente")), Processes, Supervised, Logger);
        }

        public PipeKit Kit { get; }

        public FakeProcesses Processes { get; } = new(TimeProvider.System);

        public SupervisedShellProcess Supervised { get; } = new();

        public Microsoft.Extensions.Logging.Testing.FakeLogger<ShellPipeServer> Logger { get; } = new();

        public FakePipeIdentity Identity { get; }

        public int Pid { get; }

        public int Other { get; }

        public ShellPipeServer Server { get; }

        public static async Task<SupervisedRig> StartAsync()
        {
            var kit = new PipeKit(o => o.Shell.ExecutablePath = ShellPath);
            await kit.InitializeAsync();
            var rig = new SupervisedRig(kit);
            await rig.Server.StartAsync(TestContext.Current.CancellationToken);
            await WaitAsync(() => rig.Server.IsListening, "pipe in ascolto");
            return rig;
        }

        public async Task<NamedPipeClientStream> ConnectAsync()
        {
            var client = new NamedPipeClientStream(".", Kit.Options.Value.Pipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(5000, TestContext.Current.CancellationToken);
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            await Server.StopAsync(CancellationToken.None);
            Server.Dispose();
            await Kit.DisposeAsync();
        }
    }

    [Fact]
    [Trait("Req", "AG-08")]
    [Trait("Req", "SC-01")]
    public async Task ShellConnectsBeforePidPublished_AcceptedAtSecondCheck_NoRejectionNoAlert()
    {
        await using var rig = await SupervisedRig.StartAsync();
        await using var client = await rig.ConnectAsync();

        await Task.Delay(200, TestContext.Current.CancellationToken);
        rig.Supervised.Set(rig.Pid);
        await WriteHelloAsync(client);
        await WaitAsync(() => rig.Kit.Notifier.IsShellConnected, "shell collegata");

        Assert.Equal(0, rig.Server.RejectedCount);
        Assert.DoesNotContain(rig.Kit.Catalog.Alerts(), a => a.Code == "pipe-client-rejected");
        Assert.DoesNotContain(rig.Logger.Collector.GetSnapshot(), r => r.Id.Id == 1853);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task OtherPidSupervised_RejectedImmediately_NotSupervisedShell()
    {
        await using var rig = await SupervisedRig.StartAsync();
        rig.Supervised.Set(rig.Other);
        var started = rig.Kit.Unit.Time.GetTimestamp();

        await using var client = await rig.ConnectAsync();
        var buffer = new byte[4];
        Assert.Equal(0, await client.ReadAtLeastAsync(buffer, 4, throwOnEndOfStream: false, TestContext.Current.CancellationToken));

        await WaitAsync(() => rig.Server.RejectedCount == 1, "rifiuto");
        var record = Assert.Single(rig.Logger.Collector.GetSnapshot(), r => r.Id.Id == 1853);
        Assert.Contains("not-supervised-shell", record.Message, StringComparison.Ordinal);

        // Nessuna attesa: l'orologio finto non e' stato fatto avanzare.
        Assert.Equal(TimeSpan.Zero, rig.Kit.Unit.Time.GetElapsedTime(started));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task NoPidPublishedWithinWait_Rejected()
    {
        await using var rig = await SupervisedRig.StartAsync();
        await using var client = await rig.ConnectAsync();

        for (var i = 0; i < 100 && rig.Server.RejectedCount == 0; i++)
        {
            rig.Kit.Unit.Time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, rig.Server.RejectedCount);
        await WaitAsync(() => rig.Kit.Unit.Alerts.Count > 0, "avviso");
        Assert.Single(rig.Kit.Catalog.Alerts(), a => a.Code == "pipe-client-rejected");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task SupervisedPidChangesWhileConnected_ConnectionClosed_Superseded()
    {
        await using var rig = await SupervisedRig.StartAsync();
        rig.Supervised.Set(rig.Pid);
        await using var client = await rig.ConnectAsync();
        await WriteHelloAsync(client);
        await WaitAsync(() => rig.Kit.Notifier.IsShellConnected, "shell collegata");

        rig.Supervised.Set(rig.Other);

        await WaitAsync(() => rig.Logger.Collector.GetSnapshot().Any(r => r.Id.Name == "PipeClientSuperseded"), "connessione chiusa");
        await WaitAsync(() => !rig.Kit.Notifier.IsShellConnected, "shell scollegata");
        Assert.Equal(0, rig.Server.RejectedCount);
    }

    private static async Task WriteHelloAsync(NamedPipeClientStream client)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes<ShellMessage>(new ShellHello(Guid.NewGuid(), ShellProtocol.Version, "1.0.0"), JsonSerializerOptions.Web);
        var frame = new byte[4 + payload.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        payload.CopyTo(frame, 4);
        await client.WriteAsync(frame, TestContext.Current.CancellationToken);
        await client.FlushAsync(TestContext.Current.CancellationToken);
    }

    private static async Task WaitAsync(Func<bool> condition, string description)
    {
        for (var i = 0; i < 500; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Fail("Condizione non raggiunta: " + description);
    }
}

// Req: SC-01 - piano 041, criterio 2.
public sealed class PipeClientVerifierTests
{
    private const string ShellPath = @"C:\Underdome\Shell\Underdome.Shell.exe";
    private const string ClientSid = "S-1-5-21-100-200-300-1001";

    public static TheoryData<string, string, int, string, bool, string> Cases => new()
    {
        { "percorso diverso", @"C:\Users\Cliente\Desktop\Underdome.Shell.exe", 2, ClientSid, false, "path-mismatch" },
        { "sessione diversa", ShellPath, 3, ClientSid, false, "session-mismatch" },
        { "SID diverso", ShellPath, 2, "S-1-5-21-100-200-300-1002", false, "user-mismatch" },
        { "tutto giusto", ShellPath, 2, ClientSid, true, "ok" },
        { "maiuscole diverse nel percorso", ShellPath.ToUpperInvariant(), 2, ClientSid, true, "ok" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Req", "SC-01")]
    public void Verify_ChecksPathSessionAndUser(string label, string imagePath, int sessionId, string sid, bool accepted, string reason)
    {
        var processes = new FakeProcesses(TimeProvider.System);
        var pid = processes.AddRunning(imagePath, sessionId);
        var identity = new FakePipeIdentity { Sessions = { [pid] = sessionId }, Sids = { [pid] = sid } };
        var verifier = new PipeClientVerifier(
            identity, processes, new FakeSessionTracker(new ClientSession(2, ClientSid, "Cliente")), Supervised(pid), AgentUnit.Options(o => o.Shell.ExecutablePath = ShellPath));

        var result = verifier.Verify(pid);

        Assert.True(accepted == result.Accepted, label);
        Assert.Equal(reason, result.Reason);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Verify_NoClientSessionOrNoShellConfigured_Rejected()
    {
        var processes = new FakeProcesses(TimeProvider.System);
        var pid = processes.AddRunning(ShellPath, 2);
        var identity = new FakePipeIdentity { Sessions = { [pid] = 2 }, Sids = { [pid] = ClientSid } };

        Assert.Equal("no-client-session", new PipeClientVerifier(identity, processes, new FakeSessionTracker(null), Supervised(pid), AgentUnit.Options(o => o.Shell.ExecutablePath = ShellPath)).Verify(pid).Reason);
        Assert.Equal("shell-not-configured", new PipeClientVerifier(identity, processes, new FakeSessionTracker(new ClientSession(2, ClientSid, "Cliente")), Supervised(pid), AgentUnit.Options()).Verify(pid).Reason);
        Assert.Equal("unknown-process", new PipeClientVerifier(identity, processes, new FakeSessionTracker(null), Supervised(pid), AgentUnit.Options()).Verify(null).Reason);
    }

    // Req: SC-01, AG-07 - piano 054, par. 5.2, criterio 5: solo la shell sorvegliata.
    [Fact]
    [Trait("Req", "SC-01")]
    public void Verify_RightPathSessionAndUser_ButNotSupervised_Rejected_ThenSupervisedAccepted()
    {
        var processes = new FakeProcesses(TimeProvider.System);
        var pid = processes.AddRunning(ShellPath, 2);
        var identity = new FakePipeIdentity { Sessions = { [pid] = 2 }, Sids = { [pid] = ClientSid } };
        var supervised = new SupervisedShellProcess();
        supervised.Set(pid + 100);
        var verifier = new PipeClientVerifier(
            identity, processes, new FakeSessionTracker(new ClientSession(2, ClientSid, "Cliente")), supervised, AgentUnit.Options(o => o.Shell.ExecutablePath = ShellPath));

        Assert.Equal(PipeClientVerification.NotSupervisedShell, verifier.Verify(pid).Reason);

        supervised.Clear(pid + 100);
        Assert.Equal(PipeClientVerification.NotSupervisedShell, verifier.Verify(pid).Reason);

        supervised.Set(pid);
        Assert.Equal(PipeClientVerification.Ok, verifier.Verify(pid));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Verify_NotSupervisedComesAfterNoSessionAndBeforePath()
    {
        var processes = new FakeProcesses(TimeProvider.System);
        var pid = processes.AddRunning(@"C:\Users\Cliente\evil.exe", 2);
        var identity = new FakePipeIdentity { Sessions = { [pid] = 2 }, Sids = { [pid] = ClientSid } };
        var options = AgentUnit.Options(o => o.Shell.ExecutablePath = ShellPath);

        Assert.Equal("no-client-session", new PipeClientVerifier(identity, processes, new FakeSessionTracker(null), new SupervisedShellProcess(), options).Verify(pid).Reason);
        Assert.Equal(
            PipeClientVerification.NotSupervisedShell,
            new PipeClientVerifier(identity, processes, new FakeSessionTracker(new ClientSession(2, ClientSid, "Cliente")), new SupervisedShellProcess(), options).Verify(pid).Reason);
        Assert.Equal("path-mismatch", new PipeClientVerifier(identity, processes, new FakeSessionTracker(new ClientSession(2, ClientSid, "Cliente")), Supervised(pid), options).Verify(pid).Reason);
    }

    private static SupervisedShellProcess Supervised(int pid)
    {
        var supervised = new SupervisedShellProcess();
        supervised.Set(pid);
        return supervised;
    }
}

// Req: AG-07, SC-01 - piano 041, criteri 3 e 4.
public sealed class PipeProtocolTests
{
    private static readonly string[] ShellToAgent =
    [
        "shellHello", "getSnapshot", "requestAccess", "cancelAccessRequest", "launchItem", "closeItem", "endSession", "callStaff",
        "foregroundReport", "closeWindowsDone",
    ];

    private static readonly string[] NotInbound =
    [
        "result", "snapshot", "stateChanged", "sessionTick", "catalogChanged", "launchProgress", "foregroundChanged", "showMessage",
        "accessRequestChanged", "connectivityChanged", "closeWindows", "shellInfo", "agentLinkChanged",
    ];

    [Fact]
    [Trait("Req", "AG-07")]
    public void GoldenFixtures_ShellToAgentAccepted_OthersRejectedAsWrongDirection()
    {
        var directory = FixtureDirectory();
        foreach (var type in ShellToAgent)
        {
            Assert.True(ShellMessageCodec.TryDecodeInbound(File.ReadAllBytes(Path.Combine(directory, type + ".json")), out var message, out _), type);
            Assert.Equal(type, JsonDocument.Parse(ShellMessageCodec.Encode(message!)).RootElement.GetProperty("type").GetString());
        }

        foreach (var type in NotInbound)
        {
            Assert.False(ShellMessageCodec.TryDecodeInbound(File.ReadAllBytes(Path.Combine(directory, type + ".json")), out _, out var reason), type);
            Assert.Equal("wrong-direction", reason);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65537)]
    [Trait("Req", "SC-01")]
    public async Task ReadFrame_LengthOutOfRange_Violation(int length)
    {
        using var stream = new MemoryStream();
        var header = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header, length);
        stream.Write(header);
        stream.Position = 0;

        await Assert.ThrowsAsync<PipeProtocolException>(() => PipeFraming.ReadFrameAsync(stream, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65537)]
    [Trait("Req", "SC-01")]
    public async Task Router_LengthOutOfRange_Disconnects(int length)
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        await kit.ConnectAsync();
        await kit.HelloAsync();

        await kit.SendLengthOnlyAsync(length);

        Assert.Equal(ShellDisconnectReason.FramingViolation, await kit.Run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task Router_InvalidUnknownWrongDirection_DiscardedThenDisconnectedAtSixth()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        await kit.ConnectAsync();
        await kit.HelloAsync();

        string[] bad =
        [
            "{not json",
            """{"type":"runCommand","command":"cmd.exe"}""",
            """{"type":"stateChanged","state":"Ready","sessionId":null}""",
            """{"type":"launchItem","requestId":"11111111-1111-1111-1111-111111111111"}""",
            """{"type":"shellHello","requestId":"11111111-1111-1111-1111-111111111111","protocolVersion":1,"shellVersion":"1"}""",
        ];
        foreach (var json in bad)
        {
            await kit.SendJsonAsync(json);
        }

        // Cinque scarti: la connessione resta aperta e risponde.
        var id = Guid.NewGuid();
        await kit.SendAsync(new CallStaff(id));
        var result = await kit.ReceiveTypeAsync(ShellMessageTypes.Result);
        Assert.Equal(id, result.GetProperty("requestId").GetGuid());
        Assert.False(kit.Run.IsCompleted);

        await kit.SendJsonAsync("""{"type":"closeWindows","operationId":"11111111-1111-1111-1111-111111111111","processIds":[4]}""");

        Assert.Equal(ShellDisconnectReason.TooManyDiscards, await kit.Run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task NoHelloFor5Seconds_Disconnected()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        await kit.ConnectAsync();

        for (var i = 0; i < 50 && !kit.Run.IsCompleted; i++)
        {
            kit.Unit.Time.Advance(TimeSpan.FromMilliseconds(200));
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Equal(ShellDisconnectReason.HelloTimeout, await kit.Run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(kit.Notifier.IsShellConnected);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task HelloVersion2_RejectedProtocolMismatch_Disconnected()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        await kit.ConnectAsync();
        var id = Guid.NewGuid();

        await kit.SendAsync(new ShellHello(id, 2, "2.0.0"));

        var result = (await kit.ReceiveAsync())!.Value;
        Assert.Equal("result", result.GetProperty("type").GetString());
        Assert.Equal(id, result.GetProperty("requestId").GetGuid());
        Assert.Equal("Rejected", result.GetProperty("outcome").GetString());
        Assert.Equal(ShellProtocol.ErrorCodes.ProtocolMismatch, result.GetProperty("errorCode").GetString());
        Assert.Equal(ShellDisconnectReason.ProtocolMismatch, await kit.Run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task MoreThanMaxRequestsPerSecond_RateLimited()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        await kit.ConnectAsync();
        await kit.HelloAsync();

        // Il tempo finto non avanza: tutte nello stesso secondo (la stretta di mano non conta).
        var ids = Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            await kit.SendAsync(new CallStaff(id));
        }

        var last = default(JsonElement);
        for (var received = 0; received < 21;)
        {
            var message = (await kit.ReceiveAsync())!.Value;
            if (message.GetProperty("type").GetString() == "result")
            {
                received++;
                last = message;
            }
        }

        Assert.Equal(ids[^1], last.GetProperty("requestId").GetGuid());
        Assert.Equal(ShellProtocol.ErrorCodes.RateLimited, last.GetProperty("errorCode").GetString());
        Assert.Equal(20, kit.Actions.Calls.Count);
    }

    private static string FixtureDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Underdome.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "tests", "fixtures", "shell-protocol");
    }
}

// Req: AG-07, FE-09, FE-10, CV-03, AG-03 - piano 041, criteri 5 e 7.
public sealed class ShellRoutingTests
{
    [Fact]
    [Trait("Req", "AG-07")]
    [Trait("Req", "FE-10")]
    public async Task Handshake_StateAndConnectivityFirst_RequestsRouted_SnapshotWithoutCommands()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config(), ct);
        var game = CatalogSamples.Item("Fortnite", launchCommand: @"D:\Games\Fortnite\fn.exe");
        await kit.Catalog.Store.ReplaceAsync(7, [CatalogItemValidator.Validate(game).Item!], ct);
        await kit.Catalog.Store.SetInstalledAsync(new Dictionary<Guid, bool> { [game.Id] = true }, AgentUnit.T0, ct);
        kit.Unit.Link.IsOnline = true;
        await kit.ConnectAsync();

        await kit.SendAsync(new ShellHello(Guid.NewGuid(), ShellProtocol.Version, "1.0.0"));
        Assert.Equal("stateChanged", (await kit.ReceiveAsync())!.Value.GetProperty("type").GetString());
        var connectivity = (await kit.ReceiveAsync())!.Value;
        Assert.Equal("connectivityChanged", connectivity.GetProperty("type").GetString());
        Assert.True(connectivity.GetProperty("serverOnline").GetBoolean());

        var snapshotId = Guid.NewGuid();
        await kit.SendAsync(new GetSnapshot(snapshotId));
        var snapshot = await kit.ReceiveTypeAsync(ShellMessageTypes.Snapshot);
        Assert.Equal(snapshotId, snapshot.GetProperty("requestId").GetGuid());
        var body = snapshot.GetProperty("snapshot");
        Assert.Equal(4, body.GetProperty("stationNumber").GetInt32());
        Assert.Equal(7, body.GetProperty("catalogVersion").GetInt64());
        Assert.Equal("Fortnite", Assert.Single(body.GetProperty("catalog").EnumerateArray()).GetProperty("name").GetString());
        var raw = snapshot.GetRawText();
        Assert.DoesNotContain("launchCommand", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("launchArguments", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("executableMatchers", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fn.exe", raw, StringComparison.OrdinalIgnoreCase);

        var requestId = Guid.NewGuid();
        await kit.SendAsync(new RequestAccess(requestId));
        var result = await kit.ReceiveTypeAsync(ShellMessageTypes.Result);
        Assert.Equal(requestId, result.GetProperty("requestId").GetGuid());
        Assert.Equal("Accepted", result.GetProperty("outcome").GetString());

        var launchId = Guid.NewGuid();
        await kit.SendAsync(new LaunchItem(launchId, game.Id));
        var launch = await kit.ReceiveTypeAsync(ShellMessageTypes.Result);
        Assert.Equal(launchId, launch.GetProperty("requestId").GetGuid());
        Assert.Equal("Accepted", launch.GetProperty("outcome").GetString());
        Assert.Equal([game.Id], kit.Launch.Calls);

        // Piano 045: closeItem va alla chiusura (risposta subito), closeWindowsDone torna alla chiusura senza risposta.
        var closeId = Guid.NewGuid();
        await kit.SendAsync(new CloseItem(closeId, game.Id));
        var close = await kit.ReceiveTypeAsync(ShellMessageTypes.Result);
        Assert.Equal(closeId, close.GetProperty("requestId").GetGuid());
        Assert.Equal("Accepted", close.GetProperty("outcome").GetString());
        Assert.Equal([game.Id], kit.Close.Calls);
        var operationId = Guid.NewGuid();
        await kit.SendAsync(new CloseWindowsDone(operationId, 2));

        await kit.SendAsync(new ForegroundReport(4242));
        await kit.SendAsync(new EndSession(Guid.NewGuid()));
        await kit.ReceiveTypeAsync(ShellMessageTypes.Result);
        Assert.Equal(4242, kit.Foreground.LastProcessId);
        Assert.Equal((operationId, 2), Assert.Single(kit.Close.Done));
        Assert.Equal(["RequestAccessAsync", "EndSessionAsync"], kit.Actions.Calls);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task ShowMessageWhileDisconnected_DeliveredRightAfterHandshake()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var message = new ShowMessage("Chiudiamo tra 10 minuti", AgentUnit.T0);

        // Come StationCommandHandler (038): consegna fallita → messaggio in attesa.
        Assert.False(kit.Notifier.ShowMessage(message));
        kit.Pending.Set(message);
        await kit.ConnectAsync();
        await kit.SendAsync(new ShellHello(Guid.NewGuid(), ShellProtocol.Version, "1.0.0"));

        var types = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            types.Add((await kit.ReceiveAsync())!.Value.GetProperty("type").GetString()!);
        }

        Assert.Equal(["stateChanged", "connectivityChanged", "showMessage"], types);
        Assert.Null(kit.Pending.Peek());
    }

    [Fact]
    [Trait("Req", "CV-03")]
    public async Task DenyAccessExpired_AccessRequestChangedExpired()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        await kit.ConnectAsync();
        await kit.HelloAsync();
        var bridge = new ShellStateBridge(kit.Unit.State, kit.Notifier);
        var pending = LocalStationState.Initial(AgentUnit.T0) with { State = StationState.AccessRequested, AccessRequestStatus = LocalAccessRequestStatus.Pending };

        bridge.OnStateChanged(this, new LocalStateChangedEventArgs(pending, pending with { State = StationState.Ready, AccessRequestStatus = LocalAccessRequestStatus.Expired }));

        var changed = await kit.ReceiveTypeAsync(ShellMessageTypes.AccessRequestChanged);
        Assert.Equal("Expired", changed.GetProperty("status").GetString());
    }

    [Fact]
    [Trait("Req", "FE-09")]
    public async Task CatalogUpdatedAndConnectivity_ForwardedWhileConnected()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        await kit.Notifier.StartAsync(TestContext.Current.CancellationToken);
        await kit.ConnectAsync();
        await kit.HelloAsync();

        await kit.Catalog.Store.ReplaceAsync(9, [], TestContext.Current.CancellationToken);
        var catalog = await kit.ReceiveTypeAsync(ShellMessageTypes.CatalogChanged);
        Assert.Equal(9, catalog.GetProperty("catalogVersion").GetInt64());

        kit.Unit.Link.RaiseHello(AgentUnit.Hello(AgentUnit.T0));
        var online = await kit.ReceiveTypeAsync(ShellMessageTypes.ConnectivityChanged);
        Assert.True(online.GetProperty("serverOnline").GetBoolean());
        await kit.Notifier.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    [Trait("Req", "NF-03")]
    public async Task Outbox_Full_DropsOldestSessionTickFirst()
    {
        using var outbox = new ShellOutbox();
        outbox.Enqueue(new StateChanged(StationState.Ready, null));
        var tick = new SessionTick(Guid.NewGuid(), true, false, 1, 1, true, AgentUnit.T0);
        for (var i = 1; i < ShellOutbox.Capacity; i++)
        {
            outbox.Enqueue(new SessionTickNotification(tick with { EffectiveSeconds = i }));
        }

        outbox.Enqueue(new ConnectivityChanged(true));

        Assert.Equal(ShellOutbox.Capacity, outbox.Count);
        Assert.Equal(1, outbox.Dropped);
        var first = await outbox.DequeueAsync(TestContext.Current.CancellationToken);
        Assert.IsType<StateChanged>(first);
        var second = Assert.IsType<SessionTickNotification>(await outbox.DequeueAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, second.Tick.EffectiveSeconds);
    }
}

// Req: TR-07, TR-01, TR-05, AG-02, NF-03 - piano 041, criterio 6.
public sealed class SessionTickProducerTests
{
    private static readonly Guid SessionId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    [Trait("Req", "TR-07")]
    [Trait("Req", "TR-01")]
    public async Task ServerView_FrozenRateWins_150Cents()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var now = AgentUnit.T0;
        await kit.Unit.Journal.SaveStateAsync(PipeStates.Session(SessionId, now.AddHours(-1), now.AddMinutes(-40)), ct);
        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config() with { RateCentsPerHour = 500, MinimumMinutes = 30 }, ct);
        await kit.Unit.ServerData.SaveSessionAsync(View(timeStarted: now.AddMinutes(-40), paused: false, effectiveSeconds: 1200, serverTime: now.AddMinutes(-10), rate: 300), ct);

        var tick = await kit.Ticks.ComputeAsync(ct);

        Assert.NotNull(tick);
        Assert.Equal(1800, tick.EffectiveSeconds);
        Assert.Equal(150, tick.EstimatedAmountCents);
        Assert.False(tick.IsEstimate);
        Assert.True(tick.TimeStarted);
    }

    [Fact]
    [Trait("Req", "TR-05")]
    public async Task ServerViewPaused_SecondsUnchanged()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var now = AgentUnit.T0;
        await kit.Unit.Journal.SaveStateAsync(PipeStates.Session(SessionId, now.AddHours(-1), now.AddMinutes(-40), paused: true), ct);
        await kit.Unit.ServerData.SaveSessionAsync(View(timeStarted: now.AddMinutes(-40), paused: true, effectiveSeconds: 1200, serverTime: now.AddMinutes(-10), rate: 300), ct);

        var tick = await kit.Ticks.ComputeAsync(ct);

        Assert.Equal(1200, tick!.EffectiveSeconds);
        Assert.True(tick.IsPaused);
    }

    [Fact]
    [Trait("Req", "AG-02")]
    [Trait("Req", "TR-07")]
    public async Task NoView_LocalFirstGame_100Minutes_Rate400_667Cents()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        var t0 = AgentUnit.T0.AddMinutes(-100);
        await kit.Unit.Journal.SaveStateAsync(PipeStates.Session(SessionId, t0.AddMinutes(-5), timeStartedAt: null), ct);
        await kit.Unit.Journal.AppendEventAsync(AgentEventType.FirstGameStarted, new GamePayload(SessionId, null, "game.exe"), t0, ct);
        await kit.Unit.Journal.SaveStateAsync(PipeStates.Session(SessionId, t0.AddMinutes(-5), t0), ct);
        await kit.Unit.ServerData.SaveConfigAsync(AgentUnit.Config() with { RateCentsPerHour = 400, MinimumMinutes = 30 }, ct);

        var tick = await kit.Ticks.ComputeAsync(ct);

        Assert.True(tick!.IsEstimate);
        Assert.Equal(6000, tick.EffectiveSeconds);
        Assert.Equal(667, tick.EstimatedAmountCents);
    }

    [Fact]
    [Trait("Req", "TR-05")]
    public void LocalEvents_PausesExcluded()
    {
        var t0 = AgentUnit.T0;
        LocalSessionEventRecord[] events =
        [
            new(Guid.NewGuid(), SessionId, (int)AgentEventType.FirstGameStarted, t0),
            new(Guid.NewGuid(), SessionId, (int)LocalSessionEventKind.Paused, t0.AddMinutes(10)),
            new(Guid.NewGuid(), SessionId, (int)LocalSessionEventKind.Resumed, t0.AddMinutes(25)),
        ];

        var (seconds, started, paused) = SessionTickProducer.LocalEffectiveSeconds(events, null, t0.AddMinutes(40));

        Assert.Equal(25 * 60, seconds);
        Assert.True(started);
        Assert.False(paused);
    }

    [Fact]
    [Trait("Req", "NF-03")]
    public async Task NoShellConnected_NoComputation()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        await kit.Unit.Journal.SaveStateAsync(PipeStates.Session(SessionId, AgentUnit.T0, AgentUnit.T0), ct);

        Assert.False(await kit.Ticks.TickOnceAsync(ct));
        Assert.Equal(0, kit.Ticks.ComputeCount);
    }

    [Fact]
    [Trait("Req", "TR-07")]
    public async Task ShellConnected_OneTickPerSecond_NeverSentToServer()
    {
        await using var kit = new PipeKit();
        await kit.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        await kit.Unit.Journal.SaveStateAsync(PipeStates.Session(SessionId, AgentUnit.T0, AgentUnit.T0), ct);
        using var outbox = new ShellOutbox();
        kit.Notifier.Attach(outbox);

        // Attese su condizioni, non su ritardi reali: con la suite in parallelo il timer periodico poteva non essere ancora
        // creato al primo Advance (secondo perso, outbox.Count = 2).
        var timersBefore = kit.Unit.Time.PendingTimers;
        await kit.Ticks.StartAsync(ct);
        await Underdome.Server.Tests.Support.TimerTimeProvider.WaitUntilAsync(() => kit.Unit.Time.PendingTimers > timersBefore, "timer della stima");
        for (var i = 0; i < 3; i++)
        {
            var before = outbox.Count;
            kit.Unit.Time.Advance(TimeSpan.FromSeconds(1));
            await Underdome.Server.Tests.Support.TimerTimeProvider.WaitUntilAsync(() => outbox.Count > before, $"stima del secondo {i + 1}");
        }

        await Task.Delay(100, ct);
        await kit.Ticks.StopAsync(ct);

        Assert.InRange(outbox.Count, 3, 4);
        Assert.Empty(kit.Unit.Link.Batches);
        Assert.Empty(await kit.Unit.Journal.GetPendingEventsAsync(0, 10, ct));
    }

    private static SessionView View(DateTimeOffset? timeStarted, bool paused, long effectiveSeconds, DateTimeOffset serverTime, long rate) =>
        new(SessionId, SessionStatusView.Open, serverTime.AddHours(-1), timeStarted, paused, effectiveSeconds, 0, PaymentStatusView.Unpaid, serverTime, rate, 30);
}
