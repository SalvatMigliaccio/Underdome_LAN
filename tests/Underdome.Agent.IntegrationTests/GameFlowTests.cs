using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Agent.Catalog;
using Underdome.Agent.Hosting;
using Underdome.Agent.IntegrationTests.Support;
using Underdome.Agent.Pipes;
using Underdome.Agent.Processes;
using Underdome.Agent.Session;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;
using Underdome.Domain.Sessions;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Catalog;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;
using ServerAccessRequestStatus = Underdome.Server.Persistence.Entities.AccessRequestStatus;

namespace Underdome.Agent.IntegrationTests;

// Req: TR-03, D-07, TR-04, AG-02, AG-07, AG-09 - piano 044, criteri 4, 5 e 9: agente vero (CurrentUser), Underdome.Agent.TestApp
// come voce Game con il matcher del suo nome, server in memoria. Postazione a 3,00 EUR/h, minimo 30 minuti.
[Collection(TestAppProcessesGroup.Name)]
public sealed class GameFlowTests : IAsyncLifetime
{
    private const string TestAppImage = "Underdome.Agent.TestApp.exe";

    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);
    private static readonly string TestAppPath = Path.Combine(AppContext.BaseDirectory, TestAppImage);
    // qa: giro periodico dei processi ogni 30 s simulati invece di 2. Il test chiama ScanAsync nei momenti che contano; con 2 s
    // ogni passo di 10 s simulati faceva 5 elenchi reali dei processi (oltre 2000 in un test, 1-2 minuti sotto il carico della suite).
    private static readonly Dictionary<string, string?> WithConsent = new()
    {
        ["Agent:Cleanup:PartialCleanupAcknowledged"] = "true",
        ["Agent:Processes:ScanIntervalSeconds"] = "30",
    };
    private static readonly Actor Operator = Actor.Operator(Guid.CreateVersion7(T0));

    private readonly TimerTimeProvider _time = new(T0);
    private readonly DateTime _startedAt = DateTime.Now.AddSeconds(-1);
    private UnderdomeServerFactory _server = null!;

    public ValueTask InitializeAsync()
    {
        _server = AgentTestHost.Create(_time);
        _ = _server.Server;
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        // Solo i TestApp avviati da questo test.
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(TestAppImage)))
        {
            using (process)
            {
                try
                {
                    if (process.StartTime >= _startedAt)
                    {
                        process.Kill();
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Gia' uscito.
                }
            }
        }

        await _server.DisposeAsync();
    }

    [Fact]
    [Trait("Req", "TR-03")]
    [Trait("Req", "D-07")]
    [Trait("Req", "AG-07")]
    public async Task LaunchAtFiveMinutes_ProcessAppearsAtTen_ClosedAtFifty_FirstGameAtTen_Bill200Cents()
    {
        Assert.True(File.Exists(TestAppPath), "TestApp non copiato nell'output dei test.");
        var gate = new GatedProcessSnapshot(new ProcessSnapshot()) { Hidden = true };
        await using var agent = AgentHarness.ForTestServer(_server, _time, WithConsent, s => s.AddSingleton<IProcessSnapshot>(gate));
        var ct = TestContext.Current.CancellationToken;
        var stationId = await EnrollAsync(agent, 6);
        var itemId = await CreateGameAsync(stationId);
        var sessionId = await StartAndOpenSessionAsync(agent, stationId, itemId);

        // T0+5m: avvio dalla shell (stesso servizio usato dalla pipe). Il tempo non parte.
        await AdvanceAsync(TimeSpan.FromMinutes(5));
        var launch = await agent.Services.GetRequiredService<ILaunchService>().LaunchAsync(itemId, ct);
        Assert.Equal(ShellRequestOutcome.Accepted, launch.Outcome);
        Assert.Null((await agent.State.GetAsync(ct)).TimeStartedAt);

        // T0+10m: il processo del gioco "compare" (fino ad ora nascosto all'elenco dei processi).
        await AdvanceAsync(TimeSpan.FromMinutes(5));
        gate.Hidden = false;
        await agent.Services.GetRequiredService<ProcessMonitor>().ScanAsync(ct);
        Assert.Equal(StationState.InGame, (await agent.State.GetAsync(ct)).State);
        await WaitForEmptyOutboxAsync(agent);
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.InGame, "server InGame");
        Assert.Equal(T0.AddMinutes(10), await FirstGameAtAsync(sessionId));

        // T0+50m: fine sessione → 40 minuti → 200 c.
        await AdvanceAsync(TimeSpan.FromMinutes(40));
        Assert.Equal(ShellRequestOutcome.Accepted, (await agent.Services.GetRequiredService<IClientActions>().EndSessionAsync(ct)).Outcome);
        await WaitForEmptyOutboxAsync(agent);
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Closing, "server In chiusura");
        Assert.Equal(200, await AmountAsync(sessionId));
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "AG-02")]
    [Trait("Req", "TR-03")]
    public async Task OfflineGameWithoutLaunchItemAtTen_ReconnectAtTwenty_ClosedAtSeventy_FirstGameAtTen_Bill300Cents()
    {
        Assert.True(File.Exists(TestAppPath), "TestApp non copiato nell'output dei test.");
        await using var agent = AgentHarness.ForTestServer(_server, _time, WithConsent);
        var ct = TestContext.Current.CancellationToken;
        var stationId = await EnrollAsync(agent, 7);
        var itemId = await CreateGameAsync(stationId);
        var sessionId = await StartAndOpenSessionAsync(agent, stationId, itemId);

        await AdvanceAsync(TimeSpan.FromMinutes(10));
        agent.Transport!.Open = false;
        _server.Services.GetRequiredService<IAgentConnectionRegistry>().Close(stationId);
        await WaitAsync(() => Task.FromResult(!agent.Link.IsOnline), "disconnessione");

        // T0+10m, server scollegato: il gioco parte senza "Avvia" (es. dall'interno di un launcher).
        using (Process.Start(new ProcessStartInfo(TestAppPath) { UseShellExecute = false }))
        {
        }

        await agent.Services.GetRequiredService<ProcessMonitor>().ScanAsync(ct);
        var pending = await agent.Journal.GetPendingEventsAsync(0, 1000, ct);
        Assert.Equal(T0.AddMinutes(10), Assert.Single(pending, e => e.Type == AgentEventType.FirstGameStarted).OccurredAt);

        // T0+20m: ricollegamento, la coda parte.
        await AdvanceAsync(TimeSpan.FromMinutes(10));
        agent.Transport.Open = true;
        await AdvanceUntilAsync(() => agent.Link.IsOnline, "ricollegamento");
        await WaitForEmptyOutboxAsync(agent);
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.InGame, "server InGame");
        Assert.Equal(T0.AddMinutes(10), await FirstGameAtAsync(sessionId));

        // T0+70m: fine sessione → 60 minuti → 300 c.
        await AdvanceAsync(T0.AddMinutes(70) - _time.GetUtcNow());
        Assert.Equal(ShellRequestOutcome.Accepted, (await agent.Services.GetRequiredService<IClientActions>().EndSessionAsync(ct)).Outcome);
        await WaitForEmptyOutboxAsync(agent);
        await WaitAsync(async () => await ServerStateAsync(stationId) == StationState.Closing, "server In chiusura");
        Assert.Equal(300, await AmountAsync(sessionId));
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

    private async Task<Guid> CreateGameAsync(Guid stationId)
    {
        using var scope = _server.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        var input = new CatalogItemInput(
            "Gioco di prova", CatalogItemKind.Game, CatalogLauncher.None, TestAppPath, null, [TestAppImage], "Prova", null, null, "games", null, [stationId]);
        var result = await catalog.CreateAsync(input, Guid.CreateVersion7(T0), TestContext.Current.CancellationToken);
        Assert.True(result.Status == CatalogResultStatus.Ok, result.Error);
        return result.Value!.Id;
    }

    private async Task<Guid> StartAndOpenSessionAsync(AgentHarness agent, Guid stationId, Guid itemId)
    {
        var ct = TestContext.Current.CancellationToken;
        await agent.StartAsync();
        await TimerTimeProvider.WaitUntilAsync(() => agent.Link.IsOnline && agent.Boot.IsCompleted, "avvio");
        await WaitAsync(async () => (await agent.State.GetAsync(ct)).State == StationState.Ready, "Pronta");
        var store = agent.Services.GetRequiredService<ICatalogStore>();
        await agent.Services.GetRequiredService<InstalledScanner>().ScanAsync(InstalledScanReason.Interval, ct);
        await WaitAsync(() => Task.FromResult(store.Find(itemId) is { IsInstalled: true }), "voce installata");
        await WaitForEmptyOutboxAsync(agent);

        var actions = agent.Services.GetRequiredService<IClientActions>();
        Assert.Equal(ShellRequestOutcome.Accepted, (await actions.RequestAccessAsync(ct)).Outcome);
        Guid? request = null;
        await WaitAsync(
            async () =>
            {
                request = await _server.WithDbAsync(db => db.AccessRequests
                    .Where(r => r.StationId == stationId && r.Status == ServerAccessRequestStatus.Pending)
                    .Select(r => (Guid?)r.Id)
                    .SingleOrDefaultAsync(ct));
                return request is not null;
            },
            "richiesta di accesso");
        using var scope = _server.Services.CreateScope();
        var accepted = await scope.ServiceProvider.GetRequiredService<ISessionService>().AcceptAccessRequestAsync(request!.Value, Operator, ct);
        Assert.True(accepted.IsOk, accepted.Status + " " + accepted.Error);
        await WaitAsync(async () => (await agent.State.GetAsync(ct)).State == StationState.SessionOpen, "sessione aperta");
        return accepted.SessionId!.Value;
    }

    private Task<StationState> ServerStateAsync(Guid stationId) =>
        _server.WithDbAsync(db => db.Stations.Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(TestContext.Current.CancellationToken));

    private Task<long?> AmountAsync(Guid sessionId) =>
        _server.WithDbAsync(db => db.Sessions.Where(s => s.Id == sessionId).Select(s => s.AmountCents).SingleAsync(TestContext.Current.CancellationToken));

    private async Task<DateTimeOffset> FirstGameAtAsync(Guid sessionId)
    {
        var times = await _server.WithDbAsync(db => db.SessionEvents
            .Where(e => e.SessionId == sessionId && e.Type == SessionEventType.FirstGameStarted)
            .Select(e => e.OccurredAt)
            .ToListAsync(TestContext.Current.CancellationToken));
        return Assert.Single(times);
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

    private async Task AdvanceAsync(TimeSpan total)
    {
        var step = TimeSpan.FromSeconds(10);
        for (var elapsed = TimeSpan.Zero; elapsed < total; elapsed += step)
        {
            _time.Advance(step < total - elapsed ? step : total - elapsed);
            await Task.Delay(15, TestContext.Current.CancellationToken);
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

    /// <summary>Elenco vero dei processi; con <see cref="Hidden"/> nasconde il TestApp (il gioco non e' ancora "comparso").</summary>
    private sealed class GatedProcessSnapshot(IProcessSnapshot inner) : IProcessSnapshot
    {
        public volatile bool Hidden;

        public IReadOnlyList<ProcessEntry> Capture() =>
            Hidden ? [.. inner.Capture().Where(e => !string.Equals(e.ImageName, TestAppImage, StringComparison.OrdinalIgnoreCase))] : inner.Capture();

        public string? TryGetImagePath(int processId) => inner.TryGetImagePath(processId);
    }
}
