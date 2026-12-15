using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Agent.Hosting;
using Underdome.Agent.IntegrationTests.Support;
using Underdome.Agent.Session;
using Underdome.Agent.Storage;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;
using ServerAccessRequestStatus = Underdome.Server.Persistence.Entities.AccessRequestStatus;

namespace Underdome.Agent.IntegrationTests;

// Req: CV-03, D-08, TR-04, AG-02, D-19, TR-02, SC-10 - piano 038, criteri 4, 5, 7 (agente vero e server in memoria).
public sealed class ClientFlowTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    private static readonly Dictionary<string, string?> WithConsent = new() { ["Agent:Cleanup:PartialCleanupAcknowledged"] = "true" };

    private static readonly Actor Operator = Actor.Operator(Guid.CreateVersion7(T0));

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
    [Trait("Req", "CV-03")]
    [Trait("Req", "D-08")]
    public async Task RequestAccess_RejectedThenExpiredThenCancelled_StatusesAndServerReady()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time, WithConsent);
        var stationId = await StartReadyAsync(agent, 7);
        var actions = agent.Services.GetRequiredService<IClientActions>();
        var ct = TestContext.Current.CancellationToken;

        // Rifiuto del gestore dal servizio di sessione → DenyAccess(Rejected).
        Assert.Equal(ShellRequestOutcome.Accepted, (await actions.RequestAccessAsync(ct)).Outcome);
        var first = await PendingRequestAsync(stationId);
        await WithSessionsAsync(s => s.RejectAccessRequestAsync(first, Operator, ct));
        await WaitLocalAsync(agent, s => s.AccessRequestStatus == LocalAccessRequestStatus.Rejected && s.State == StationState.Ready, "rifiuto");
        Assert.Equal(StationState.Ready, await ServerStateAsync(stationId));

        // Scadenza dopo 301 s → DenyAccess(Expired).
        Assert.Equal(ShellRequestOutcome.Accepted, (await actions.RequestAccessAsync(ct)).Outcome);
        await PendingRequestAsync(stationId);
        await AdvanceAsync(TimeSpan.FromSeconds(301));
        await WithSessionsAsync(s => s.ExpireAccessRequestsAsync(ct));
        await WaitLocalAsync(agent, s => s.AccessRequestStatus == LocalAccessRequestStatus.Expired && s.State == StationState.Ready, "scadenza");
        Assert.Equal(StationState.Ready, await ServerStateAsync(stationId));

        // Annullamento del cliente → AccessCancelled.
        Assert.Equal(ShellRequestOutcome.Accepted, (await actions.RequestAccessAsync(ct)).Outcome);
        await PendingRequestAsync(stationId);
        Assert.Equal(ShellRequestOutcome.Accepted, (await actions.CancelAccessRequestAsync(ct)).Outcome);
        await WaitForEmptyOutboxAsync(agent);
        var local = await agent.State.GetAsync(ct);
        Assert.Equal(LocalAccessRequestStatus.Cancelled, local.AccessRequestStatus);
        Assert.Equal(StationState.Ready, local.State);
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Ready, "server Pronta");
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "AG-02")]
    public async Task EndSessionOffline_CloseRequestedDeliveredOnReconnect_BillOnServer()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time, WithConsent);
        var stationId = await StartReadyAsync(agent, 8);
        var actions = agent.Services.GetRequiredService<IClientActions>();
        var ct = TestContext.Current.CancellationToken;
        var sessionId = await OpenSessionAsync(agent, actions, stationId);

        agent.Transport!.Open = false;
        _server.Services.GetRequiredService<IAgentConnectionRegistry>().Close(stationId);
        await WaitAsync(() => Task.FromResult(!agent.Link.IsOnline), "disconnessione");

        Assert.Equal(ShellRequestOutcome.Accepted, (await actions.EndSessionAsync(ct)).Outcome);
        Assert.Equal(StationState.Closing, (await agent.State.GetAsync(ct)).State);
        Assert.True((await agent.Journal.GetSequencesAsync(ct)).PendingEvents > 0);

        agent.Transport.Open = true;
        await AdvanceUntilAsync(() => agent.Link.IsOnline, "ricollegamento");
        await WaitForEmptyOutboxAsync(agent);

        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Closing, "server In chiusura");
        Assert.Equal(150, await AmountAsync(sessionId));
    }

    [Fact]
    [Trait("Req", "D-19")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "SC-10")]
    public async Task FullFlow_RequestAcceptEndSettleLaterCleanupWithConsent_ReadyAnd150Cents()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time, WithConsent);
        var stationId = await StartReadyAsync(agent, 9);
        var actions = agent.Services.GetRequiredService<IClientActions>();
        var ct = TestContext.Current.CancellationToken;
        var sessionId = await OpenSessionAsync(agent, actions, stationId);

        Assert.Equal(ShellRequestOutcome.Accepted, (await actions.EndSessionAsync(ct)).Outcome);
        await WaitForEmptyOutboxAsync(agent);
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Closing, "server In chiusura");

        // "Da pagare dopo" (D-19): stesso trigger BillSettled → BeginCleanup.
        var settled = await WithSessionsAsync(s => s.SettleBillAsync(sessionId, paid: false, Operator, ct));
        Assert.True(settled.IsOk, settled.Error);
        await WaitLocalAsync(agent, s => s.State == StationState.Ready, "pulizia riuscita");
        await WaitForEmptyOutboxAsync(agent);
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Ready, "server Pronta");

        // Avvio + flusso (stesso istante del finto orologio: si confrontano i trigger senza ordine).
        StationTrigger[] expected =
        [
            StationTrigger.AgentStarted, StationTrigger.BootCompletedNoSession, StationTrigger.CleanupSucceeded,
            StationTrigger.AccessRequested, StationTrigger.AccessAccepted, StationTrigger.SessionEnded, StationTrigger.BillSettled, StationTrigger.CleanupSucceeded,
        ];
        Assert.Equal(expected.Order(), (await TriggersAsync(stationId)).Order());
        Assert.Equal(150, await AmountAsync(sessionId));
    }

    private async Task<Guid> StartReadyAsync(AgentHarness agent, int stationNumber)
    {
        string code;
        using (var scope = _server.Services.CreateScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<AgentAdminService>();
            code = (await admin.CreateEnrollmentCodeAsync(stationNumber, Actor.System, "test", TestContext.Current.CancellationToken))!.Code;
        }

        Assert.Equal(AgentExitCodes.Success, await agent.EnrollAsync(code));
        var stationId = Guid.Parse((await agent.Journal.GetMetaAsync(JournalMetaKeys.StationId, TestContext.Current.CancellationToken))!);
        await agent.StartAsync();
        await TimerTimeProvider.WaitUntilAsync(() => agent.Link.IsOnline && agent.Boot.IsCompleted, "avvio");
        await WaitLocalAsync(agent, s => s.State == StationState.Ready, "Pronta dopo la pulizia d'avvio");
        await WaitForEmptyOutboxAsync(agent);
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Ready, "server Pronta");
        return stationId;
    }

    private async Task<Guid> OpenSessionAsync(AgentHarness agent, IClientActions actions, Guid stationId)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(ShellRequestOutcome.Accepted, (await actions.RequestAccessAsync(ct)).Outcome);
        var request = await PendingRequestAsync(stationId);
        var accepted = await WithSessionsAsync(s => s.AcceptAccessRequestAsync(request, Operator, ct));
        Assert.True(accepted.IsOk, accepted.Status + " " + accepted.Error);
        await WaitLocalAsync(agent, s => s.State == StationState.SessionOpen && s.OpenSessionId == accepted.SessionId, "sessione aperta");
        return accepted.SessionId!.Value;
    }

    private async Task<Guid> PendingRequestAsync(Guid stationId)
    {
        Guid? id = null;
        await WaitAsync(
            async () =>
            {
                id = await _server.WithDbAsync(db => db.AccessRequests
                    .Where(r => r.StationId == stationId && r.Status == ServerAccessRequestStatus.Pending)
                    .Select(r => (Guid?)r.Id)
                    .SingleOrDefaultAsync(TestContext.Current.CancellationToken));
                return id is not null;
            },
            "richiesta di accesso sul server");
        return id!.Value;
    }

    private async Task<T> WithSessionsAsync<T>(Func<ISessionService, Task<T>> action)
    {
        using var scope = _server.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ISessionService>());
    }

    private Task<StationState> ServerStateAsync(Guid stationId) =>
        _server.WithDbAsync(db => db.Stations.Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(TestContext.Current.CancellationToken));

    private Task<long?> AmountAsync(Guid sessionId) =>
        _server.WithDbAsync(db => db.Sessions.Where(s => s.Id == sessionId).Select(s => s.AmountCents).SingleAsync(TestContext.Current.CancellationToken));

    private Task<List<StationTrigger>> TriggersAsync(Guid stationId) =>
        _server.WithDbAsync(db => db.StationStateEvents
            .Where(e => e.StationId == stationId)
            .Select(e => e.Trigger)
            .ToListAsync(TestContext.Current.CancellationToken));

    private static async Task WaitLocalAsync(AgentHarness agent, Func<LocalStationState, bool> condition, string description) =>
        await WaitAsync(async () => condition(await agent.State.GetAsync(TestContext.Current.CancellationToken)), description);

    private static async Task WaitAsync(Func<Task<bool>> condition, string description)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condizione non raggiunta: " + description);
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private static async Task WaitForEmptyOutboxAsync(AgentHarness agent) =>
        await WaitAsync(async () => (await agent.Journal.GetSequencesAsync(TestContext.Current.CancellationToken)).PendingEvents == 0, "coda vuota");

    private async Task AdvanceAsync(TimeSpan total)
    {
        for (var elapsed = TimeSpan.Zero; elapsed < total; elapsed += TimeSpan.FromSeconds(5))
        {
            _time.Advance(TimeSpan.FromSeconds(5) < total - elapsed ? TimeSpan.FromSeconds(5) : total - elapsed);
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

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
