using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.IntegrationTests.Support;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Tests.Support;

namespace Underdome.Agent.IntegrationTests;

// Req: AG-02, TR-04, D-26, CV-02, PN-05, SC-13 - piano 037, criteri 1, 2, 3, 5, 8, 9 (server in memoria).
public sealed class ServerLinkTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    private readonly TimerTimeProvider _time = new(T0);
    private UnderdomeServerFactory _server = null!;

    public ValueTask InitializeAsync()
    {
        _server = AgentTestHost.Create(_time);
        _ = _server.Server;
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    [Trait("Req", "AG-02")]
    [Trait("Req", "CV-02")]
    public async Task FirstConnection_HelloOnlineAndBootThroughCleaningToBlocked()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        var stationId = await EnrollAsync(agent, 1);

        await agent.StartAsync();
        await WaitAsync(() => agent.Link.IsOnline, "agente collegato");

        Assert.Equal(0, agent.Link.LastHello!.ServerLastSequence);
        Assert.Equal(1, agent.Link.LastHello.Config.StationNumber);
        Assert.Equal(ConnectivityState.Online, _server.Services.GetRequiredService<StationPresenceTracker>().Get(stationId).Connectivity);

        await WaitAsync(() => agent.Boot.IsCompleted, "fine avvio");
        await WaitForEmptyOutboxAsync(agent);
        Assert.Equal(StationState.Blocked, await ServerStateAsync(stationId));
        Assert.Equal(StationState.Blocked, (await agent.State.GetAsync(TestContext.Current.CancellationToken)).State);

        // CV-02: dal server, Avvio -> Pulizia -> Bloccata, mai Pronta (stesso istante: si confrontano i trigger senza ordine).
        var triggers = await TriggersAsync(stationId);
        Assert.Equal(ExpectedBootTriggers, triggers.Order());
        Assert.DoesNotContain(StationTrigger.CleanupSucceeded, triggers);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "AG-02")]
    public async Task OfflineEvents_DeliveredInOrderOnce_ResentBatchCreatesNoDuplicates()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        var stationId = await EnrollAsync(agent, 2);
        agent.Transport!.Open = false;

        await agent.StartAsync();

        // Server irraggiungibile: dopo WaitForServerSeconds l'avvio decide dal journal e accoda gli eventi.
        await AdvanceUntilAsync(() => agent.Boot.IsCompleted, "avvio offline");
        var queued = await agent.Journal.GetPendingEventsAsync(0, 100, TestContext.Current.CancellationToken);
        Assert.Equal(4, queued.Count);
        Assert.Equal([1L, 2, 3, 4], queued.Select(e => e.Sequence));
        Assert.Equal(StationState.Off, await ServerStateAsync(stationId));

        agent.Transport.Open = true;
        await AdvanceUntilAsync(() => agent.Link.IsOnline, "collegamento dopo l'apertura");
        await WaitForEmptyOutboxAsync(agent);

        Assert.Equal(4, (await agent.Journal.GetSequencesAsync(TestContext.Current.CancellationToken)).LastAckedSequence);
        Assert.Equal(StationState.Blocked, await ServerStateAsync(stationId));
        var before = await TriggersAsync(stationId);
        Assert.Equal(ExpectedBootTriggers, before.Order());

        // Lotto rimandato (es. Ack perso con la disconnessione): il server non crea duplicati.
        var ack = await agent.Link.ReportEventsAsync(new EventBatch(queued), TestContext.Current.CancellationToken);
        Assert.Equal(4, ack.LastSequence);
        Assert.Equal(before, await TriggersAsync(stationId));
    }

    [Fact]
    [Trait("Req", "AG-02")]
    public async Task ServerAbort_ReconnectsWithNewHelloAndDeliversQueuedEvent_StateUnchangedMeanwhile()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        var stationId = await EnrollAsync(agent, 3);
        await agent.StartAsync();
        await WaitAsync(() => agent.Link.IsOnline && agent.Boot.IsCompleted, "agente collegato e avviato");
        await WaitForEmptyOutboxAsync(agent);
        var stateBefore = await agent.State.GetAsync(TestContext.Current.CancellationToken);
        var hellos = agent.Link.HelloCount;

        _server.Services.GetRequiredService<IAgentConnectionRegistry>().Close(stationId);
        await WaitAsync(() => !agent.Link.IsOnline, "disconnessione");
        var queued = await agent.Journal.AppendEventAsync(
            AgentEventType.CloseRequested, new SessionRefPayload(Guid.NewGuid()), _time.GetUtcNow(), TestContext.Current.CancellationToken);
        Assert.Equal(stateBefore, await agent.State.GetAsync(TestContext.Current.CancellationToken));

        // Primo intervallo della politica: 1 s.
        await AdvanceUntilAsync(() => agent.Link.IsOnline && agent.Link.HelloCount > hellos, "nuovo Hello");
        await WaitForEmptyOutboxAsync(agent);

        Assert.Equal(hellos + 1, agent.Link.HelloCount);
        Assert.True((await agent.Journal.GetSequencesAsync(TestContext.Current.CancellationToken)).LastAckedSequence >= queued.Sequence);
        Assert.Equal(stateBefore.State, (await agent.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "D-26")]
    public async Task ServerOff_JournalNotClean_RestartedRejectedThenStartedAccepted()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        var stationId = await EnrollAsync(agent, 4);

        // Journal non pulito (stato Pronta senza spegnimento ordinato), server con la postazione Spenta.
        await agent.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Ready }, TestContext.Current.CancellationToken);

        await agent.StartAsync();
        await WaitAsync(() => agent.Boot.IsCompleted, "fine avvio");
        await WaitForEmptyOutboxAsync(agent);

        var serverTriggers = await TriggersAsync(stationId);
        Assert.Equal(ExpectedBootTriggers, serverTriggers.Order());
        Assert.DoesNotContain(StationTrigger.AgentRestarted, serverTriggers);
        var rejected = Assert.Single(agent.Rejections, r => r.Event.Payload is StateChangedPayload);
        Assert.Equal(AgentStateTrigger.AgentRestarted, ((StateChangedPayload)rejected.Event.Payload!).Trigger);
        Assert.Contains(agent.LogRecords, r => r.Id.Id == 1407);
        Assert.Equal(await ServerStateAsync(stationId), (await agent.State.GetAsync(TestContext.Current.CancellationToken)).State);
        Assert.Equal(StationState.Blocked, await ServerStateAsync(stationId));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Handshake_TokenInAuthorizationHeaderNeverInUrl()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        await EnrollAsync(agent, 5);
        await agent.StartAsync();
        await WaitAsync(() => agent.Link.IsOnline, "agente collegato");

        var (uri, authorization) = Assert.Single(agent.Transport!.Handshakes);
        Assert.StartsWith("Bearer ", authorization, StringComparison.Ordinal);
        Assert.DoesNotContain("access_token", uri.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(uri.Query);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "AG-04")]
    public async Task AlertsCreatedOffline_ArriveOnceAfterConnectAndReconnect()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        var stationId = await EnrollAsync(agent, 6);
        agent.Transport!.Open = false;
        await agent.StartAsync();

        var reporter = agent.Services.GetRequiredService<IAlertReporter>();
        var first = reporter.Report(AgentAlertType.AgentError, "it-offline-1", "prova 1");
        var second = reporter.Report(AgentAlertType.AgentError, "it-offline-2", "prova 2");

        agent.Transport.Open = true;
        await AdvanceUntilAsync(() => agent.Link.IsOnline, "collegamento");
        await WaitAsync(() => agent.Services.GetRequiredService<AlertQueue>().Peek() is not { Code: "it-offline-1" or "it-offline-2" }, "avvisi inviati");
        Assert.Equal(2, await AlertCountAsync(stationId, first.AlertId, second.AlertId));

        var hellos = agent.Link.HelloCount;
        _server.Services.GetRequiredService<IAgentConnectionRegistry>().Close(stationId);
        await WaitAsync(() => !agent.Link.IsOnline, "disconnessione");
        await AdvanceUntilAsync(() => agent.Link.IsOnline && agent.Link.HelloCount > hellos, "ricollegamento");

        Assert.Equal(2, await AlertCountAsync(stationId, first.AlertId, second.AlertId));
    }

    private static readonly StationTrigger[] ExpectedBootTriggers =
        [StationTrigger.AgentStarted, StationTrigger.BootCompletedNoSession, StationTrigger.CleanupFailed];

    private async Task<Guid> EnrollAsync(AgentHarness agent, int stationNumber)
    {
        string code;
        using (var scope = _server.Services.CreateScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<AgentAdminService>();
            code = (await admin.CreateEnrollmentCodeAsync(stationNumber, Actor.System, "test", TestContext.Current.CancellationToken))!.Code;
        }

        Assert.Equal(AgentExitCodes.Success, await agent.EnrollAsync(code));
        var id = await agent.Journal.GetMetaAsync(JournalMetaKeys.StationId, TestContext.Current.CancellationToken);
        return Guid.Parse(id!);
    }

    private Task<StationState> ServerStateAsync(Guid stationId) =>
        _server.WithDbAsync(db => db.Stations.Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(TestContext.Current.CancellationToken));

    private Task<List<StationTrigger>> TriggersAsync(Guid stationId) =>
        _server.WithDbAsync(db => db.StationStateEvents
            .Where(e => e.StationId == stationId && e.ActorType == ActorType.Agent)
            .OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
            .Select(e => e.Trigger)
            .ToListAsync(TestContext.Current.CancellationToken));

    private Task<int> AlertCountAsync(Guid stationId, params Guid[] alertIds) =>
        _server.WithDbAsync(db => db.Alerts
            .CountAsync(a => a.StationId == stationId && a.AgentAlertId != null && alertIds.Contains(a.AgentAlertId.Value), TestContext.Current.CancellationToken));

    private static async Task WaitForEmptyOutboxAsync(AgentHarness agent)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while ((await agent.Journal.GetSequencesAsync(TestContext.Current.CancellationToken)).PendingEvents > 0)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Coda degli eventi non svuotata.");
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private static Task WaitAsync(Func<bool> condition, string description) => TimerTimeProvider.WaitUntilAsync(condition, description);

    /// <summary>Avanza l'orologio finto di 1 s alla volta finche' la condizione e' vera.</summary>
    private async Task AdvanceUntilAsync(Func<bool> condition, string description)
    {
        for (var step = 0; step < 300; step++)
        {
            if (condition())
            {
                return;
            }

            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(30, TestContext.Current.CancellationToken);
        }

        Assert.Fail("Condizione non raggiunta: " + description);
    }
}
