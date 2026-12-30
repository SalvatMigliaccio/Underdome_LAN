using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Agent.Catalog;
using Underdome.Agent.Hosting;
using Underdome.Agent.IntegrationTests.Support;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Catalog;
using Underdome.Server.Tests.Support;

namespace Underdome.Agent.IntegrationTests;

// Req: FE-09, FE-10, AG-04 - piano 039, criteri 1 e 4 (agente vero e server in memoria).
public sealed class CatalogSyncTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 15, 0, 0, TimeSpan.Zero);

    private readonly TimerTimeProvider _time = new(T0);
    private readonly string _games = Path.Combine(Path.GetTempPath(), "underdome-tests", "games-" + Guid.NewGuid().ToString("N"));
    private UnderdomeServerFactory _server = null!;

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_games);
        _server = AgentTestHost.Create(_time);
        _ = _server.Server;
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        Directory.Delete(_games, recursive: true);
    }

    [Fact]
    [Trait("Req", "FE-09")]
    public async Task TwoItemsThenCatalogChanged_ThreeItemsInJournal_ReopenedWithoutServer()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        var stationId = await EnrollAsync(agent, 3);
        await CreateItemAsync("Gioco A", Exe("a"), stationId);
        await CreateItemAsync("Gioco B", Exe("b"), stationId);

        await agent.StartAsync();
        var store = agent.Services.GetRequiredService<ICatalogStore>();
        await WaitAsync(() => Task.FromResult(store.Items.Count == 2), "due voci");

        await CreateItemAsync("Gioco C", Exe("c"), stationId);
        await WaitAsync(() => Task.FromResult(store.Items.Count == 3), "tre voci dopo CatalogChanged");

        // Riapertura del journal senza server: il catalogo resta disponibile (FE-09).
        var path = agent.Services.GetRequiredService<DataDirectories>().JournalPath;
        await using var reopened = new AgentJournal(path, 500, TimeProvider.System);
        await reopened.InitializeAsync(TestContext.Current.CancellationToken);
        using var offline = new CatalogStore(reopened);
        await offline.EnsureLoadedAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["Gioco A", "Gioco B", "Gioco C"], offline.Items.Select(i => i.Item.Name).Order());
        Assert.Equal(store.Version, offline.Version);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    [Trait("Req", "FE-10")]
    public async Task InstalledChangeAndNewHello_ServerUpdated_ReportedTwice()
    {
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        var stationId = await EnrollAsync(agent, 4);
        var exe = Exe("d");
        var itemId = await CreateItemAsync("Gioco D", exe, stationId);

        await agent.StartAsync();
        var store = agent.Services.GetRequiredService<ICatalogStore>();
        var scanner = agent.Services.GetRequiredService<InstalledScanner>();
        await WaitAsync(() => Task.FromResult(store.Items.Count == 1), "voce sincronizzata");
        await WaitAsync(async () => await InstalledOnServerAsync(stationId, itemId) == false, "non installata sul server");

        // Una scansione di avvio o di Hello ancora in coda alzerebbe ReportCount dopo la lettura (rilavoro dopo la revisione M5).
        await scanner.WaitForIdleAsync(TestContext.Current.CancellationToken);
        var before = scanner.ReportCount;
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        await File.WriteAllBytesAsync(exe, [0x4D, 0x5A], TestContext.Current.CancellationToken);
        await scanner.ScanAsync(InstalledScanReason.Interval, TestContext.Current.CancellationToken);
        await WaitAsync(async () => await InstalledOnServerAsync(stationId, itemId) == true, "installata sul server");
        Assert.Equal(before + 1, scanner.ReportCount);

        // Nuovo Hello: il collegamento si chiude e si riapre, l'elenco si rimanda.
        var hellos = agent.Link.HelloCount;
        _server.Services.GetRequiredService<IAgentConnectionRegistry>().Close(stationId);
        await AdvanceUntilAsync(() => agent.Link.IsOnline && agent.Link.HelloCount > hellos, "nuovo Hello");
        await WaitAsync(() => Task.FromResult(scanner.ReportCount == before + 2), "secondo invio dopo Hello");
        Assert.True(Assert.Single(store.Items).IsInstalled);
    }

    private string Exe(string name) => Path.Combine(_games, name, name + ".exe");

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

    private async Task<Guid> CreateItemAsync(string name, string exe, Guid stationId)
    {
        using var scope = _server.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        var input = new CatalogItemInput(
            name, CatalogItemKind.Game, CatalogLauncher.None, exe, null, [Path.GetFileName(exe)], "Prova", null, null, "games", null, [stationId]);
        var result = await catalog.CreateAsync(input, Guid.CreateVersion7(T0), TestContext.Current.CancellationToken);
        Assert.True(result.Status == CatalogResultStatus.Ok, result.Error);
        return result.Value!.Id;
    }

    private Task<bool?> InstalledOnServerAsync(Guid stationId, Guid itemId) =>
        _server.WithDbAsync(db => db.StationInstalledItems
            .Where(i => i.StationId == stationId && i.CatalogItemId == itemId)
            .Select(i => (bool?)i.IsInstalled)
            .SingleOrDefaultAsync(TestContext.Current.CancellationToken));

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
