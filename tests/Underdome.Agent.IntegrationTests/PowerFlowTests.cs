using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Agent.Hosting;
using Underdome.Agent.IntegrationTests.Support;
using Underdome.Agent.Power;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Tests.Support;

namespace Underdome.Agent.IntegrationTests;

// Req: WL-05, D-26 - piano 045, criterio 5 (integrazione): "Spegni" dal pannello con la postazione Pronta → server Spenta; al nuovo
// avvio dell'agente AgentStarted accettato → Avvio → Pulizia. Agente vero in CurrentUser: lo spegnimento e' sempre simulato.
[Collection(TestAppProcessesGroup.Name)]
public sealed class PowerFlowTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 18, 0, 0, TimeSpan.Zero);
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
    [Trait("Req", "WL-05")]
    [Trait("Req", "D-26")]
    public async Task ShutdownFromPanelInReady_ServerOff_NextBootAgentStartedThroughCleaning()
    {
        var ct = TestContext.Current.CancellationToken;
        var power = new RecordingPowerApi();
        string root;
        Guid stationId;

        await using (var first = AgentHarness.ForTestServer(_server, _time, WithConsent, s => s.AddSingleton<IPowerApi>(power)))
        {
            first.KeepRoot = true;
            root = first.Root;
            stationId = await EnrollAsync(first, 8);
            await first.StartAsync();
            await TimerTimeProvider.WaitUntilAsync(() => first.Link.IsOnline && first.Boot.IsCompleted, "avvio");
            await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Ready, "server Pronta");

            using (var scope = _server.Services.CreateScope())
            {
                var issued = await scope.ServiceProvider.GetRequiredService<ICommandService>().IssueAsync(stationId, CommandType.Shutdown, null, Operator, ct);
                Assert.True(issued.IsIssued, $"Shutdown non emesso: {issued.Outcome} {issued.Reason}");
            }

            await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Off, "server Spenta");
            Assert.Equal(StationState.Off, (await first.State.GetAsync(ct)).State);
            Assert.True((await first.Journal.GetBootInfoAsync(ct)).CleanShutdown);

            // CLAUDE.md regola 6: in CurrentUser nessuna chiamata all'API di spegnimento, solo l'avviso.
            Assert.Equal(0, power.Calls);
            Assert.Contains(first.LogRecords, r => r.Id.Id == 1961);
        }

        Assert.Equal(1, (await TriggersAsync(stationId)).Count(t => t == StationTrigger.AgentStarted));
        await using var second = AgentHarness.ForTestServer(_server, _time, WithConsent, s => s.AddSingleton<IPowerApi>(power), root);
        await second.StartAsync();
        await TimerTimeProvider.WaitUntilAsync(() => second.Link.IsOnline && second.Boot.IsCompleted, "nuovo avvio");
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Ready, "server di nuovo Pronta");

        // Spegnimento ordinato: al ritorno AgentStarted (Spenta → Avvio → Pulizia), mai AgentRestarted.
        var triggers = await TriggersAsync(stationId);
        Assert.Equal(2, triggers.Count(t => t == StationTrigger.AgentStarted));
        Assert.Equal(2, triggers.Count(t => t == StationTrigger.BootCompletedNoSession));
        Assert.Equal(1, triggers.Count(t => t == StationTrigger.Shutdown));
        Assert.DoesNotContain(StationTrigger.AgentRestarted, triggers);
        Assert.Empty(second.Rejections);
        Assert.Equal(0, power.Calls);
    }

    private async Task<Guid> EnrollAsync(AgentHarness agent, int stationNumber)
    {
        string code;
        using (var scope = _server.Services.CreateScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<AgentAdminService>();
            code = (await admin.CreateEnrollmentCodeAsync(stationNumber, Actor.System, "test", TestContext.Current.CancellationToken))!.Code;
        }

        Assert.Equal(AgentExitCodes.Success, await agent.EnrollAsync(code));
        return Guid.Parse((await agent.Journal.GetMetaAsync(JournalMetaKeys.StationId, TestContext.Current.CancellationToken))!);
    }

    private Task<StationState> ServerStateAsync(Guid stationId) =>
        _server.WithDbAsync(db => db.Stations.Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(TestContext.Current.CancellationToken));

    private Task<List<StationTrigger>> TriggersAsync(Guid stationId) =>
        _server.WithDbAsync(db => db.StationStateEvents
            .Where(e => e.StationId == stationId)
            .OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
            .Select(e => e.Trigger)
            .ToListAsync(TestContext.Current.CancellationToken));

    private static async Task WaitAsync(Func<Task<bool>> condition, string description)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condizione non raggiunta: " + description);
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private sealed class RecordingPowerApi : IPowerApi
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public ConcurrentQueue<uint> Flags { get; } = new();

        public int EnableShutdownPrivilege()
        {
            Interlocked.Increment(ref _calls);
            return 0;
        }

        public int InitiateShutdown(uint delaySeconds, uint flags, uint reason)
        {
            Interlocked.Increment(ref _calls);
            Flags.Enqueue(flags);
            return 0;
        }
    }
}
