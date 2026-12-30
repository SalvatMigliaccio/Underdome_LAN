using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.IntegrationTests.Support;
using Underdome.Agent.Storage;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Agent.IntegrationTests;

// Req: SC-10, PN-05 - piano 071, par. 5.6 e criterio 10 (Q119 = A): una pulizia fallita produce un solo avviso CleanupFailed
// sul server (quello creato dall'evento CleanupFailed, con il codice dell'errore), non anche un ReportAlert dell'agente.
public sealed class CleanupFailedAlertFlowTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 30, 15, 0, 0, TimeSpan.Zero);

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
    [Trait("Req", "PN-05")]
    public async Task CleanupFails_ServerHasExactlyOneCleanupFailedAlert()
    {
        var ct = TestContext.Current.CancellationToken;

        // Senza consenso (Q69) e in CurrentUser la pulizia d'avvio fallisce con cleanup-incomplete.
        await using var agent = AgentHarness.ForTestServer(_server, _time);
        string code;
        using (var scope = _server.Services.CreateScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<AgentAdminService>();
            code = (await admin.CreateEnrollmentCodeAsync(9, Actor.System, "test", ct))!.Code;
        }

        Assert.Equal(AgentExitCodes.Success, await agent.EnrollAsync(code));
        var stationId = Guid.Parse((await agent.Journal.GetMetaAsync(JournalMetaKeys.StationId, ct))!);
        await agent.StartAsync();
        await TimerTimeProvider.WaitUntilAsync(() => agent.Link.IsOnline && agent.Boot.IsCompleted, "avvio");

        await WaitAsync(async () => await _server.WithDbAsync(db => db.Stations.Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(ct)) == StationState.Blocked, "server Bloccata");

        // Tutto consegnato: coda degli eventi vuota e nessun avviso in attesa nell'agente.
        await WaitAsync(async () => (await agent.Journal.GetSequencesAsync(ct)).PendingEvents == 0, "coda degli eventi vuota");
        await WaitAsync(() => Task.FromResult(agent.Services.GetRequiredService<AlertQueue>().Peek() is null), "avvisi dell'agente inviati");

        var alerts = await _server.WithDbAsync(db => db.Alerts
            .Where(a => a.StationId == stationId && a.Type == AlertType.CleanupFailed)
            .Select(a => a.DetailsJson)
            .ToListAsync(ct));
        var single = Assert.Single(alerts);
        Assert.Contains("cleanup-incomplete", single, StringComparison.Ordinal);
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
}
