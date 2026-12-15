using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-05, TR-03, TR-05, NF-09 - SessionHourlyMonitor emette un solo avviso per ora effettiva (escludendo attesa e pause)
// solo se Alerts.SessionHourly == true, e valida Sessions:HourlyAlertCheckSeconds all'avvio (criterio 6, Q47).
public sealed class SessionHourlyMonitorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "TR-03")]
    [Trait("Req", "TR-05")]
    public async Task SessionHourlyMonitor_ExcludesPreGameWaitAndPauses_IsIdempotent_AndRespectsSetting()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Sessions:HourlyAlertCheckSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        // Aumenta Panel.InactivityMinutes cosi' l'avanzamento di 160 min non disconnette l'hub durante il test.
        await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Settings.Where(s => s.Key == SettingKeys.PanelInactivityMinutes)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Value, "300"), Ct));

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "HourlyOp", "123456", OperatorRole.Operator);
        var (http, _, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;
        await using var panel = await FakePanelClient.ConnectAsync(factory, cookie);

        Guid stationId;
        Guid sessionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var presence = scope.ServiceProvider.GetRequiredService<StationPresenceTracker>();
            var stateService = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();

            // Abilita esplicitamente Alerts.SessionHourly = true.
            await db.Settings.Where(s => s.Key == SettingKeys.AlertsSessionHourly)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Value, "true"), Ct);

            stationId = (await db.Stations.SingleAsync(s => s.Number == 1, Ct)).Id;
            await CatalogSeed.AddItemAsync(db, CatalogSeed.DefaultGameId, CatalogItemKind.Game, [stationId]); // piano 035 (TR-03)
            presence.MarkOnline(stationId, clock.GetUtcNow());
            await stateService.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), cancellationToken: Ct);
            await stateService.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), cancellationToken: Ct);
            await stateService.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), cancellationToken: Ct);

            var opened = await sessions.OpenSessionAsync(stationId, Actor.Operator(op.Id), Ct);
            Assert.True(opened.IsOk);
            sessionId = opened.SessionId!.Value;
        }

        var monitor = factory.Services.GetRequiredService<SessionHourlyMonitor>();

        // 1. 20 minuti di attesa pre-gioco (TR-03): tempo effettivo = 0 -> nessun avviso.
        clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(0, await monitor.CheckOnceAsync(Ct));

        // Avvio del primo gioco.
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var started = await sessions.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(clock.GetUtcNow()),
                clock.GetUtcNow(),
                1,
                new GamePayload(sessionId, CatalogSeed.DefaultGameId, "dota2.exe"),
                Ct);
            Assert.True(started.IsOk);
        }

        // 2. 50 minuti di gioco effettivo (70 min totali dall'apertura): ancora < 60 min effettivi -> nessun avviso.
        clock.Advance(TimeSpan.FromMinutes(50));
        Assert.Equal(0, await monitor.CheckOnceAsync(Ct));

        // 3. Pausa di 15 minuti (TR-05): il tempo effettivo resta 50 min -> nessun avviso.
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            Assert.True((await sessions.PauseAsync(sessionId, Actor.Operator(op.Id), Ct)).IsOk);
        }

        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(0, await monitor.CheckOnceAsync(Ct));

        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            Assert.True((await sessions.ResumeAsync(sessionId, Actor.Operator(op.Id), Ct)).IsOk);
        }

        // 4. Altri 15 minuti di gioco -> 65 minuti effettivi -> scatta 1 avviso SessionHourly (hourIndex = 1).
        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(1, await monitor.CheckOnceAsync(Ct));

        // Verifica idempotenza: il tick successivo non duplica l'avviso dell'ora 1.
        Assert.Equal(0, await monitor.CheckOnceAsync(Ct));

        var alertMsg = await FakePanelClient.WaitForAsync(
            panel.AlertsRaised,
            a => a.Type == AlertType.SessionHourly && a.SessionId == sessionId);
        Assert.NotNull(alertMsg.DetailsJson);
        using (var doc = JsonDocument.Parse(alertMsg.DetailsJson))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("hourIndex").GetInt32());
            Assert.Equal(65 * 60, doc.RootElement.GetProperty("effectiveSeconds").GetInt64());
        }

        // 5. Disabilita Alerts.SessionHourly = false -> avanzando alla 2a ora non emette alcun avviso.
        await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Settings.Where(s => s.Key == SettingKeys.AlertsSessionHourly)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Value, "false"), Ct));

        clock.Advance(TimeSpan.FromMinutes(60));
        Assert.Equal(0, await monitor.CheckOnceAsync(Ct));

        var hourlyAlerts = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Alerts.AsNoTracking()
                .Where(a => a.SessionId == sessionId && a.Type == AlertType.SessionHourly)
                .ToListAsync(Ct));
        Assert.Single(hourlyAlerts);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "NF-09")]
    public async Task InvalidHourlyAlertCheckSeconds_FailsStartupValidation()
    {
        await using var factory = PanelAuthTestHost.Create(
            extraSettings: new Dictionary<string, string?> { ["Sessions:HourlyAlertCheckSeconds"] = "0" });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);
        Assert.Contains(ex.Records, r => r.Id.Id == 1002 && r.Message.Contains("HourlyAlertCheckSeconds", StringComparison.Ordinal));
    }
}
