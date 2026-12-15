using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Connection;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Agent.Tls;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Connection;

// Req: TR-04, AG-02, AG-04, SC-13 - piano 037, criteri 2, 4, 7, 8, 9.
public sealed class ConnectionUnitTests
{
    private static readonly DateTimeOffset T0 = AgentUnit.T0;

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task Hello_ServerNinetySecondsAhead_EventsUseServerTimeAndClockSkewAlert()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);

        await kit.Reconciler().ApplyAsync(AgentUnit.Hello(T0.AddSeconds(90)), ct);
        var ev = await kit.Journal.AppendEventAsync(AgentEventType.CloseRequested, null, kit.Clock.UtcNow, ct);

        Assert.Equal(T0.AddSeconds(90), ev.OccurredAt);
        Assert.Equal(TimeSpan.FromSeconds(90).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            await kit.Journal.GetMetaAsync(JournalMetaKeys.ClockOffsetTicks, ct));
        var alert = kit.Alerts.Peek();
        Assert.NotNull(alert);
        Assert.Equal(AgentAlertType.AgentError, alert.Type);
        Assert.Equal("clock-skew", alert.Code);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task Hello_ServerAhead_AcknowledgesLocally()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        for (var i = 0; i < 3; i++)
        {
            await kit.Journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0, ct);
        }

        await kit.Reconciler().ApplyAsync(AgentUnit.Hello(T0, serverLastSequence: 2), ct);

        var pending = await kit.EventsAsync();
        Assert.Equal([3L], pending.Select(e => e.Sequence));
        Assert.Null(kit.Alerts.Peek());
        Assert.NotNull(kit.ServerData.Config);
    }

    [Fact]
    [Trait("Req", "AG-02")]
    public async Task Hello_AfterBootWithPendingEvents_DoesNotRollBackLocalState()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        var session = Guid.NewGuid();
        await kit.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.InGame, OpenSessionId = session, TimeStartedAt = T0 }, ct);
        await kit.Journal.AppendEventAsync(AgentEventType.FirstGameStarted, new GamePayload(session, null, "game.exe"), T0, ct);
        kit.BootState.MarkCompleted();

        await kit.Reconciler().ApplyAsync(AgentUnit.Hello(T0, StationState.SessionOpen, AgentUnit.Session(session, T0.AddMinutes(-1), null)), ct);

        Assert.Equal(StationState.InGame, (await kit.State.GetAsync(ct)).State);
    }

    [Fact]
    [Trait("Req", "AG-02")]
    public async Task Hello_AfterBootNoPendingEvents_AdoptsServerState()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        await kit.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Blocked }, ct);
        kit.BootState.MarkCompleted();

        await kit.Reconciler().ApplyAsync(AgentUnit.Hello(T0, StationState.Maintenance), ct);

        Assert.Equal(StationState.Maintenance, (await kit.State.GetAsync(ct)).State);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    public async Task Heartbeat_TenSecondsFor35Seconds_ThreeBeatsWithDecimalCpu()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        await kit.ServerData.SaveConfigAsync(AgentUnit.Config(heartbeatSeconds: 10), ct);
        kit.Link.IsOnline = true;
        var metrics = new FakeMetrics();
        using var sender = new HeartbeatSender(kit.Link, kit.ServerData, kit.State, new NullRuntimeStatusProvider(), metrics, kit.Time, NullLogger<HeartbeatSender>.Instance);

        await sender.StartAsync(ct);
        for (var second = 0; second < 35; second++)
        {
            metrics.CpuTicks += TimeSpan.FromMilliseconds(40).Ticks;
            kit.Time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(25, ct);
        }

        await Underdome.Server.Tests.Support.TimerTimeProvider.WaitUntilAsync(() => kit.Link.Heartbeats.Count >= 3, "3 heartbeat");
        await sender.StopAsync(ct);

        Assert.Equal(3, kit.Link.Heartbeats.Count);
        var beat = kit.Link.Heartbeats.First();
        Assert.Equal(StationState.Off, beat.State);
        Assert.Equal(4096, beat.AgentMemoryBytes);

        // 0,4 s di CPU in 10 s su 4 processori = 1 %.
        Assert.Equal(1.00m, beat.AgentCpuPercent);
    }

    [Theory]
    [InlineData(4_000_000L, 100_000_000L, 4, 1.00)]
    [InlineData(0L, 100_000_000L, 4, 0)]
    [InlineData(1L, 3L, 1, 33.33)]
    [InlineData(500_000_000L, 100_000_000L, 2, 100)]
    [Trait("Req", "AG-04")]
    public void CpuPercent_DecimalRounding(long cpu, long elapsed, int processors, double expected)
    {
        Assert.Equal((decimal)expected, HeartbeatSender.CpuPercent(cpu, elapsed, processors));
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task Outbox_BatchTooLarge_HalvesAndDeliversAll()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        for (var i = 0; i < 10; i++)
        {
            await kit.Journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0, ct);
        }

        kit.Link.IsOnline = true;
        kit.Link.OnReportEvents = batch => batch.Events.Count > 3
            ? throw new HubException(AgentProtocol.Errors.BatchTooLarge)
            : new EventAck(batch.Events[^1].Sequence, []);
        var sender = Outbox(kit);

        var pending = await sender.SendPendingAsync(ct);

        Assert.False(pending);
        Assert.Empty(await kit.EventsAsync());
        Assert.All(kit.Link.Batches, b => Assert.True(b.Events.Count <= 3));
        Assert.Equal(Enumerable.Range(1, 10).Select(i => (long)i), kit.Link.Batches.SelectMany(b => b.Events).Select(e => e.Sequence));
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task Outbox_RejectedEvents_AreAcknowledgedAndReported()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        var first = await kit.Journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0, ct);
        await kit.Journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0, ct);
        kit.Link.IsOnline = true;
        kit.Link.OnReportEvents = batch => new EventAck(batch.Events[^1].Sequence, [new RejectedEvent(first.EventId, first.Sequence, EventRejectionReason.UnknownSession)]);
        var handler = new RecordingRejectionHandler();
        var tracker = new EventDeliveryTracker(kit.Time);
        var sender = Outbox(kit, tracker, handler);

        await sender.SendPendingAsync(ct);

        Assert.Empty(await kit.EventsAsync());
        Assert.Equal(first.EventId, Assert.Single(handler.Rejected).EventId);
        Assert.Equal(EventDeliveryStatus.Rejected, (await tracker.WaitAsync(1, TimeSpan.FromSeconds(1), ct)).Status);
        Assert.Equal(EventDeliveryStatus.Accepted, (await tracker.WaitAsync(2, TimeSpan.FromSeconds(1), ct)).Status);
    }

    [Fact]
    [Trait("Req", "AG-02")]
    public async Task Outbox_Offline_KeepsEvents()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        await kit.Journal.AppendEventAsync(AgentEventType.CloseRequested, null, T0, ct);

        var pending = await Outbox(kit).SendPendingAsync(ct);

        Assert.True(pending);
        Assert.Single(await kit.EventsAsync());
        Assert.Empty(kit.Link.Batches);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    public async Task AlertQueue_Overflow_DropsOldestAndTruncatesMessage()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var first = kit.Alerts.Report(AgentAlertType.AgentError, "a-0", new string('x', 800));
        Assert.Equal(AlertQueue.MaxMessageLength, first.Message!.Length);
        for (var i = 1; i <= 50; i++)
        {
            kit.Alerts.Report(AgentAlertType.AgentError, "a-" + i, null);
        }

        Assert.Equal(50, kit.Alerts.Count);
        Assert.Equal("a-1", kit.Alerts.Peek()!.Code);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task HubConnectionOptions_TokenOnlyFromProviderNeverInUrl()
    {
        var options = new HttpConnectionOptions { Url = new Uri("https://192.168.1.10:5443" + AgentProtocol.HubPath) };
        using var ca = TestCertificates.CreateCa();
        using var validator = new ServerCertificateValidator(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(ca.RawData), "192.168.1.10", false);

        HubConnectionFactory.Configure(options, () => Task.FromResult<string?>("tok"), validator);

        Assert.Equal(HttpTransportType.WebSockets, options.Transports);
        Assert.True(options.SkipNegotiation);
        Assert.Empty(options.Url!.Query);
        Assert.DoesNotContain("access_token", options.Url.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("tok", await options.AccessTokenProvider!());
        Assert.False(options.Headers.ContainsKey("access_token"));
        Assert.NotNull(options.WebSocketConfiguration);
    }

    [Fact]
    [Trait("Req", "AG-02")]
    public void ReconnectPolicy_UsesConfiguredDelaysThenLastForever()
    {
        var policy = new ReconnectPolicy(AgentUnit.Options());

        Assert.Equal([1, 2, 5, 10, 30, 30, 30], Enumerable.Range(0, 7).Select(i => (int)policy.Delay(i).TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(30), policy.Slowest);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void IsUnauthorized_RecognizesHandshake401()
    {
        Assert.True(ServerLink.IsUnauthorized(new HttpRequestException("x", null, System.Net.HttpStatusCode.Unauthorized)));
        Assert.True(ServerLink.IsUnauthorized(new InvalidOperationException("wrap",
            new System.Net.WebSockets.WebSocketException("The server returned status code '401' when status code '101' was expected."))));
        Assert.False(ServerLink.IsUnauthorized(new HttpRequestException("x", null, System.Net.HttpStatusCode.ServiceUnavailable)));
    }

    private static OutboxSender Outbox(AgentUnit.Kit kit, EventDeliveryTracker? tracker = null, IEventRejectionHandler? handler = null) =>
        new(
            kit.Link,
            kit.Journal,
            tracker ?? new EventDeliveryTracker(kit.Time),
            handler is null ? [] : [handler],
            AgentUnit.Options(),
            kit.Time,
            NullLogger<OutboxSender>.Instance);

    private sealed class RecordingRejectionHandler : IEventRejectionHandler
    {
        public List<AgentEvent> Rejected { get; } = [];

        public void OnRejected(AgentEvent agentEvent, RejectedEvent rejection) => Rejected.Add(agentEvent);
    }

    private sealed class FakeMetrics : IProcessMetrics
    {
        public long CpuTicks { get; set; }

        public long TotalProcessorTicks => CpuTicks;

        public long WorkingSetBytes => 4096;

        public int ProcessorCount => 4;
    }
}
