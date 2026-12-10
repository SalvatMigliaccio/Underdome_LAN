using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: PN-05, AG-02, SC-13, NF-06 - presenza Online/Offline, avviso StationOffline (solo se non Off),
// sostituzione della connessione con lo stesso token (Q23), rivalidazione dopo revoca esterna (piano 010, criteri 8, 9, 10).
public sealed class PresenceTests
{
    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "AG-02")]
    public async Task InactivityBeyondOfflineTimeout_WhenReady_MarksOfflineClosesAndRaisesAlert()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == enrolled.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CurrentState, StationState.Ready)));

        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();
        Assert.Equal(ConnectivityState.Online, tracker.Get(enrolled.StationId).Connectivity);

        // Nessun heartbeat per 35 s (> OfflineAfterSeconds = 30, PresenceCheckSeconds = 5).
        time.Advance(TimeSpan.FromSeconds(35));

        Assert.True(await agent.WaitClosedAsync(), "la connessione scaduta deve chiudersi");
        await TimerTimeProvider.WaitUntilAsync(
            () => tracker.Get(enrolled.StationId).Connectivity == ConnectivityState.Offline,
            "postazione 1 offline per inattivita'");

        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled.StationId && a.Type == AlertType.StationOffline)
            .ToListAsync());
        var alert = Assert.Single(alerts);
        Assert.Contains("timeout", alert.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "AG-02")]
    public async Task InactivityBeyondOfflineTimeout_WhenOff_MarksOfflineWithoutAlert()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 2);
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == enrolled.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CurrentState, StationState.Off)));

        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(localState: StationState.Off);

        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();
        Assert.Equal(ConnectivityState.Online, tracker.Get(enrolled.StationId).Connectivity);

        time.Advance(TimeSpan.FromSeconds(35));

        Assert.True(await agent.WaitClosedAsync(), "la connessione scaduta deve chiudersi");
        await TimerTimeProvider.WaitUntilAsync(
            () => tracker.Get(enrolled.StationId).Connectivity == ConnectivityState.Offline,
            "postazione 2 offline per inattivita'");

        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled.StationId)
            .ToListAsync());
        Assert.Empty(alerts);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "AG-02")]
    public async Task Disconnect_WhenReadyRaisesAlert_WhenOffDoesNot()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();

        var ready = await FakeAgent.EnrollAsync(factory, 3);
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == ready.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CurrentState, StationState.Ready)));
        await using (var agentReady = await FakeAgent.ConnectAsync(factory, ready.Token))
        {
            await agentReady.HelloAsync();
            await agentReady.Connection.StopAsync(TestContext.Current.CancellationToken);
        }

        await TimerTimeProvider.WaitUntilAsync(
            () => tracker.Get(ready.StationId).Connectivity == ConnectivityState.Offline,
            "postazione 3 offline alla disconnessione");
        await TimerTimeProvider.WaitUntilAsync(
            () => factory.WithDbAsync(db => db.Alerts.AsNoTracking()
                .AnyAsync(a => a.StationId == ready.StationId && a.Type == AlertType.StationOffline)).GetAwaiter().GetResult(),
            "avviso StationOffline per postazione 3");

        var readyAlerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == ready.StationId && a.Type == AlertType.StationOffline)
            .ToListAsync());
        var alert = Assert.Single(readyAlerts);
        Assert.Contains("disconnected", alert.DetailsJson, StringComparison.Ordinal);

        var off = await FakeAgent.EnrollAsync(factory, 4);
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == off.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CurrentState, StationState.Off)));
        await using (var agentOff = await FakeAgent.ConnectAsync(factory, off.Token))
        {
            await agentOff.HelloAsync(localState: StationState.Off);
            await agentOff.Connection.StopAsync(TestContext.Current.CancellationToken);
        }

        await TimerTimeProvider.WaitUntilAsync(
            () => tracker.Get(off.StationId).Connectivity == ConnectivityState.Offline,
            "postazione 4 offline alla disconnessione");

        var offAlerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == off.StationId)
            .ToListAsync());
        Assert.Empty(offAlerts);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task SecondConnectionWithSameToken_ClosesFirstAndAuditsReplacement()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 5);
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == enrolled.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CurrentState, StationState.Ready)));

        await using var first = await FakeAgent.ConnectAsync(factory, enrolled.Token, remoteIp: "192.168.1.10");
        await first.HelloAsync();

        await using var second = await FakeAgent.ConnectAsync(factory, enrolled.Token, remoteIp: "192.168.1.11");

        Assert.True(await first.WaitClosedAsync(), "la prima connessione deve chiudersi quando arriva la seconda");
        var hello = await second.HelloAsync();
        Assert.Equal(5, hello.Config.StationNumber);

        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.AgentConnectionReplaced)
            .ToListAsync());
        var entry = Assert.Single(audit);
        Assert.Equal(enrolled.StationId.ToString(), entry.TargetId);
        Assert.Contains("192.168.1.10", entry.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("192.168.1.11", entry.DetailsJson, StringComparison.Ordinal);

        // La sostituzione non e' una disconnessione della postazione: nessun avviso StationOffline.
        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled.StationId && a.Type == AlertType.StationOffline)
            .ToListAsync());
        Assert.Empty(alerts);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task RevokeTokenOnSeparateContext_ClosesActiveConnectionAfterRevalidationInterval()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 6);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        // Revoca su un contesto e un registro connessioni separati (simula Underdome.Server.exe admin in un altro processo).
        var connectionString = factory.Services.GetRequiredService<DatabaseLocation>().ConnectionString;
        var dbOptions = new DbContextOptionsBuilder<UnderdomeDbContext>().UseSqlite(connectionString).Options;
        await using (var externalDb = new UnderdomeDbContext(dbOptions))
        {
            var externalAudit = new AuditWriter(externalDb, time);
            var agentOptions = factory.Services.GetRequiredService<IOptions<AgentOptions>>();
            var externalAdmin = new AgentAdminService(
                externalDb,
                externalAudit,
                new AgentConnectionRegistry(),
                agentOptions,
                time,
                NullLogger<AgentAdminService>.Instance);
            Assert.True(await externalAdmin.RevokeTokenAsync(6, Actor.System, "cli", TestContext.Current.CancellationToken));
        }

        // Prima del giro di rivalidazione la connessione e' ancora aperta.
        Assert.False(agent.Closed.IsCompleted);

        // Avanzando di TokenRevalidationSeconds (30 s) il servizio rivalida i token e chiude la connessione.
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(await agent.WaitClosedAsync(), "la connessione col token revocato deve chiudersi alla rivalidazione");

        // Il token revocato non vale piu' alla riconnessione.
        await using var retry = FakeAgent.Create(factory, enrolled.Token);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => retry.Connection.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("401", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AG-02")]
    [Trait("Req", "PN-05")]
    public void TryMarkOfflineIfStale_DoesNotTransitionIfMessageArrivedAtOrAfterCutoff()
    {
        var tracker = new StationPresenceTracker();
        var stationId = Guid.NewGuid();
        tracker.MarkOnline(stationId, TestData.T0);

        // Messaggio recente (>= cutoff): resta Online.
        Assert.False(tracker.TryMarkOfflineIfStale(stationId, TestData.T0));
        Assert.Equal(ConnectivityState.Online, tracker.Get(stationId).Connectivity);

        // Messaggio scaduto (< cutoff): transizione atomica a Offline, e un secondo tentativo restituisce false.
        Assert.True(tracker.TryMarkOfflineIfStale(stationId, TestData.T0.AddSeconds(1)));
        Assert.Equal(ConnectivityState.Offline, tracker.Get(stationId).Connectivity);
        Assert.False(tracker.TryMarkOfflineIfStale(stationId, TestData.T0.AddSeconds(10)));
    }
}
