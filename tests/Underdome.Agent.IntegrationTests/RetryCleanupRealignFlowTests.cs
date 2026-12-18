using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Agent.Hosting;
using Underdome.Agent.IntegrationTests.Support;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Tests.Support;

namespace Underdome.Agent.IntegrationTests;

// Req: SC-10, CV-02, CV-01, D-22 - piano 052, par. 5.4, criterio 9: server Bloccata, agente Pronta, "Riprova pulizia".
public sealed class RetryCleanupRealignFlowTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 15, 0, 0, TimeSpan.Zero);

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
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-02")]
    public async Task ServerBlockedAgentReady_WithConsent_BlockedCleaningReady()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var agent = AgentHarness.ForTestServer(_server, _time, new Dictionary<string, string?> { ["Agent:Cleanup:PartialCleanupAcknowledged"] = "true" });
        var stationId = await StartAsync(agent, 11);
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Ready, "server Pronta");

        // Stato divergente: il server e' rimasto Bloccata, l'agente e' Pronta.
        await _server.WithDbAsync(async db =>
        {
            var station = await db.Stations.SingleAsync(s => s.Id == stationId, ct);
            station.CurrentState = StationState.Blocked;
            return await db.SaveChangesAsync(ct);
        });
        var before = await TriggersAsync(stationId);

        await IssueRetryCleanupAsync(stationId);

        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Ready, "server Pronta dopo la pulizia");
        Assert.Equal(StationState.Ready, (await agent.State.GetAsync(ct)).State);
        AssertNewTriggers(before, await TriggersAsync(stationId), StationTrigger.RetryCleanup, StationTrigger.CleanupSucceeded);
        Assert.Contains(agent.LogRecords, r => r.Id.Id == 1609);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-01")]
    public async Task ServerBlockedAgentReady_WithoutConsent_BlockedCleaningBlocked()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        var stationId = await StartAsync(agent, 10);

        // Senza consenso la pulizia d'avvio porta entrambi a Bloccata; poi l'agente torna Pronta localmente.
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Blocked, "server Bloccata");
        await WaitAsync(async () => (await agent.State.GetAsync(ct)).State == StationState.Blocked, "agente Bloccata");
        await agent.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Ready }, ct);
        await WaitForEmptyOutboxAsync(agent);
        var before = await TriggersAsync(stationId);

        await IssueRetryCleanupAsync(stationId);

        await WaitAsync(async () => (await TriggersAsync(stationId)).Count >= before.Count + 2, "eventi della pulizia sul server");
        await WaitForEmptyOutboxAsync(agent);
        Assert.Equal(StationState.Blocked, await ServerStateAsync(stationId));
        Assert.Equal(StationState.Blocked, (await agent.State.GetAsync(ct)).State);
        AssertNewTriggers(before, await TriggersAsync(stationId), StationTrigger.RetryCleanup, StationTrigger.CleanupFailed);
    }

    private async Task IssueRetryCleanupAsync(Guid stationId)
    {
        using var scope = _server.Services.CreateScope();
        var issued = await scope.ServiceProvider.GetRequiredService<ICommandService>()
            .IssueAsync(stationId, CommandType.RetryCleanup, null, Operator, TestContext.Current.CancellationToken);
        Assert.True(issued.IsIssued, $"RetryCleanup non emesso: {issued.Outcome} {issued.Reason}");
    }

    private async Task<Guid> StartAsync(AgentHarness agent, int stationNumber)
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
        await WaitForEmptyOutboxAsync(agent);
        return stationId;
    }

    private Task<StationState> ServerStateAsync(Guid stationId) =>
        _server.WithDbAsync(db => db.Stations.Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(TestContext.Current.CancellationToken));

    private Task<List<StationTrigger>> TriggersAsync(Guid stationId) =>
        _server.WithDbAsync(db => db.StationStateEvents
            .Where(e => e.StationId == stationId)
            .Select(e => e.Trigger)
            .ToListAsync(TestContext.Current.CancellationToken));

    /// <summary>Trigger aggiunti dopo <paramref name="before"/> (stesso istante del finto orologio: confronto senza ordine).</summary>
    private static void AssertNewTriggers(List<StationTrigger> before, List<StationTrigger> after, params StationTrigger[] expected)
    {
        var added = new List<StationTrigger>(after);
        foreach (var trigger in before)
        {
            added.Remove(trigger);
        }

        Assert.Equal(expected.Order(), added.Order());
    }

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
}
